// SPDX-License-Identifier: MPL-2.0

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security;
using System.Text;
using Microsoft.Win32.SafeHandles;

internal sealed class TempCandidate
{
    internal readonly string Path;
    internal readonly long Length;
    internal readonly DateTime ModifiedUtc;

    internal TempCandidate(FileInfo file)
    {
        Path = file.FullName;
        Length = file.Length;
        ModifiedUtc = file.LastWriteTimeUtc;
    }
}

internal sealed class TempPurgeResult
{
    internal int Files, Directories, Skipped;
    internal long Bytes;
    internal bool IsEmpty, Interrupted;
}

internal static class TempCleanup
{
    internal const int MinimumAgeDays = 7;
    private const FileAttributes Protected = FileAttributes.ReparsePoint | FileAttributes.System;
    private const FileAttributes Excluded = Protected | FileAttributes.Directory |
        FileAttributes.ReadOnly | FileAttributes.Hidden;
    private const uint DeleteAccess = 0x00010000;
    private const uint ReadAttributes = 0x00000080;
    private const uint OpenReparsePoint = 0x00200000;
    private const uint BackupSemantics = 0x02000000;
    private const int FileDispositionInfo = 4;
    private const int FileDispositionInfoEx = 21;
    private const uint DeleteIgnoringReadOnly = 0x00000001 | 0x00000010;

    internal static List<TempCandidate> Find(string root, DateTime nowUtc)
    {
        return FindBefore(root, nowUtc.AddDays(-MinimumAgeDays));
    }

    internal static List<TempCandidate> FindBefore(string root, DateTime cutoffUtc, bool includeHiddenAndReadOnly = false,
        Predicate<FileInfo> includeFile = null)
    {
        return Scan(root, cutoffUtc, includeHiddenAndReadOnly, null, includeFile).OrderByDescending(file => file.Length).ToList();
    }

    private static List<TempCandidate> Scan(string root, DateTime cutoffUtc, bool includeHiddenAndReadOnly,
        List<string> directories, Predicate<FileInfo> includeFile)
    {
        root = SafeRoot(root);
        var candidates = new List<TempCandidate>();
        var pending = new Stack<DirectoryInfo>();
        FileAttributes excludedDirectories = includeHiddenAndReadOnly ? Protected : Protected | FileAttributes.Hidden;
        FileAttributes excludedFiles = includeHiddenAndReadOnly ? Protected | FileAttributes.Directory : Excluded;
        pending.Push(new DirectoryInfo(root));
        while (pending.Count > 0)
        {
            DirectoryInfo directory = pending.Pop();
            FileSystemInfo[] entries;
            try
            {
                SafeRoot(directory.FullName);
                bool isRoot = string.Equals(directory.FullName, root, StringComparison.OrdinalIgnoreCase);
                if (!isRoot && (directory.Attributes & excludedDirectories) != 0)
                    continue;
                entries = directory.GetFileSystemInfos();
                if (!isRoot && directories != null) directories.Add(directory.FullName);
            }
            catch (IOException)
            {
                if (string.Equals(directory.FullName, root, StringComparison.OrdinalIgnoreCase)) throw;
                continue;
            }
            catch (UnauthorizedAccessException)
            {
                if (string.Equals(directory.FullName, root, StringComparison.OrdinalIgnoreCase)) throw;
                continue;
            }

            foreach (FileSystemInfo entry in entries)
            {
                try
                {
                    var subfolder = entry as DirectoryInfo;
                    if (subfolder != null)
                    {
                        if ((subfolder.Attributes & excludedDirectories) == 0)
                            pending.Push(subfolder);
                    }
                    else
                    {
                        var file = (FileInfo)entry;
                        if (file.Exists && (file.Attributes & excludedFiles) == 0 && file.LastWriteTimeUtc <= cutoffUtc &&
                            (includeFile == null || includeFile(file)))
                            candidates.Add(new TempCandidate(file));
                    }
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
        return candidates;
    }

    internal static bool Delete(string root, TempCandidate candidate, DateTime nowUtc)
    {
        return DeleteBefore(root, candidate, nowUtc.AddDays(-MinimumAgeDays));
    }

    internal static bool DeleteBefore(string root, TempCandidate candidate, DateTime cutoffUtc, bool includeHiddenAndReadOnly = false)
    {
        try
        {
            root = SafeRoot(root);
            if (!IsInside(candidate.Path, root))
                return false;

            // Check and remove the same open file. A name can be redirected between separate operations.
            using (SafeFileHandle handle = CreateFileW(candidate.Path, DeleteAccess | ReadAttributes,
                FileShare.Read, IntPtr.Zero, FileMode.Open, OpenReparsePoint, IntPtr.Zero))
            {
                FileInformation info;
                FileAttributes excluded = includeHiddenAndReadOnly ? Protected | FileAttributes.Directory : Excluded;
                if (!IsSamePath(handle, candidate.Path) ||
                    !GetFileInformationByHandle(handle, out info) || (info.Attributes & excluded) != 0 ||
                    info.NumberOfLinks != 1)
                    return false;
                long fileTime = ((long)(uint)info.LastWrite.dwHighDateTime << 32) | (uint)info.LastWrite.dwLowDateTime;
                long fileSize = ((long)info.SizeHigh << 32) | info.SizeLow;
                if (fileTime != candidate.ModifiedUtc.ToFileTimeUtc() || fileSize != candidate.Length ||
                    candidate.ModifiedUtc > cutoffUtc)
                    return false;

                return MarkForRemoval(handle, info.Attributes);
            }
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
        catch (SecurityException) { return false; }
    }

    internal static TempPurgeResult EmptyFolder(string root, Action<string> progress = null, Action<int, int> count = null)
    {
        return PurgeFolder(root, DateTime.MaxValue, true, true, progress, count: count);
    }

    internal static TempPurgeResult PurgeFolder(string root, DateTime cutoff, bool removeEmptyDirectories,
        bool includeHiddenAndReadOnly, Action<string> progress, Predicate<FileInfo> includeFile = null,
        Func<bool> canContinue = null, Action<int, int> count = null)
    {
        root = SafeRoot(root);
        var directories = removeEmptyDirectories ? new List<string>() : null;
        var report = new TempPurgeResult();
        if (progress != null) progress(Locale.Text("Scansione della cartella…"));
        if (count != null) count(0, 0);
        var candidates = Scan(root, cutoff, includeHiddenAndReadOnly, directories, includeFile);
        var elapsed = Stopwatch.StartNew();
        var sinceActivityCheck = Stopwatch.StartNew();
        if (progress != null) progress(string.Format(Locale.Text("{0} file da verificare"), candidates.Count));
        if (count != null) count(0, candidates.Count);
        for (int i = 0; i < candidates.Count; i++)
        {
            if (canContinue != null && (i == 0 || sinceActivityCheck.ElapsedMilliseconds >= 500))
            {
                if (!canContinue())
                {
                    report.Interrupted = true;
                    report.Skipped += candidates.Count - i;
                    return report;
                }
                sinceActivityCheck.Restart();
            }
            TempCandidate file = candidates[i];
            if (DeleteBefore(root, file, cutoff, includeHiddenAndReadOnly))
            {
                report.Files++;
                report.Bytes += file.Length;
            }
            else report.Skipped++;
            if (count != null && ((i + 1) % 25 == 0 || i + 1 == candidates.Count)) count(i + 1, candidates.Count);
            if (progress != null && elapsed.ElapsedMilliseconds >= 250)
            {
                progress(string.Format(Locale.Text("{0}/{1} file verificati · {2} rimossi"),
                    i + 1, candidates.Count, report.Files));
                elapsed.Restart();
            }
        }
        if (directories != null)
        {
            if (count != null) count(0, 0);
            if (canContinue != null && !canContinue())
            {
                report.Interrupted = true;
                return report;
            }
            if (progress != null) progress(Locale.Text("Rimozione delle sottocartelle vuote…"));
            // Remove descendants first. Windows rejects removal if a folder still contains anything.
            for (int i = directories.Count - 1; i >= 0; i--)
                if (RemoveEmptyDirectory(root, directories[i])) report.Directories++;
            report.IsEmpty = !Directory.EnumerateFileSystemEntries(SafeRoot(root)).Any();
        }
        return report;
    }

    private static bool RemoveEmptyDirectory(string root, string path)
    {
        try
        {
            if (!IsInside(path, SafeRoot(root))) return false;
            using (SafeFileHandle handle = CreateFileW(path, DeleteAccess | ReadAttributes, FileShare.Read,
                IntPtr.Zero, FileMode.Open, OpenReparsePoint | BackupSemantics, IntPtr.Zero))
            {
                FileInformation info;
                return IsSamePath(handle, path) && GetFileInformationByHandle(handle, out info) &&
                    (info.Attributes & (Protected | FileAttributes.Directory)) == FileAttributes.Directory &&
                    MarkForRemoval(handle, info.Attributes);
            }
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
        catch (SecurityException) { return false; }
    }

    internal static bool IsSamePath(SafeFileHandle handle, string path)
    {
        if (handle.IsInvalid) return false;
        var finalPath = new StringBuilder(1024);
        uint length = GetFinalPathNameByHandleW(handle, finalPath, (uint)finalPath.Capacity, 0);
        string expected = ExtendedPath(path);
        return length != 0 && length < finalPath.Capacity &&
            string.Equals(finalPath.ToString(), expected, StringComparison.OrdinalIgnoreCase);
    }

    internal static string ExtendedPath(string path)
    {
        return path.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + path.Substring(2) : @"\\?\" + path;
    }

    internal static string DirectoryIdentity(string path)
    {
        using (var handle = CreateFileW(path, ReadAttributes, FileShare.ReadWrite | FileShare.Delete,
            IntPtr.Zero, FileMode.Open, BackupSemantics | OpenReparsePoint, IntPtr.Zero))
        {
            FileInformation info;
            if (handle.IsInvalid || !GetFileInformationByHandle(handle, out info) || (info.IndexHigh | info.IndexLow) == 0)
                return null;
            return string.Format("{0:X8}-{1:X8}-{2:X8}", info.VolumeSerialNumber, info.IndexHigh, info.IndexLow);
        }
    }

    private static bool MarkForRemoval(SafeFileHandle handle, FileAttributes attributes)
    {
        if ((attributes & FileAttributes.ReadOnly) != 0)
        {
            uint flags = DeleteIgnoringReadOnly;
            return SetFileInformationByHandle(handle, FileDispositionInfoEx, ref flags, sizeof(uint));
        }
        byte delete = 1;
        return SetFileInformationByHandle(handle, FileDispositionInfo, ref delete, sizeof(byte));
    }

    internal static string ResolveUserTemp(string temp, string profile)
    {
        if (string.IsNullOrWhiteSpace(profile) || string.IsNullOrWhiteSpace(temp) || !Path.IsPathRooted(temp))
            throw new IOException(Locale.Text("Windows non indica una cartella %TEMP% per questo account."));

        string folder = SafeRoot(temp);
        string userProfile = Path.GetFullPath(profile).TrimEnd(Path.DirectorySeparatorChar);
        string leaf = Path.GetFileName(folder);
        if (!IsInside(folder, userProfile) || (!leaf.Equals("Temp", StringComparison.OrdinalIgnoreCase) &&
            !leaf.Equals("Tmp", StringComparison.OrdinalIgnoreCase)))
            throw new IOException(Locale.Text("La pulizia richiede una cartella Temp o Tmp all’interno del profilo Windows."));
        return folder;
    }

    private static bool IsInside(string path, string parent)
    {
        return path.StartsWith(parent.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar,
            StringComparison.OrdinalIgnoreCase);
    }

    internal static string SafeRoot(string root)
    {
        if (string.IsNullOrWhiteSpace(root))
            throw new IOException(Locale.Text("La cartella temporanea locale non è disponibile."));

        var folder = new DirectoryInfo(root);
        if (folder.FullName.StartsWith("\\\\", StringComparison.Ordinal))
            throw new IOException(Locale.Text("La pulizia opera su una cartella temporanea locale."));
        for (DirectoryInfo parent = folder; parent != null; parent = parent.Parent)
        {
            if (!parent.Exists || (parent.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException(Locale.Text("La cartella temporanea non è accessibile come percorso locale diretto."));
        }
        return folder.Parent == null ? folder.FullName : folder.FullName.TrimEnd(Path.DirectorySeparatorChar);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileInformation
    {
        internal FileAttributes Attributes;
        internal System.Runtime.InteropServices.ComTypes.FILETIME Creation, LastAccess, LastWrite;
        internal uint VolumeSerialNumber, SizeHigh, SizeLow, NumberOfLinks, IndexHigh, IndexLow;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, FileShare share,
        IntPtr attributes, FileMode disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle file, StringBuilder path, uint capacity, uint flags);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle file, out FileInformation information);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle file, int informationClass, ref byte information, uint size);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle file, int informationClass, ref uint information, uint size);
}
