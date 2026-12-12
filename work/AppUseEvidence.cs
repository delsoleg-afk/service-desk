// SPDX-License-Identifier: MPL-2.0

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security;
using System.Text.RegularExpressions;
using Microsoft.Win32;

internal static class AppUseEvidence
{
    internal const int DormantDays = 90;
    private const string UserAssist = @"Software\Microsoft\Windows\CurrentVersion\Explorer\UserAssist";
    private const string Run = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private static readonly DateTime Earliest = new DateTime(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    internal static void MarkDormant(AppRemoval.App[] apps)
    {
        DateTime now = DateTime.UtcNow;
        var launches = Launches(now);
        if (launches.Count == 0) return;
        var active = BackgroundExecutables();
        foreach (var app in apps)
        {
            if (!AppRemoval.CanRemove(app)) continue;
            string icon = IconExecutable(app.Icon);
            string folder = AppRemoval.InstallFolder(app.Location);
            if (folder != null && apps.Any(other => other != app &&
                AppRemoval.Overlaps(folder, AppRemoval.InstallFolder(other.Location)))) folder = null;
            if (!app.Package && icon == null && folder == null) continue;

            string packagePrefix = app.Package ? app.PackageFamily + "!" : null;
            if (active.Any(path => Matches(path, icon, folder, packagePrefix))) continue;
            DateTime seen = launches.Where(entry => Matches(entry.Key, icon, folder, packagePrefix))
                .Select(entry => entry.Value).DefaultIfEmpty().Max();
            if (IsDormant(seen, app.InstallDate, now)) app.LastLaunchUtc = seen;
        }
    }

    internal static bool IsDormant(DateTime seen, DateTime installed, DateTime now)
    {
        return seen >= Earliest && seen >= installed && seen <= now.AddDays(-DormantDays);
    }

    private static bool Matches(string path, string icon, string folder, string packagePrefix)
    {
        return (packagePrefix != null && path.StartsWith(packagePrefix, StringComparison.OrdinalIgnoreCase)) ||
            (icon != null && path.Equals(icon, StringComparison.OrdinalIgnoreCase)) ||
            (folder != null && AppRemoval.IsInside(path, folder));
    }

    private static string IconExecutable(string icon)
    {
        string executable, arguments;
        return !string.IsNullOrWhiteSpace(icon) &&
            WindowsAppCommand.TrySplit(Regex.Replace(icon, @",\s*-?\d+$", ""), true, out executable, out arguments)
            ? executable : null;
    }

    private static Dictionary<string, DateTime> Launches(DateTime now)
    {
        var launches = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using (var root = Registry.CurrentUser.OpenSubKey(UserAssist))
            {
                if (root == null) return launches;
                foreach (string group in root.GetSubKeyNames())
                    using (var count = root.OpenSubKey(group + "\\Count"))
                    {
                        if (count == null) continue;
                        foreach (string value in count.GetValueNames())
                        {
                            DateTime timestamp = ParseLaunch(count.GetValue(value) as byte[], now);
                            string path = Environment.ExpandEnvironmentVariables(DecodeName(value));
                            DateTime prior;
                            if (timestamp != default(DateTime) &&
                                (!launches.TryGetValue(path, out prior) || prior < timestamp))
                                launches[path] = timestamp;
                        }
                    }
            }
        }
        catch (SecurityException) { }
        catch (UnauthorizedAccessException) { }
        return launches;
    }

    internal static DateTime ParseLaunch(byte[] data, DateTime now)
    {
        // Only the Windows UserAssist format with its eight-byte FILETIME at offset 60.
        if (data == null || data.Length != 72) return default(DateTime);
        long ticks = BitConverter.ToInt64(data, 60);
        return ticks >= Earliest.ToFileTimeUtc() && ticks <= now.ToFileTimeUtc()
            ? DateTime.FromFileTimeUtc(ticks) : default(DateTime);
    }

    internal static string DecodeName(string value)
    {
        return new string(value.Select(character => character >= 'A' && character <= 'Z'
            ? (char)('A' + (character - 'A' + 13) % 26)
            : character >= 'a' && character <= 'z' ? (char)('a' + (character - 'a' + 13) % 26) : character).ToArray());
    }

    private static HashSet<string> BackgroundExecutables()
    {
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var process in Process.GetProcesses())
            using (process)
                try
                {
                    var module = process.MainModule;
                    if (module != null) paths.Add(module.FileName);
                }
                catch (Win32Exception) { }
                catch (InvalidOperationException) { }
                catch (NotSupportedException) { }
        foreach (RegistryHive hive in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
            foreach (RegistryView view in Environment.Is64BitOperatingSystem
                ? new[] { RegistryView.Registry64, RegistryView.Registry32 } : new[] { RegistryView.Default })
                using (var root = RegistryKey.OpenBaseKey(hive, view))
                using (var key = root.OpenSubKey(Run))
                {
                    if (key == null) continue;
                    foreach (string value in key.GetValueNames()) AddCommand(paths, key.GetValue(value) as string);
                }
        using (var services = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services"))
            if (services != null)
                foreach (string service in services.GetSubKeyNames())
                    using (var key = services.OpenSubKey(service))
                        if (key != null) AddCommand(paths, key.GetValue("ImagePath") as string);
        return paths;
    }

    private static void AddCommand(HashSet<string> paths, string command)
    {
        string executable, arguments;
        if (WindowsAppCommand.TrySplit(command, true, out executable, out arguments)) paths.Add(executable);
    }
}
