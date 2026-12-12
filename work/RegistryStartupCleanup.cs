// SPDX-License-Identifier: MPL-2.0

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

internal static class WindowsAppCommand
{
    private static readonly Regex Command = new Regex(
        @"^\s*(?:""(?<exe>[^""]+\.exe)""|(?<exe>[^""\r\n]+?\.exe))(?=\s|$)(?<args>.*)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    internal static bool TrySplit(string value, bool allowUnquotedSpaces, out string executable, out string arguments)
    {
        executable = arguments = "";
        if (string.IsNullOrWhiteSpace(value) || value.Length > 32000) return false;
        string expanded = Environment.ExpandEnvironmentVariables(value).Trim();
        Match match = Command.Match(expanded);
        if (!match.Success) return false;
        executable = match.Groups["exe"].Value;
        arguments = match.Groups["args"].Value.TrimStart();
        if (executable.Length < 7 || !char.IsLetter(executable[0]) || executable[1] != ':' || executable[2] != '\\' ||
            executable.IndexOfAny(new[] { '/', '%', '?', '*', '\r', '\n', '\0' }) >= 0 ||
            executable.IndexOf(':', 2) >= 0 || (!allowUnquotedSpaces && expanded[0] != '"' && executable.Contains(" ")))
            return false;
        try { return string.Equals(Path.GetFullPath(executable), executable, StringComparison.OrdinalIgnoreCase); }
        catch (ArgumentException) { return false; }
        catch (IOException) { return false; }
        catch (NotSupportedException) { return false; }
    }
}

internal static class RegistryStartupCleanup
{
    private const string Run = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string Store = @"Software\InfoAzi\Cleaner\RegistryCleanup";
    private const string Recovery = "Recovery";
    private const string Seen = "Seen";
    private const int ObservationDays = 7;

    internal sealed class Entry
    {
        internal readonly string Name, Value, Backup;
        internal readonly RegistryValueKind Kind;
        internal readonly DateTime SavedUtc;
        internal Entry(string name, string value, RegistryValueKind kind, string backup = null, DateTime savedUtc = default(DateTime))
        {
            Name = name; Value = value; Kind = kind; Backup = backup; SavedUtc = savedUtc;
        }
    }

    internal static bool Automatic
    {
        get
        {
            using (var settings = Registry.CurrentUser.OpenSubKey(Store))
                return settings != null && Equals(settings.GetValue("Automatic"), 1);
        }
        set
        {
            using (var settings = Registry.CurrentUser.CreateSubKey(Store))
                settings.SetValue("Automatic", value ? 1 : 0, RegistryValueKind.DWord);
        }
    }

    internal static Task<string> StartOnOpen()
    {
        return Task.Run(() =>
        {
            try
            {
                if (!Automatic) return Locale.Text("Pulizia automatica del registro disattivata.");
                return Change((startup, store) =>
                {
                    int removed = ObserveAndClean(startup, store, ProgramFolders(), DateTime.UtcNow);
                    return string.Format(Locale.Text("Pulizia automatica del registro · {0} voci rimosse. Controllo dei candidati su 7 giorni."), removed);
                });
            }
            catch (Exception ex) { return Locale.Text("Pulizia del registro interrotta. ") + ex.Message; }
        });
    }

    internal static int ObserveAndClean(RegistryKey startup, RegistryKey store, string[] roots, DateTime now)
    {
        int removed = 0;
        using (var seen = store.CreateSubKey(Seen))
        {
            var ids = new HashSet<string>();
            foreach (Entry entry in Scan(startup, roots))
            {
                string id = Fingerprint(entry);
                ids.Add(id);
                object ticks = seen.GetValue(id);
                if (!(ticks is long) || (long)ticks <= 0 || (long)ticks > now.Ticks)
                    seen.SetValue(id, now.Ticks, RegistryValueKind.QWord);
                else if (now.Ticks - (long)ticks >= TimeSpan.FromDays(ObservationDays).Ticks &&
                    Remove(startup, store, entry, roots))
                {
                    removed++;
                    ids.Remove(id);
                }
            }
            foreach (string id in seen.GetValueNames().Where(id => !ids.Contains(id)))
                seen.DeleteValue(id, false);
        }
        return removed;
    }

    internal static Entry[] Candidates()
    {
        using (var startup = Registry.CurrentUser.OpenSubKey(Run))
            return Scan(startup, ProgramFolders());
    }

    internal static Entry[] Backups()
    {
        using (var backups = Registry.CurrentUser.OpenSubKey(Store + "\\" + Recovery))
        {
            if (backups == null) return new Entry[0];
            var entries = new List<Entry>();
            foreach (string id in backups.GetSubKeyNames())
            {
                using (var backup = backups.OpenSubKey(id))
                {
                    if (backup == null) continue;
                    string name = backup.GetValue("Name") as string;
                    int kind = backup.GetValue("Kind", 0) as int? ?? 0;
                    string value = backup.GetValue("Value", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
                    long ticks = backup.GetValue("SavedUtc", 0L) as long? ?? 0L;
                    if (!string.IsNullOrEmpty(name) && value != null && ticks > 0 && ticks <= DateTime.MaxValue.Ticks &&
                        (kind == (int)RegistryValueKind.String || kind == (int)RegistryValueKind.ExpandString))
                        entries.Add(new Entry(name, value, (RegistryValueKind)kind, id, new DateTime(ticks, DateTimeKind.Utc)));
                }
            }
            return entries.OrderByDescending(entry => entry.SavedUtc).ToArray();
        }
    }

    internal static string Clean(Entry[] entries)
    {
        return Change((startup, store) =>
        {
            string[] roots = ProgramFolders();
            int removed = entries.Count(entry => Remove(startup, store, entry, roots));
            return string.Format(Locale.Text("Voci rimosse e salvate per il ripristino: {0}. Voci saltate: {1}."),
                removed, entries.Length - removed);
        });
    }

    internal static string Restore(Entry entry)
    {
        return Change((startup, store) =>
            RestoreAt(startup, store, entry) ? Locale.Text("Voce di avvio ripristinata.") :
                Locale.Text("Esiste già una voce con questo nome. Ripristino saltato."));
    }

    internal static bool RestoreAt(RegistryKey startup, RegistryKey store, Entry entry)
    {
        if (startup.GetValueNames().Contains(entry.Name, StringComparer.OrdinalIgnoreCase)) return false;
        startup.SetValue(entry.Name, entry.Value, entry.Kind);
        startup.Flush();
        using (var backups = store.OpenSubKey(Recovery, true))
        {
            if (backups != null) backups.DeleteSubKey(entry.Backup, false);
        }
        using (var seen = store.OpenSubKey(Seen, true))
        {
            if (seen != null) seen.DeleteValue(Fingerprint(entry), false);
        }
        return true;
    }

    private static string Change(Func<RegistryKey, RegistryKey, string> action)
    {
        using (var gate = new Mutex(false, @"Local\InfoAziRegistryCleaner-" + BackupEngine.AccountId()))
        {
            if (!BackupEngine.TryEnter(gate)) return Locale.Text("Pulizia del registro già in corso.");
            try
            {
                using (var startup = Registry.CurrentUser.CreateSubKey(Run))
                using (var store = Registry.CurrentUser.CreateSubKey(Store))
                    return action(startup, store);
            }
            finally { gate.ReleaseMutex(); }
        }
    }

    private static Entry[] Scan(RegistryKey startup, string[] roots)
    {
        if (startup == null) return new Entry[0];
        return startup.GetValueNames().Where(name => name.Length != 0)
            .Select(name => Read(startup, name)).Where(entry => entry != null && IsMissing(entry.Value, roots))
            .OrderBy(entry => entry.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    internal static bool Remove(RegistryKey startup, RegistryKey store, Entry entry, string[] roots)
    {
        if (!StillMissing(startup, entry, roots)) return false;
        string key = Recovery + "\\" + Guid.NewGuid().ToString("N");
        using (var backup = store.CreateSubKey(key))
        {
            backup.SetValue("Name", entry.Name);
            backup.SetValue("Value", entry.Value, RegistryValueKind.String);
            backup.SetValue("Kind", (int)entry.Kind, RegistryValueKind.DWord);
            backup.SetValue("SavedUtc", DateTime.UtcNow.Ticks, RegistryValueKind.QWord);
            backup.Flush();
        }
        if (!StillMissing(startup, entry, roots))
        {
            store.DeleteSubKeyTree(key, false);
            return false;
        }
        startup.DeleteValue(entry.Name, false);
        return true;
    }

    private static bool StillMissing(RegistryKey startup, Entry original, string[] roots)
    {
        Entry current = Read(startup, original.Name);
        return current != null && original.Kind == current.Kind && original.Value == current.Value &&
            IsMissing(current.Value, roots);
    }

    private static Entry Read(RegistryKey startup, string name)
    {
        try
        {
            string value = startup.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
            if (value == null) return null;
            RegistryValueKind kind = startup.GetValueKind(name);
            return kind == RegistryValueKind.ExpandString || kind == RegistryValueKind.String ? new Entry(name, value, kind) : null;
        }
        catch (IOException) { return null; }
    }

    private static string[] ProgramFolders()
    {
        string system = Path.GetPathRoot(Environment.SystemDirectory);
        return new[] { Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86) }
            .Where(root => root.Length != 0 && string.Equals(Path.GetPathRoot(root), system, StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    internal static bool IsMissing(string command, string[] roots)
    {
        string exe, arguments;
        if (!WindowsAppCommand.TrySplit(command, false, out exe, out arguments)) return false;
        string parent = Path.GetDirectoryName(exe);
        string root = roots.FirstOrDefault(folder => parent.StartsWith(folder.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase));
        if (root == null) return false;
        foreach (string part in exe.Substring(root.Length).Split(new[] { '\\' }, StringSplitOptions.RemoveEmptyEntries))
            if (part.EndsWith(".", StringComparison.Ordinal) || part.EndsWith(" ", StringComparison.Ordinal)) return false;
        if (!DefinitelyMissing(parent) || !DefinitelyMissing(exe)) return false;
        try
        {
            for (string ancestor = Path.GetDirectoryName(parent); ancestor != null; ancestor = Path.GetDirectoryName(ancestor))
            {
                if (ancestor.Length < root.Length) break;
                if (DefinitelyMissing(ancestor)) continue;
                TempCleanup.SafeRoot(ancestor);
                return true;
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return false;
    }

    private static bool DefinitelyMissing(string path)
    {
        if (GetFileAttributesW(path) != uint.MaxValue) return false;
        int error = Marshal.GetLastWin32Error();
        return error == 2 || error == 3;
    }

    private static string Fingerprint(Entry entry)
    {
        using (var sha = SHA256.Create())
            return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(entry.Name.ToUpperInvariant() + "\0" +
                ((int)entry.Kind).ToString(CultureInfo.InvariantCulture) + "\0" + entry.Value))).Replace("-", "");
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern uint GetFileAttributesW(string path);
}
