// SPDX-License-Identifier: MPL-2.0

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Xml;
using Microsoft.Win32.SafeHandles;

internal static class BackupHistory
{
    private const string History = "Cronologia";
    private const string Versions = "Versions";
    private const string Objects = "Objects";
    private const FileAttributes Unavailable = FileAttributes.Offline | FileAttributes.ReparsePoint;
    private static readonly Regex Hash = new Regex("\\A[0-9a-f]{64}\\z", RegexOptions.CultureInvariant);
    private static readonly Regex Reserved = new Regex(@"\A(?:CON|PRN|AUX|NUL|CONIN\$|CONOUT\$|COM[0-9¹²³]|LPT[0-9¹²³])(?:\.|\z)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly StringComparer Paths = StringComparer.OrdinalIgnoreCase;

    internal static string PathFor(string account) { return Path.Combine(account, History); }

    internal sealed class Entry
    {
        internal readonly string Relative, Digest;
        internal readonly long Bytes;
        internal readonly DateTime Modified;
        internal bool Directory { get { return Digest == null; } }
        internal string Name { get { return Relative.Substring(Relative.LastIndexOf('\\') + 1); } }

        internal Entry(string relative, string digest, long bytes, DateTime modified)
        {
            Relative = relative; Digest = digest; Bytes = bytes; Modified = modified;
        }
    }

    internal sealed class Version
    {
        internal readonly string Account, Manifest;
        internal readonly DateTime Date;
        internal readonly int Skipped;
        internal Version(string account, string manifest, DateTime date, int skipped)
        {
            Account = account; Manifest = manifest; Date = date; Skipped = skipped;
        }
        public override string ToString()
        {
            return Date.ToLocalTime().ToString("G") + (Skipped > 0 ? " · " + Locale.Text("Parziale") : "");
        }
    }

    internal sealed class Snapshot
    {
        internal readonly Version Version;
        internal readonly Dictionary<string, Entry> Entries = new Dictionary<string, Entry>(Paths);
        internal readonly Dictionary<string, BackupEngine.Origin> Origins = new Dictionary<string, BackupEngine.Origin>(Paths);
        internal Snapshot(Version version) { Version = version; }
    }

    internal sealed class Capture
    {
        private readonly string root, versions, objects;
        private readonly Action verify;
        private readonly Action<string> progress;
        private readonly Dictionary<string, Entry> entries = new Dictionary<string, Entry>(Paths);
        private readonly Dictionary<string, BackupEngine.Origin> origins = new Dictionary<string, BackupEngine.Origin>(Paths);
        private readonly HashSet<string> verified = new HashSet<string>(StringComparer.Ordinal);

        internal Capture(string account, Action verify, Action<string> progress)
        {
            this.verify = verify;
            this.progress = progress;
            root = BackupEngine.ChildFolder(account, History);
            versions = BackupEngine.ChildFolder(root, Versions);
            objects = BackupEngine.ChildFolder(root, Objects);
        }

        internal string AddDirectory(string parent, string name)
        {
            string relative = Join(parent, name);
            if (!entries.ContainsKey(relative)) entries.Add(relative, new Entry(relative, null, 0, DateTime.MinValue));
            else if (!entries[relative].Directory) throw InvalidArchive();
            return relative;
        }

        internal void AddOrigin(string relative, BackupEngine.Origin origin) { origins[relative] = origin; }

        internal void StoreFromStream(string folder, string name, long bytes, DateTime modified,
            BackupEngine.CopyResult result, Func<Stream> open)
        {
            ReportFile(name);
            string relative = Join(folder, name);
            if (entries.ContainsKey(relative)) throw InvalidArchive();
            using (var input = open())
            {
                if (input.CanSeek && input.Length == bytes)
                {
                    string digest;
                    using (var hash = SHA256.Create()) digest = Hex(hash.ComputeHash(input));
                    verify();
                    if (CanReuse(ObjectPath(digest), digest, bytes))
                    {
                        verified.Add(digest);
                        entries.Add(relative, new Entry(relative, digest, bytes, modified.ToUniversalTime()));
                        result.Unchanged++;
                        return;
                    }
                    input.Position = 0;
                }
                StoreContent(folder, name, bytes, modified, result, output => input.CopyTo(output));
            }
        }

        internal void Store(string folder, string name, long bytes, DateTime modified, BackupEngine.CopyResult result, Action<Stream> write)
        {
            ReportFile(name);
            StoreContent(folder, name, bytes, modified, result, write);
        }

        private void ReportFile(string name)
        {
            if (progress != null) progress(string.Format(Locale.Text("Verifica o copia di {0}…"), name));
        }

        private void StoreContent(string folder, string name, long bytes, DateTime modified, BackupEngine.CopyResult result, Action<Stream> write)
        {
            string relative = Join(folder, name);
            if (entries.ContainsKey(relative)) throw InvalidArchive();
            verify();
            string part = Path.Combine(BackupEngine.SafeDirectory(root), ".pending-" + Guid.NewGuid().ToString("N"));
            try
            {
                string digest;
                using (var hash = SHA256.Create())
                using (var file = OpenNew(part))
                using (var output = new CryptoStream(file, hash, CryptoStreamMode.Write))
                {
                    write(output);
                    output.FlushFinalBlock();
                    if (file.Length != bytes) throw new IOException(Locale.Text("Il file è cambiato durante la copia."));
                    digest = Hex(hash.Hash);
                    file.Flush(true);
                }
                verify();
                string target = ObjectPath(digest);
                if (CanReuse(target, digest, bytes)) result.Unchanged++;
                else
                {
                    BackupEngine.ChildFolder(objects, digest.Substring(0, 2));
                    if (Exists(target)) EnsurePlainFile(target);
                    Move(part, target, true);
                    result.Files++;
                }
                verified.Add(digest);
                entries.Add(relative, new Entry(relative, digest, bytes, modified.ToUniversalTime()));
            }
            finally { RemovePending(part, verify); }
        }

        private string ObjectPath(string digest) { return Path.Combine(objects, digest.Substring(0, 2), digest); }

        private bool CanReuse(string target, string digest, long bytes)
        {
            return Exists(target) && (verified.Contains(digest) || HasHash(target, digest, bytes));
        }

        internal DateTime? Commit(int skipped)
        {
            if (skipped > 0 && entries.Values.All(entry => entry.Directory)) return null;
            DateTime utc = DateTime.UtcNow;
            string suffix = utc.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N").Substring(0, 12);
            verify();
            string part = Path.Combine(BackupEngine.SafeDirectory(versions), suffix + ".pending");
            string final = Path.ChangeExtension(part, ".xml");
            try
            {
                using (var file = OpenNew(part))
                {
                    using (var xml = XmlWriter.Create(file, new XmlWriterSettings { Encoding = new UTF8Encoding(false) }))
                    {
                        xml.WriteStartElement("InfoAziBackup");
                        xml.WriteAttributeString("schema", "1");
                        xml.WriteAttributeString("utc", XmlConvert.ToString(utc, XmlDateTimeSerializationMode.Utc));
                        xml.WriteAttributeString("skipped", XmlConvert.ToString(skipped));
                        foreach (var origin in origins)
                        {
                            xml.WriteStartElement("origin");
                            xml.WriteAttributeString("key", origin.Key);
                            xml.WriteAttributeString("source", origin.Value.Encode());
                            xml.WriteEndElement();
                        }
                        foreach (var entry in entries.Values)
                        {
                            xml.WriteStartElement(entry.Directory ? "folder" : "file");
                            xml.WriteAttributeString("path", entry.Relative);
                            if (!entry.Directory)
                            {
                                xml.WriteAttributeString("hash", entry.Digest);
                                xml.WriteAttributeString("size", XmlConvert.ToString(entry.Bytes));
                                xml.WriteAttributeString("modified", XmlConvert.ToString(entry.Modified, XmlDateTimeSerializationMode.Utc));
                            }
                            xml.WriteEndElement();
                        }
                        xml.WriteEndElement();
                    }
                    file.Flush(true);
                }
                verify();
                Move(part, final, false);
                return utc;
            }
            finally { RemovePending(part, verify); }
        }
    }

    internal static string ResolveAccount(string selection)
    {
        string path = BackupEngine.SafeDirectory(BackupEngine.NormalizeLocation(selection));
        if (HasBackup(path)) return path;
        string accounts = Path.GetFileName(path.TrimEnd('\\')).Equals("InfoAzi Backup", StringComparison.OrdinalIgnoreCase)
            ? path : Path.Combine(path, "InfoAzi Backup");
        if (!Directory.Exists(accounts)) return null;
        string preferred = Path.Combine(BackupEngine.SafeDirectory(accounts), BackupEngine.AccountId());
        if (HasBackup(preferred)) return BackupEngine.SafeDirectory(preferred);
        var others = Directory.EnumerateDirectories(accounts).Where(HasBackup).Take(2).ToArray();
        return others.Length == 1 ? BackupEngine.SafeDirectory(others[0]) : null;
    }

    private static bool HasBackup(string folder)
    {
        return Directory.Exists(PathFor(folder)) || Directory.Exists(Path.Combine(folder, BackupEngine.DataFolderName(folder)));
    }

    internal static List<Version> ReadTimeline(string account, out int unavailable)
    {
        unavailable = 0;
        string folder = Path.Combine(PathFor(account), Versions);
        if (!Directory.Exists(folder)) return new List<Version>();
        var items = new List<Version>();
        foreach (string file in Directory.EnumerateFiles(BackupEngine.SafeDirectory(folder), "*.xml"))
        {
            try
            {
                using (var stream = OpenRead(file))
                using (var xml = Reader(stream)) items.Add(Header(account, file, xml));
            }
            catch (Exception error)
            {
                if (!(error is IOException || error is XmlException || error is FormatException ||
                    error is ArgumentException || error is UnauthorizedAccessException)) throw;
                unavailable++;
            }
        }
        return items.OrderByDescending(item => item.Date).ToList();
    }

    internal static Snapshot Read(Version version)
    {
        using (var stream = OpenRead(version.Manifest))
        using (var xml = Reader(stream))
        {
            var snapshot = new Snapshot(Header(version.Account, version.Manifest, xml));
            while (xml.Read())
            {
                if (xml.NodeType != XmlNodeType.Element) continue;
                if (xml.Depth != 1 || !xml.IsEmptyElement) throw InvalidArchive();
                if (xml.Name == "origin")
                {
                    string key = xml.GetAttribute("key");
                    CheckName(key);
                    string source = xml.GetAttribute("source");
                    if (string.IsNullOrEmpty(source) || snapshot.Origins.ContainsKey(key)) throw InvalidArchive();
                    var origin = BackupEngine.Origin.Decode(source);
                    snapshot.Origins.Add(key, BackupEngine.Origin.Decode(origin.Encode()));
                    continue;
                }
                string relative = xml.GetAttribute("path");
                CheckPath(relative);
                if (snapshot.Entries.ContainsKey(relative)) throw InvalidArchive();
                Entry entry;
                if (xml.Name == "folder") entry = new Entry(relative, null, 0, DateTime.MinValue);
                else if (xml.Name == "file")
                {
                    string digest = xml.GetAttribute("hash");
                    long bytes;
                    if (digest == null || !Hash.IsMatch(digest) || !long.TryParse(xml.GetAttribute("size"), out bytes) || bytes < 0)
                        throw InvalidArchive();
                    entry = new Entry(relative, digest, bytes, XmlConvert.ToDateTime(xml.GetAttribute("modified"), XmlDateTimeSerializationMode.Utc));
                }
                else throw InvalidArchive();
                snapshot.Entries.Add(relative, entry);
            }
            foreach (var entry in snapshot.Entries.Values)
            {
                string parent = ParentOf(entry.Relative);
                Entry directory;
                if (string.IsNullOrEmpty(parent) ? !entry.Directory || !snapshot.Origins.ContainsKey(entry.Relative) :
                    !snapshot.Entries.TryGetValue(parent, out directory) || !directory.Directory) throw InvalidArchive();
            }
            return snapshot;
        }
    }

    internal static BackupEngine.CopyResult Restore(Snapshot snapshot, Entry selected, string destination,
        CancellationToken cancel, Action<int, int, string> progress)
    {
        string safe = BackupEngine.SafeDirectory(destination);
        if (BackupEngine.IsInside(safe, snapshot.Version.Account)) throw new IOException(Locale.Text("Scegli una cartella fuori dall’archivio dei backup."));
        var result = new BackupEngine.CopyResult();
        if (!selected.Directory)
        {
            RestoreFile(snapshot.Version.Account, selected, safe, cancel);
            result.Files++;
            return result;
        }
        string target = BackupEngine.ChildFolder(safe, UniqueName(safe, DisplayName(snapshot, selected)));
        string prefix = selected.Relative + "\\";
        Entry[] entries = snapshot.Entries.Values.Where(entry => entry.Relative.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            .OrderBy(entry => entry.Relative.Length).ToArray();
        int processed = 0;
        foreach (var entry in entries)
        {
            cancel.ThrowIfCancellationRequested();
            progress(++processed, entries.Length, entry.Name);
            string subpath = entry.Relative.Substring(prefix.Length);
            try
            {
                string parent = ResolveChildFolder(target, ParentOf(subpath));
                if (entry.Directory) BackupEngine.ChildFolder(parent, entry.Name);
                else { RestoreFile(snapshot.Version.Account, entry, parent, cancel); result.Files++; }
            }
            catch (IOException ex) { result.Skipped++; if (result.Unavailable.Count < 10) result.Unavailable.Add(entry.Name + " · " + ex.Message); }
            catch (UnauthorizedAccessException ex) { result.Skipped++; if (result.Unavailable.Count < 10) result.Unavailable.Add(entry.Name + " · " + ex.Message); }
        }
        return result;
    }

    internal static string DisplayName(Snapshot snapshot, Entry entry)
    {
        BackupEngine.Origin origin;
        if (!snapshot.Origins.TryGetValue(entry.Relative, out origin)) return entry.Name;
        if (BackupFtp.IsAddress(origin.Path)) return new Uri(origin.Path).Host;
        string name = Path.GetFileName(origin.Path.TrimEnd('\\'));
        if (string.IsNullOrEmpty(name) || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || Reserved.IsMatch(name)) return entry.Name;
        return name;
    }

    internal static string DisplayPath(Snapshot snapshot, string relative)
    {
        int separator = relative.IndexOf('\\');
        string key = separator < 0 ? relative : relative.Substring(0, separator);
        Entry root;
        if (!snapshot.Entries.TryGetValue(key, out root)) return relative;
        return DisplayName(snapshot, root) + (separator < 0 ? "" : relative.Substring(separator));
    }

    internal static string OriginalParent(Snapshot snapshot, Entry entry)
    {
        int separator = entry.Relative.IndexOf('\\');
        if (separator < 0 || entry.Directory) return null;
        BackupEngine.Origin origin = snapshot.Origins[entry.Relative.Substring(0, separator)];
        if (BackupFtp.IsAddress(origin.Path)) return null;
        string source = BackupEngine.NormalizeLocation(origin.Path);
        return origin.IsFile ? Path.GetDirectoryName(source) : Path.Combine(source, ParentOf(entry.Relative.Substring(separator + 1)));
    }

    internal static string ParentOf(string relative)
    {
        int separator = relative.LastIndexOf('\\');
        return separator < 0 ? "" : relative.Substring(0, separator);
    }

    private static void RestoreFile(string account, Entry entry, string destination, CancellationToken cancel)
    {
        string part = Path.Combine(BackupEngine.SafeDirectory(destination), ".ripristino-" + Guid.NewGuid().ToString("N"));
        try
        {
            string objectPath = Path.Combine(PathFor(account), Objects, entry.Digest.Substring(0, 2), entry.Digest);
            using (var input = OpenRead(objectPath))
            using (var output = OpenNew(part))
            using (var hash = SHA256.Create())
            {
                if (input.Length != entry.Bytes) throw DamagedFile();
                var buffer = new byte[128 * 1024];
                int count;
                while ((count = input.Read(buffer, 0, buffer.Length)) != 0)
                {
                    cancel.ThrowIfCancellationRequested();
                    hash.TransformBlock(buffer, 0, count, buffer, 0);
                    output.Write(buffer, 0, count);
                }
                hash.TransformFinalBlock(new byte[0], 0, 0);
                if (!string.Equals(Hex(hash.Hash), entry.Digest, StringComparison.Ordinal)) throw DamagedFile();
                output.Flush(true);
            }
            cancel.ThrowIfCancellationRequested();
            File.SetLastWriteTimeUtc(part, entry.Modified);
            string folder = BackupEngine.SafeDirectory(destination);
            Move(part, Path.Combine(folder, UniqueName(folder, entry.Name)), false);
        }
        finally { RemovePending(part, () => BackupEngine.SafeDirectory(destination)); }
    }

    private static string ResolveChildFolder(string root, string relative)
    {
        if (string.IsNullOrEmpty(relative)) return root;
        foreach (string directory in relative.Split('\\')) root = BackupEngine.ChildFolder(root, directory);
        return root;
    }

    private static string UniqueName(string folder, string name)
    {
        CheckName(name);
        string candidate = name;
        string extension = Path.GetExtension(name), stem = Path.GetFileNameWithoutExtension(name);
        for (int number = 1; Exists(Path.Combine(folder, candidate)); number++)
        {
            if (number == 10000) throw new IOException(Locale.Text("Troppi file con lo stesso nome nella destinazione."));
            candidate = stem + " (" + Locale.Text("ripristinato") + " " + number + ")" + extension;
        }
        return candidate;
    }

    private static Version Header(string account, string manifest, XmlReader xml)
    {
        xml.MoveToContent();
        int skipped;
        if (xml.Name != "InfoAziBackup" || xml.GetAttribute("schema") != "1" ||
            !int.TryParse(xml.GetAttribute("skipped"), out skipped) || skipped < 0) throw InvalidArchive();
        return new Version(account, manifest, XmlConvert.ToDateTime(xml.GetAttribute("utc"), XmlDateTimeSerializationMode.Utc), skipped);
    }

    private static XmlReader Reader(Stream stream) { return XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit }); }

    private static string Join(string parent, string name) { CheckName(name); return Path.Combine(parent, name); }

    private static void CheckPath(string path)
    {
        if (string.IsNullOrEmpty(path)) throw InvalidArchive();
        foreach (string segment in path.Split('\\')) CheckName(segment);
    }

    private static void CheckName(string name)
    {
        if (string.IsNullOrEmpty(name) || name.Length > 255 || name.EndsWith(".") || name.EndsWith(" ") ||
            name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || Reserved.IsMatch(name)) throw InvalidArchive();
    }

    private static bool HasHash(string path, string digest, long bytes)
    {
        using (var file = OpenRead(path))
        using (var hash = SHA256.Create()) return file.Length == bytes && Hex(hash.ComputeHash(file)) == digest;
    }

    private static string Hex(byte[] digest) { return BitConverter.ToString(digest).Replace("-", "").ToLowerInvariant(); }

    private static void EnsurePlainFile(string path)
    {
        BackupEngine.SafeDirectory(Path.GetDirectoryName(path));
        uint attributes = GetFileAttributesW(TempCleanup.ExtendedPath(path));
        if (attributes == uint.MaxValue || (attributes & (uint)(Unavailable | FileAttributes.Directory)) != 0) throw InvalidArchive();
    }

    private static FileStream OpenRead(string path) { EnsurePlainFile(path); return Open(path, FileMode.Open, FileAccess.Read, FileShare.Read); }
    private static FileStream OpenNew(string path) { return Open(path, FileMode.CreateNew, FileAccess.Write, FileShare.None); }

    private static FileStream Open(string path, FileMode mode, FileAccess access, FileShare sharing)
    {
        SafeFileHandle handle = CreateFileW(TempCleanup.ExtendedPath(path), access == FileAccess.Read ? 0x80000000u : 0x40000000u,
            sharing, IntPtr.Zero, mode, 0x08000000, IntPtr.Zero);
        if (!handle.IsInvalid && TempCleanup.IsSamePath(handle, path)) return new FileStream(handle, access, 128 * 1024);
        int error = Marshal.GetLastWin32Error();
        handle.Dispose();
        throw error == 0 ? InvalidArchive() : new IOException(path + " · " + new System.ComponentModel.Win32Exception(error).Message);
    }

    private static bool Exists(string path) { return GetFileAttributesW(TempCleanup.ExtendedPath(path)) != uint.MaxValue; }

    private static void Move(string source, string target, bool replace)
    {
        if (!MoveFileExW(TempCleanup.ExtendedPath(source), TempCleanup.ExtendedPath(target), replace ? 9u : 8u))
            throw new IOException(new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error()).Message);
    }

    private static void RemovePending(string path, Action verify)
    {
        if (!Exists(path)) return;
        verify();
        BackupEngine.SafeDirectory(Path.GetDirectoryName(path));
        DeleteFileW(TempCleanup.ExtendedPath(path));
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, FileShare share, IntPtr attributes, FileMode mode,
        uint flags, IntPtr template);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern uint GetFileAttributesW(string name);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool MoveFileExW(string source, string destination, uint flags);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteFileW(string name);

    private static IOException InvalidArchive() { return new IOException(Locale.Text("Percorso o archivio di backup non valido.")); }
    private static IOException DamagedFile() { return new IOException(Locale.Text("La verifica di integrità del file è fallita.")); }
}
