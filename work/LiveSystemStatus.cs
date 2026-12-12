// SPDX-License-Identifier: MPL-2.0

using System;
using System.Collections.Generic;
using System.Linq;
using System.Management;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Windows.Forms;

internal static class LiveSystemStatus
{
    private static readonly object CacheLock = new object();
    private static HashSet<Guid> physical;
    private static DateTime refreshAt;

    internal static NetworkInterface[] ConnectedAdapters()
    {
        HashSet<Guid> known;
        lock (CacheLock)
        {
            if (DateTime.UtcNow >= refreshAt)
            {
                try
                {
                    using (var query = new ManagementObjectSearcher("SELECT GUID FROM Win32_NetworkAdapter WHERE PhysicalAdapter = True"))
                    using (var entries = query.Get())
                    {
                        var ids = new HashSet<Guid>();
                        foreach (ManagementObject item in entries)
                            using (item)
                            {
                                Guid id;
                                if (Guid.TryParse(item["GUID"] as string, out id)) ids.Add(id);
                            }
                        physical = ids;
                    }
                }
                catch (ManagementException) { }
                catch (UnauthorizedAccessException) { }
                catch (COMException) { }
                refreshAt = DateTime.UtcNow.AddMinutes(1);
            }
            known = physical;
        }
        try
        {
            return NetworkInterface.GetAllNetworkInterfaces().Where(adapter =>
            {
                Guid id;
                return adapter.OperationalStatus == OperationalStatus.Up &&
                    (IsEthernet(adapter) || adapter.NetworkInterfaceType == NetworkInterfaceType.Wireless80211) &&
                    known != null && Guid.TryParse(adapter.Id, out id) && known.Contains(id);
            }).ToArray();
        }
        catch (NetworkInformationException) { return new NetworkInterface[0]; }
    }

    internal static bool IsEthernet(NetworkInterface adapter)
    {
        switch (adapter.NetworkInterfaceType)
        {
            case NetworkInterfaceType.Ethernet:
            case NetworkInterfaceType.GigabitEthernet:
            case NetworkInterfaceType.FastEthernetFx:
            case NetworkInterfaceType.FastEthernetT:
                return true;
            default:
                return false;
        }
    }

    internal static double? DischargeWatts()
    {
        BatteryState battery;
        if (CallNtPowerInformation(5, IntPtr.Zero, 0, out battery, Marshal.SizeOf(typeof(BatteryState))) != 0 ||
            battery.Present == 0 || battery.Online != 0 || battery.Discharging == 0) return null;
        long milliwatts = Math.Abs((long)battery.Rate);
        return milliwatts > 0 && milliwatts < 1000000 ? (double?)milliwatts / 1000 : null;
    }

    internal static bool CpuTimes(out ulong idle, out ulong total)
    {
        ulong kernel, user;
        bool read = GetSystemTimes(out idle, out kernel, out user);
        total = kernel + user;
        return read;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BatteryState
    {
        internal byte Online, Present, Charging, Discharging;
        internal uint Spare, Capacity, Remaining;
        internal int Rate;
        internal uint EstimatedTime, Alert1, Alert2;
    }

    [DllImport("powrprof.dll")]
    private static extern uint CallNtPowerInformation(int level, IntPtr input, int inputSize, out BatteryState output, int outputSize);
    [DllImport("kernel32.dll")]
    private static extern bool GetSystemTimes(out ulong idle, out ulong kernel, out ulong user);
}
