// SPDX-License-Identifier: MPL-2.0

using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

internal sealed class ExternalBackupDisk
{
    private const uint QueryStorageProperty = 0x002D1400;
    private const int BusTypeOffset = 28;
    private const int UsbBus = 7;

    internal readonly string Root, Volume, Label;

    internal ExternalBackupDisk(string root, string volume, string label)
    {
        Root = root;
        Volume = volume;
        Label = label;
    }

    public override string ToString()
    {
        return Root + "  " + (string.IsNullOrWhiteSpace(Label) ? Locale.Text("Disco esterno") : Label);
    }

    internal static ExternalBackupDisk[] Scan()
    {
        var found = new List<ExternalBackupDisk>();
        string systemDrive = Path.GetPathRoot(Environment.SystemDirectory);
        foreach (var drive in DriveInfo.GetDrives())
        {
            try
            {
                DriveType type = drive.DriveType;
                if ((type != DriveType.Fixed && type != DriveType.Removable) ||
                    string.Equals(drive.Name, systemDrive, StringComparison.OrdinalIgnoreCase) ||
                    !drive.IsReady || (type == DriveType.Fixed && !IsUsb(drive.Name))) continue;
                string id = BackupEngine.VolumeId(drive.Name);
                if (!string.IsNullOrEmpty(id))
                    found.Add(new ExternalBackupDisk(drive.Name, id, drive.VolumeLabel));
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        return found.ToArray();
    }

    internal BackupEngine.Destination SelectFolder(BackupEngine.Destination previous, string typedPath)
    {
        string path = Root;
        if (previous != null && string.Equals(Volume, previous.Volume, StringComparison.OrdinalIgnoreCase) &&
            !string.IsNullOrEmpty(previous.Path))
        {
            string oldRoot = Path.GetPathRoot(previous.Path);
            path = Path.Combine(Root, previous.Path.Substring(oldRoot.Length));
        }
        else if (previous == null && typedPath.StartsWith(Root, StringComparison.OrdinalIgnoreCase))
        {
            path = BackupEngine.NormalizeLocation(typedPath);
        }
        return new BackupEngine.Destination(path, Volume);
    }

    internal static bool IsUsb(string root)
    {
        using (var handle = CreateFileW(@"\\.\" + root.TrimEnd('\\'), 0, FileShare.ReadWrite | FileShare.Delete,
            IntPtr.Zero, FileMode.Open, 0, IntPtr.Zero))
        {
            if (handle.IsInvalid) return false;

            // STORAGE_PROPERTY_QUERY with StorageDeviceProperty and PropertyStandardQuery.
            var query = new byte[12];
            var descriptor = new byte[1024];
            int returned;
            return DeviceIoControl(handle, QueryStorageProperty, query, query.Length, descriptor, descriptor.Length,
                out returned, IntPtr.Zero) && returned >= BusTypeOffset + sizeof(int) &&
                BitConverter.ToInt32(descriptor, BusTypeOffset) == UsbBus;
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, FileShare share, IntPtr security,
        FileMode mode, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(SafeFileHandle device, uint code, [In] byte[] input, int inputSize,
        [Out] byte[] output, int outputSize, out int returned, IntPtr overlapped);
}
