// SPDX-License-Identifier: MPL-2.0

using System;
using System.IO;
using System.Management;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

internal static class BackupDriveEject
{
    private const uint StorageDeviceNumber = 0x002D1080;
    private const uint DiskDevice = 7;
    private const uint NoSuchDeviceNode = 0x0D;
    private const uint RemoveVetoed = 0x17;
    private const uint DeviceCapabilities = 0x10;
    private const uint Removable = 0x04;
    private const uint DeviceService = 0x05;

    internal static bool CanEject(string path, string expectedVolume)
    {
        uint disk;
        return TryIdentify(path, expectedVolume, out disk);
    }

    internal static string EjectIdle(string path, string expectedVolume)
    {
        using (var gate = BackupEngine.OpenGate())
        {
            if (!BackupEngine.TryEnter(gate)) return Locale.Text("Un backup InfoAzi è già in corso.");
            try { return Eject(path, expectedVolume); }
            finally { gate.ReleaseMutex(); }
        }
    }

    internal static string Eject(string path, string expectedVolume)
    {
        try
        {
            uint disk, currentDisk;
            if (!TryIdentify(path, expectedVolume, out disk))
                return Locale.Text("Espulsione disponibile per un disco USB esterno identificato.");
            string instance = FindDiskInstance(disk);
            uint node;
            if (instance == null || CM_Locate_DevNodeW(out node, instance, 0) != 0)
                return Locale.Text("Windows non ha identificato il dispositivo da espellere.");

            uint candidate = FindRemovableNode(node);
            if (candidate == 0 || !TryIdentify(path, expectedVolume, out currentDisk) || currentDisk != disk ||
                !string.Equals(instance, FindDiskInstance(disk), StringComparison.OrdinalIgnoreCase))
                return Locale.Text("Windows non ha identificato il dispositivo da espellere.");

            var name = new StringBuilder(260);
            int veto;
            uint code = CM_Request_Device_EjectW(candidate, out veto, name, name.Capacity, 0);
            if (code == RemoveVetoed)
                return Locale.Text("Windows ha rifiutato l’espulsione. Chiudi i file e le app che usano il disco e riprova.");
            if (code != 0)
                return string.Format(Locale.Text("Espulsione non riuscita (codice Windows 0x{0:X}). Usa Rimozione sicura dell’hardware."), code);
            for (int i = 0; i < 24; i++)
            {
                if (BackupEngine.FindVolume(expectedVolume) == null)
                    return Locale.Text("Unità USB espulsa. Scollegala fisicamente e ricollegala quando serve il prossimo backup.");
                Thread.Sleep(250);
            }
            return Locale.Text("Windows ha avviato l’espulsione. Controlla lo stato dell’unità prima di scollegarla.");
        }
        catch (Exception ex)
        {
            return Locale.Text("Espulsione non riuscita. ") + ex.Message;
        }
    }

    private static bool TryIdentify(string path, string expectedVolume, out uint disk)
    {
        disk = 0;
        if (string.IsNullOrEmpty(path) || string.IsNullOrEmpty(expectedVolume)) return false;
        string root = Path.GetPathRoot(path);
        string system = Path.GetPathRoot(Environment.SystemDirectory);
        uint systemDisk;
        return root != null && root.Length == 3 && root[1] == ':' && root[2] == '\\' &&
            !string.Equals(root, system, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(BackupEngine.VolumeId(root), expectedVolume, StringComparison.OrdinalIgnoreCase) &&
            ExternalBackupDisk.IsUsb(root) && TryDiskNumber(root, out disk) &&
            TryDiskNumber(system, out systemDisk) && disk != systemDisk;
    }

    internal static bool TryDiskNumber(string root, out uint disk)
    {
        disk = 0;
        using (var handle = CreateFileW(@"\\.\" + root.TrimEnd('\\'), 0, FileShare.ReadWrite | FileShare.Delete,
            IntPtr.Zero, FileMode.Open, 0, IntPtr.Zero))
        {
            var buffer = new byte[12];
            int length;
            if (handle.IsInvalid || !DeviceIoControl(handle, StorageDeviceNumber, IntPtr.Zero, 0, buffer,
                buffer.Length, out length, IntPtr.Zero) || length != buffer.Length ||
                BitConverter.ToUInt32(buffer, 0) != DiskDevice) return false;
            disk = BitConverter.ToUInt32(buffer, 4);
            return disk != uint.MaxValue;
        }
    }

    private static string FindDiskInstance(uint disk)
    {
        using (var query = new ManagementObjectSearcher(
            new ManagementScope(), new ObjectQuery("SELECT PNPDeviceID FROM Win32_DiskDrive WHERE Index = " +
                disk.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            new EnumerationOptions { Timeout = TimeSpan.FromSeconds(6), ReturnImmediately = true }))
        using (var results = query.Get())
            foreach (ManagementObject device in results)
                using (device)
                    return device["PNPDeviceID"] as string;
        return null;
    }

    private static uint FindRemovableNode(uint disk)
    {
        if (IsRemovable(disk)) return disk;
        uint parent, child, sibling;
        if (CM_Get_Parent(out parent, disk, 0) != 0 || CM_Get_Child(out child, parent, 0) != 0 || child != disk ||
            CM_Get_Sibling(out sibling, child, 0) != NoSuchDeviceNode || !IsRemovable(parent)) return 0;
        var instance = new StringBuilder(260);
        if (CM_Get_Device_IDW(parent, instance, instance.Capacity, 0) != 0 ||
            !instance.ToString().StartsWith(@"USB\VID_", StringComparison.OrdinalIgnoreCase)) return 0;
        byte[] service = ReadProperty(parent, DeviceService, 260);
        if (service == null) return 0;
        string driver = Encoding.Unicode.GetString(service).TrimEnd('\0');
        return driver.Equals("USBSTOR", StringComparison.OrdinalIgnoreCase) ||
            driver.Equals("UASPStor", StringComparison.OrdinalIgnoreCase) ? parent : 0;
    }

    private static bool IsRemovable(uint node)
    {
        byte[] value = ReadProperty(node, DeviceCapabilities, sizeof(uint));
        return value != null && value.Length == sizeof(uint) && (BitConverter.ToUInt32(value, 0) & Removable) != 0;
    }

    private static byte[] ReadProperty(uint node, uint property, int capacity)
    {
        var value = new byte[capacity];
        uint type;
        int length = capacity;
        if (CM_Get_DevNode_Registry_PropertyW(node, property, out type, value, ref length, 0) != 0 ||
            length <= 0 || length > capacity) return null;
        Array.Resize(ref value, length);
        return value;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, FileShare share, IntPtr security,
        FileMode mode, uint flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(SafeFileHandle handle, uint code, IntPtr input, int inputSize,
        [Out] byte[] output, int size, out int returned, IntPtr overlapped);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint CM_Locate_DevNodeW(out uint node, string instance, uint flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint CM_Request_Device_EjectW(uint node, out int veto, StringBuilder name, int size, uint flags);
    [DllImport("cfgmgr32.dll")]
    private static extern uint CM_Get_Parent(out uint parent, uint child, uint flags);
    [DllImport("cfgmgr32.dll")]
    private static extern uint CM_Get_Child(out uint child, uint parent, uint flags);
    [DllImport("cfgmgr32.dll")]
    private static extern uint CM_Get_Sibling(out uint sibling, uint node, uint flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint CM_Get_Device_IDW(uint node, StringBuilder id, int capacity, uint flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint CM_Get_DevNode_Registry_PropertyW(uint node, uint property, out uint type,
        [Out] byte[] value, ref int size, uint flags);
}
