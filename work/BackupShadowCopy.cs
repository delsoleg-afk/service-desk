// SPDX-License-Identifier: MPL-2.0

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

internal sealed class BackupShadowCopy : IDisposable
{
    private const string RegistryRoot = @"SOFTWARE\InfoAzi\Cleaner\BackupShadow";
    private static readonly Regex Device = new Regex(@"^\\\\\?\\GLOBALROOT\\Device\\HarddiskVolumeShadowCopy[0-9]+$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private readonly Dictionary<string, string> paths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    private IntPtr components;
    internal int Count { get { return paths.Count; } }

    internal void Create(string[] plan)
    {
        var roots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string value in BackupEngine.PlanSources(plan))
        {
            string path = BackupEngine.Origin.Decode(value).Path;
            string root = LocalRoot(path);
            if (root == null) continue;
            try
            {
                var drive = new DriveInfo(root);
                if (drive.DriveType == DriveType.Fixed && drive.IsReady && drive.DriveFormat == "NTFS")
                {
                    string volume = BackupEngine.VolumeId(root);
                    if (volume != null) roots.Add(volume);
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        if (roots.Count == 0) return;
        Check(CreateVssBackupComponentsInternal(out components));
        Check(Method<Init>(components, 5)(components, IntPtr.Zero)); // InitializeForBackup
        Check(Method<Context>(components, 35)(components, 0x10)); // VSS_CTX_FILE_SHARE_BACKUP
        Guid set;
        Check(Method<StartSet>(components, 36)(components, out set));
        var ids = new Dictionary<string, Guid>(StringComparer.OrdinalIgnoreCase);
        foreach (string root in roots)
        {
            Guid id;
            Check(Method<AddVolume>(components, 37)(components, root, Guid.Empty, out id));
            ids.Add(root, id);
        }
        IntPtr operation;
        Check(Method<StartOperation>(components, 38)(components, out operation));
        try
        {
            Check(Method<AsyncWait>(operation, 4)(operation, 120000));
            int status, reserved;
            Check(Method<AsyncStatus>(operation, 5)(operation, out status, out reserved));
            Check(status);
            if (status != 0x0004230A)
            {
                Method<AsyncCancel>(operation, 3)(operation);
                throw new IOException(Locale.Text("Windows non ha completato l’istantanea VSS."));
            }
        }
        finally { Marshal.Release(operation); }
        foreach (var item in ids)
        {
            SnapshotProperties properties;
            Check(Method<GetProperties>(components, 42)(components, item.Value, out properties));
            try
            {
                string device = Marshal.PtrToStringUni(properties.Device);
                if (!IsShadowDevice(device))
                    throw new IOException(Locale.Text("Percorso dell’istantanea VSS non valido."));
                paths.Add(item.Key, device);
            }
            finally { VssFreeSnapshotPropertiesInternal(ref properties); }
        }
    }

    internal static string LocalRoot(string path)
    {
        return path != null && path.Length >= 3 && char.IsLetter(path[0]) && path[1] == ':' && path[2] == '\\'
            ? path.Substring(0, 3) : null;
    }

    internal static bool IsShadowDevice(string path) { return path != null && Device.IsMatch(path); }

    internal void Publish()
    {
        using (var registry = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
        using (var key = registry.CreateSubKey(RegistryRoot + "\\" + BackupEngine.AccountId()))
            key.SetValue("Volumes", paths.Select(pair => pair.Key + "|" + pair.Value).ToArray(), RegistryValueKind.MultiString);
    }

    internal static IDictionary<string, string> Read()
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        using (var registry = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
        using (var key = registry.OpenSubKey(RegistryRoot + "\\" + BackupEngine.AccountId()))
        {
            var entries = key == null ? null : key.GetValue("Volumes") as string[];
            if (entries == null) return result;
            foreach (string entry in entries)
            {
                string[] pair = entry.Split('|');
                if (pair.Length == 2 && ManagedBackupDisk.ValidEnrollment(new[] { pair[0], "VSS" }) && IsShadowDevice(pair[1]))
                    result[pair[0]] = pair[1];
            }
        }
        return result;
    }

    internal static void Unpublish()
    {
        using (var registry = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
        using (var key = registry.OpenSubKey(RegistryRoot + "\\" + BackupEngine.AccountId(), true))
            if (key != null) key.DeleteValue("Volumes", false);
    }

    internal static string Source(string origin, IDictionary<string, string> snapshots)
    {
        string root = LocalRoot(origin);
        if (root == null || snapshots == null || snapshots.Count == 0) return null;
        string volume = BackupEngine.VolumeId(root);
        string device;
        if (volume == null || !snapshots.TryGetValue(volume, out device)) return null;
        string path = device + "\\";
        string[] segments = origin.Substring(root.Length).TrimEnd('\\').Split(new[] { '\\' }, StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < segments.Length; i++)
        {
            string segment = segments[i];
            if (segment == "." || segment == ".." || segment.EndsWith(".", StringComparison.Ordinal) ||
                segment.EndsWith(" ", StringComparison.Ordinal) || segment.IndexOf(':') >= 0)
                throw new IOException(Locale.Text("Percorso dell’istantanea VSS non valido."));
            path = path.TrimEnd('\\') + "\\" + segment;
            uint attrs = GetFileAttributesW(path);
            if (attrs == uint.MaxValue) throw LastError();
            if (((FileAttributes)attrs & (FileAttributes.ReparsePoint | FileAttributes.Offline)) != 0)
                throw new IOException(Locale.Text("L’origine è un collegamento o un file non disponibile localmente."));
        }
        return path;
    }

    internal static IEnumerable<Entry> Entries(string pattern)
    {
        FindData data;
        using (var find = FindFirstFileW(pattern, out data))
        {
            if (find.IsInvalid)
            {
                int error = Marshal.GetLastWin32Error();
                if (error == 2) yield break;
                throw Error(error);
            }
            do
            {
                if (data.Name != "." && data.Name != "..")
                    yield return new Entry
                    {
                        Name = data.Name, Attributes = (FileAttributes)data.Attributes,
                        Length = ((long)data.SizeHigh << 32) | data.SizeLow,
                        Modified = DateTime.FromFileTimeUtc(((long)data.ModifiedHigh << 32) | data.ModifiedLow)
                    };
            } while (FindNextFileW(find, out data));
            int last = Marshal.GetLastWin32Error();
            if (last != 18) throw Error(last);
        }
    }

    internal static Stream OpenFile(string path)
    {
        var file = CreateFileW(path, 0x80000000, 7, IntPtr.Zero, 3, 0x08200000, IntPtr.Zero);
        if (!file.IsInvalid)
            try { return new FileStream(file, FileAccess.Read); }
            catch { file.Dispose(); throw; }
        var error = LastError();
        file.Dispose();
        throw error;
    }

    internal sealed class Entry
    {
        internal string Name;
        internal FileAttributes Attributes;
        internal long Length;
        internal DateTime Modified;
    }

    public void Dispose()
    {
        if (components == IntPtr.Zero) return;
        // Windows automatically releases only this nonpersistent snapshot set.
        Marshal.Release(components);
        components = IntPtr.Zero;
    }

    private static IOException LastError() { return Error(Marshal.GetLastWin32Error()); }
    private static IOException Error(int code) { return new IOException(new Win32Exception(code).Message); }

    private static void Check(int status)
    {
        if (status < 0) throw new IOException("VSS 0x" + ((uint)status).ToString("X8", CultureInfo.InvariantCulture));
    }

    // IVssBackupComponents and IVssAsync slot numbers follow the Windows SDK headers.
    private static T Method<T>(IntPtr ptr, int slot) where T : class
    {
        var table = Marshal.ReadIntPtr(ptr);
        return (object)Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(table, slot * IntPtr.Size), typeof(T)) as T;
    }

    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int Init(IntPtr self, IntPtr xml);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int Context(IntPtr self, int context);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int StartSet(IntPtr self, out Guid id);
    [UnmanagedFunctionPointer(CallingConvention.StdCall, CharSet = CharSet.Unicode)] private delegate int AddVolume(IntPtr self, string volume, Guid provider, out Guid id);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int StartOperation(IntPtr self, out IntPtr operation);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int AsyncCancel(IntPtr self);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int AsyncWait(IntPtr self, uint ms);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int AsyncStatus(IntPtr self, out int status, out int reserved);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int GetProperties(IntPtr self, Guid id, out SnapshotProperties properties);
    [DllImport("vssapi.dll", ExactSpelling = true)] private static extern int CreateVssBackupComponentsInternal(out IntPtr components);
    [DllImport("vssapi.dll", ExactSpelling = true)] private static extern void VssFreeSnapshotPropertiesInternal(ref SnapshotProperties properties);

    [StructLayout(LayoutKind.Sequential)]
    private struct SnapshotProperties
    {
        private Guid id, set;
        private int count;
        internal IntPtr Device;
        private IntPtr volume, origin, service, exposedName, exposedPath;
        private Guid provider;
        private int attributes;
        private long timestamp;
        private int state;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct FindData
    {
        internal uint Attributes, CreatedLow, CreatedHigh, AccessLow, AccessHigh, ModifiedLow, ModifiedHigh;
        internal uint SizeHigh, SizeLow, Reserved0, Reserved1;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] internal string Name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 14)] internal string AlternateName;
    }

    private sealed class FindHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        public FindHandle() : base(true) { }
        protected override bool ReleaseHandle() { return FindClose(handle); }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)] private static extern FindHandle FindFirstFileW(string pattern, out FindData data);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)] private static extern bool FindNextFileW(FindHandle find, out FindData data);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool FindClose(IntPtr find);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)] private static extern uint GetFileAttributesW(string path);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)] private static extern SafeFileHandle CreateFileW(string path, uint access, uint share, IntPtr security, uint mode, uint flags, IntPtr template);
}
