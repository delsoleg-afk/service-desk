// SPDX-License-Identifier: MPL-2.0

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Management;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Xml;
using Microsoft.Win32;

internal static class NetworkPrivacy
{
    private const string Saved = @"Software\InfoAzi\Cleaner\NetworkPrivacy";
    private const string Quad4 = "9.9.9.9,149.112.112.112";
    private const string Quad6 = "2620:fe::fe,2620:fe::9";

    internal sealed class Adapter
    {
        internal readonly NetworkInterface Interface;
        internal readonly Guid Id;
        internal Adapter(NetworkInterface nic, Guid id) { Interface = nic; Id = id; }
        public override string ToString() { return Interface.Name; }
    }

    internal static Adapter[] ActiveAdapters()
    {
        var physical = new HashSet<Guid>();
        using (var query = new ManagementObjectSearcher("SELECT GUID FROM Win32_NetworkAdapter WHERE PhysicalAdapter=TRUE"))
        using (var rows = query.Get())
            foreach (ManagementObject row in rows)
                using (row)
                {
                    Guid id;
                    if (Guid.TryParse(row["GUID"] as string, out id)) physical.Add(id);
                }
        var result = new List<Adapter>();
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            Guid id;
            if (nic.OperationalStatus == OperationalStatus.Up && Guid.TryParse(nic.Id, out id) &&
                physical.Contains(id) && nic.GetIPProperties().GatewayAddresses.Any(g => !IsUnspecified(g.Address)))
                result.Add(new Adapter(nic, id));
        }
        return result.ToArray();
    }

    private static bool IsUnspecified(IPAddress ip) { return ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any); }

    internal static string Apply(Adapter selected, bool dns, bool wifi)
    {
        return WithLock(() =>
        {
            var report = new StringBuilder();
            var current = ActiveAdapters().FirstOrDefault(adapter => adapter.Id == selected.Id);
            if (current == null) return Locale.Text("Scheda di rete scollegata o non disponibile.");
            if (DomainJoined() || NetworkInterface.GetAllNetworkInterfaces().Any(nic => nic.OperationalStatus == OperationalStatus.Up &&
                (nic.NetworkInterfaceType == NetworkInterfaceType.Ppp || nic.NetworkInterfaceType == NetworkInterfaceType.Tunnel)))
                return Locale.Text("Dominio Windows o tunnel attivo. Impostazioni di rete conservate.");
            using (var journal = Registry.CurrentUser.CreateSubKey(Saved + "\\" + current.Id.ToString("D")))
            {
                if (dns) Report(report, () => ApplyDns(current, journal));
                if (wifi) Report(report, () => ApplyWifi(current, journal));
            }
            return report.ToString().Trim();
        });
    }

    private static bool DomainJoined()
    {
        using (var query = new ManagementObjectSearcher("SELECT PartOfDomain FROM Win32_ComputerSystem"))
        using (var rows = query.Get())
            foreach (ManagementObject row in rows)
                using (row) return !Equals(row["PartOfDomain"], false);
        return true;
    }

    private static string ApplyDns(Adapter adapter, RegistryKey journal)
    {
        var report = new StringBuilder();
        var properties = adapter.Interface.GetIPProperties();
        foreach (var family in new[] { AddressFamily.InterNetwork, AddressFamily.InterNetworkV6 })
        {
            bool ipv6 = family == AddressFamily.InterNetworkV6;
            if (!properties.GatewayAddresses.Any(g => g.Address.AddressFamily == family && !IsUnspecified(g.Address))) continue;
            string requested = ipv6 ? Quad6 : Quad4;
            Report(report, () =>
            {
                string before = ReadStaticDns(adapter.Id, ipv6);
                if (before == requested) return (ipv6 ? "IPv6" : "IPv4") + " · " + requested;
                if (HasProfileDns(adapter.Id)) return Locale.Text("DNS del profilo di rete già configurato. Modifica saltata.");
                string slot = ipv6 ? "IPv6" : "IPv4";
                string saved = journal.GetValue(slot) as string;
                if (saved != null && before != saved)
                    return Locale.Text("DNS cambiati da un’altra applicazione. Modifica saltata.");
                if (saved == null) { journal.SetValue(slot, before); journal.Flush(); }
                SetDns(adapter.Id, ipv6, requested);
                if (ReadStaticDns(adapter.Id, ipv6) != requested)
                    throw new IOException(Locale.Text("Windows non ha confermato i DNS richiesti."));
                return slot + " · " + requested;
            });
        }
        return report.Length != 0 ? report.ToString().Trim() : Locale.Text("Nessun percorso Internet disponibile per i DNS.");
    }

    private static string ApplyWifi(Adapter adapter, RegistryKey journal)
    {
        if (adapter.Interface.NetworkInterfaceType != NetworkInterfaceType.Wireless80211)
            return Locale.Text("Rotazione MAC disponibile per una rete Wi-Fi compatibile.");
        using (var wlan = new Wlan())
        {
            var profile = wlan.CurrentProfile(adapter.Id);
            if (profile.Mode == "daily") return Locale.Text("Rotazione MAC giornaliera attiva per il profilo Wi-Fi.");
            using (var sha = SHA256.Create())
            using (var record = journal.CreateSubKey("WiFi\\" + BitConverter.ToString(
                sha.ComputeHash(Encoding.UTF8.GetBytes(profile.Name))).Replace("-", "")))
            {
                string before = record.GetValue("Mode") as string;
                if (before != null && before != profile.Mode)
                    return Locale.Text("Profilo Wi-Fi modificato altrove. Rotazione lasciata invariata.");
                record.SetValue("Name", profile.Name);
                record.SetValue("Mode", profile.Mode);
                record.Flush();
                wlan.SetMode(adapter, profile.Name, "daily");
            }
        }
        return Locale.Text("Rotazione MAC giornaliera attiva per il profilo Wi-Fi.");
    }

    internal static string Restore()
    {
        return WithLock(() =>
        {
            var report = new StringBuilder();
            using (var root = Registry.CurrentUser.OpenSubKey(Saved, true))
            {
                if (root == null) return Locale.Text("Nessun ripristino di rete da eseguire.");
                foreach (string key in root.GetSubKeyNames())
                {
                    Guid id;
                    if (!Guid.TryParse(key, out id)) continue;
                    var nic = NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(item =>
                    {
                        Guid found;
                        return Guid.TryParse(item.Id, out found) && found == id;
                    });
                    using (var journal = root.OpenSubKey(key, true))
                    {
                        if (journal == null) continue;
                        foreach (string slot in new[] { "IPv4", "IPv6" })
                        {
                            string before = journal.GetValue(slot) as string;
                            if (before == null) continue;
                            Report(report, () =>
                            {
                                bool v6 = slot == "IPv6";
                                string current = ReadStaticDns(id, v6);
                                if (current == (v6 ? Quad6 : Quad4))
                                {
                                    SetDns(id, v6, NormalizeDns(before, v6));
                                    if (ReadStaticDns(id, v6) != NormalizeDns(before, v6))
                                        throw new IOException(Locale.Text("Windows non ha confermato il ripristino dei DNS."));
                                }
                                else if (current != before) return Locale.Text("DNS cambiati da un’altra applicazione. Modifica saltata.");
                                journal.DeleteValue(slot, false);
                                return slot + " · " + Locale.Text("Impostazioni DNS ripristinate.");
                            });
                        }
                        using (var profiles = journal.OpenSubKey("WiFi", true))
                        {
                            if (profiles == null) continue;
                            foreach (string entry in profiles.GetSubKeyNames())
                                Report(report, () =>
                                {
                                    if (nic == null) return Locale.Text("Scheda di rete scollegata o non disponibile.");
                                    using (var wlan = new Wlan())
                                    using (var record = profiles.OpenSubKey(entry))
                                    {
                                        if (record == null) return "";
                                        string name = record.GetValue("Name") as string;
                                        string mode = record.GetValue("Mode") as string;
                                        var profile = wlan.Profile(id, name);
                                        if (profile.Mode == "daily") wlan.SetMode(new Adapter(nic, id), name, mode);
                                        else if (profile.Mode != mode) return Locale.Text("Profilo Wi-Fi modificato altrove. Rotazione lasciata invariata.");
                                    }
                                    profiles.DeleteSubKey(entry, false);
                                    return Locale.Text("Rotazione MAC ripristinata.");
                                });
                        }
                    }
                }
            }
            return report.Length == 0 ? Locale.Text("Nessun ripristino di rete da eseguire.") : report.ToString().Trim();
        });
    }

    private static void Report(StringBuilder report, Func<string> action)
    {
        try { report.AppendLine(action()); }
        catch (Exception ex) { report.AppendLine(ex.Message); }
    }

    private static string WithLock(Func<string> action)
    {
        using (var gate = new Mutex(false, @"Local\InfoAziNetworkPrivacy-" + BackupEngine.AccountId()))
        {
            if (!BackupEngine.TryEnter(gate)) return Locale.Text("Una configurazione di rete è già in corso.");
            try { return action(); }
            finally { gate.ReleaseMutex(); }
        }
    }

    private static string ReadStaticDns(Guid id, bool ipv6)
    {
        string service = ipv6 ? "Tcpip6" : "Tcpip";
        using (var key = Registry.LocalMachine.OpenSubKey(
            @"SYSTEM\CurrentControlSet\Services\" + service + @"\Parameters\Interfaces\" + id.ToString("B")))
        {
            object value = key == null ? null : key.GetValue("NameServer");
            return NormalizeDns(value as string ?? string.Join(",", value as string[] ?? new string[0]), ipv6);
        }
    }

    internal static string NormalizeDns(string value, bool ipv6)
    {
        var ips = new List<string>();
        foreach (string part in value.Split(new[] { ',', ';', ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
        {
            IPAddress address;
            if (!IPAddress.TryParse(part, out address) ||
                address.AddressFamily != (ipv6 ? AddressFamily.InterNetworkV6 : AddressFamily.InterNetwork))
                throw new IOException(Locale.Text("Formato DNS non riconosciuto. Modifica saltata."));
            ips.Add(address.ToString());
        }
        return string.Join(",", ips);
    }

    private static bool HasProfileDns(Guid id)
    {
        var settings = new DnsSettings { Version = 1 };
        Check(GetInterfaceDnsSettings(id, ref settings));
        try { return !string.IsNullOrEmpty(Marshal.PtrToStringUni(settings.ProfileNameServer)); }
        finally { FreeInterfaceDnsSettings(ref settings); }
    }

    private static void SetDns(Guid id, bool ipv6, string value)
    {
        IntPtr buffer = Marshal.StringToHGlobalUni(value);
        try
        {
            var settings = new DnsSettings { Version = 1, Flags = ipv6 ? 3UL : 2UL, NameServer = buffer };
            Check(SetInterfaceDnsSettings(id, ref settings));
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    private static void Check(uint error)
    {
        if (error != 0) throw new Win32Exception(unchecked((int)error));
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DnsSettings
    {
        public uint Version;
        public ulong Flags;
        public IntPtr Domain, NameServer, SearchList;
        public uint RegistrationEnabled, RegisterAdapterName, EnableLLMNR, QueryAdapterName;
        public IntPtr ProfileNameServer;
    }
    [DllImport("iphlpapi.dll")] private static extern uint GetInterfaceDnsSettings(Guid id, ref DnsSettings settings);
    [DllImport("iphlpapi.dll")] private static extern uint SetInterfaceDnsSettings(Guid id, ref DnsSettings settings);
    [DllImport("iphlpapi.dll")] private static extern void FreeInterfaceDnsSettings(ref DnsSettings settings);

    private sealed class Wlan : IDisposable
    {
        private readonly IntPtr handle;
        internal Wlan()
        {
            uint version;
            Check(WlanOpenHandle(2, IntPtr.Zero, out version, out handle));
        }
        public void Dispose() { WlanCloseHandle(handle, IntPtr.Zero); }

        internal WifiProfile CurrentProfile(Guid id)
        {
            int length, opcodeType;
            IntPtr data;
            Check(WlanQueryInterface(handle, ref id, 7, IntPtr.Zero, out length, out data, out opcodeType));
            try
            {
                if (length < 520 || Marshal.ReadInt32(data) != 1)
                    throw new IOException(Locale.Text("Nessun profilo Wi-Fi connesso."));
                return Profile(id, Marshal.PtrToStringUni(IntPtr.Add(data, 8), 256).TrimEnd('\0'));
            }
            finally { WlanFreeMemory(data); }
        }

        internal WifiProfile Profile(Guid id, string name)
        {
            if (string.IsNullOrEmpty(name)) throw new IOException(Locale.Text("Nessun profilo Wi-Fi connesso."));
            IntPtr xml;
            uint flags = 0, access;
            Check(WlanGetProfile(handle, ref id, name, IntPtr.Zero, out xml, ref flags, out access));
            try
            {
                if ((flags & 1) != 0) throw new IOException(Locale.Text("Profilo Wi-Fi gestito da criteri Windows."));
                return ParseWifiProfile(name, Marshal.PtrToStringUni(xml));
            }
            finally { WlanFreeMemory(xml); }
        }

        internal void SetMode(Adapter adapter, string name, string mode)
        {
            if (mode != "yes" && mode != "no" && mode != "daily") throw new ArgumentException();
            if (name.IndexOf('"') >= 0 || name.Any(char.IsControl) || name.EndsWith("\\", StringComparison.Ordinal) ||
                adapter.Interface.Name.IndexOf('"') >= 0 || adapter.Interface.Name.Any(char.IsControl) ||
                adapter.Interface.Name.EndsWith("\\", StringComparison.Ordinal))
                throw new IOException(Locale.Text("Nome della rete Wi-Fi non supportato."));
            var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "netsh.exe"),
                "wlan set profileparameter name=\"" + name + "\" interface=\"" + adapter.Interface.Name +
                "\" Randomization=" + mode)
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            using (var process = Process.Start(start))
            {
                var stdout = process.StandardOutput.ReadToEndAsync();
                var stderr = process.StandardError.ReadToEndAsync();
                if (!process.WaitForExit(8000))
                    throw new IOException(Locale.Text("Windows non ha completato la modifica Wi-Fi."));
                if (process.ExitCode != 0 || Profile(adapter.Id, name).Mode != mode)
                    throw new IOException(Locale.Text("Questo profilo Wi-Fi non consente la rotazione richiesta.") + " " +
                        (stdout.GetAwaiter().GetResult() + " " + stderr.GetAwaiter().GetResult()).Trim());
            }
        }
    }

    internal sealed class WifiProfile
    {
        internal readonly string Name, Mode;
        internal WifiProfile(string name, string mode) { Name = name; Mode = mode; }
    }

    internal static WifiProfile ParseWifiProfile(string name, string xml)
    {
        var profile = new XmlDocument { XmlResolver = null };
        using (var reader = XmlReader.Create(new StringReader(xml), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit }))
            profile.Load(reader);
        var security = profile.SelectSingleNode("/*[local-name()='WLANProfile']/*[local-name()='MSM']/*[local-name()='security']");
        var authentication = security == null ? null : security.SelectSingleNode(
            "*[local-name()='authEncryption']/*[local-name()='authentication']");
        if (authentication == null || !new[] { "open", "WPA2PSK", "WPAPSK", "WPA3SAE", "OWE" }
                .Contains(authentication.InnerText, StringComparer.OrdinalIgnoreCase))
            throw new IOException(Locale.Text("Profilo Wi-Fi aziendale o non riconosciuto. Rotazione saltata."));
        var mac = profile.SelectSingleNode("/*[local-name()='WLANProfile']/*[local-name()='MacRandomization']");
        bool on = Flag(mac, "enableRandomization");
        return new WifiProfile(name, on ? (Flag(mac, "randomizeEveryday") ? "daily" : "yes") : "no");
    }

    private static bool Flag(XmlNode node, string name)
    {
        var child = node == null ? null : node.SelectSingleNode("*[local-name()='" + name + "']");
        return child != null && (child.InnerText == "true" || child.InnerText == "1");
    }

    [DllImport("wlanapi.dll")] private static extern uint WlanOpenHandle(uint client, IntPtr unused, out uint version, out IntPtr handle);
    [DllImport("wlanapi.dll")] private static extern uint WlanCloseHandle(IntPtr handle, IntPtr unused);
    [DllImport("wlanapi.dll")] private static extern void WlanFreeMemory(IntPtr memory);
    [DllImport("wlanapi.dll")] private static extern uint WlanQueryInterface(IntPtr handle, ref Guid id, int opcode, IntPtr unused, out int length, out IntPtr data, out int type);
    [DllImport("wlanapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)] private static extern uint WlanGetProfile(IntPtr handle, ref Guid id, string name, IntPtr unused, out IntPtr xml, ref uint flags, out uint access);
}
