// SPDX-License-Identifier: MPL-2.0

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using Microsoft.Win32;

internal static class AppRemoval
{
    private const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall";
    private static readonly string[] CacheNames = { "Cache", "Caches", "Code Cache", "GPUCache", "CrashDumps", "Logs", "Temp" };
    private static readonly string[] SharedFolders = { "Common Files", "WindowsApps", "ModifiableWindowsApps",
        "Microsoft", "Windows Kits", "Windows Defender", "Internet Explorer", "Windows NT", "Reference Assemblies" };

    internal sealed class App
    {
        internal string Name, Publisher, Version, Location, Command, QuietCommand, Icon, Key, PackageFamily;
        internal RegistryHive Hive;
        internal RegistryView View;
        internal bool Msi, Package, NoRemove;
        internal DateTime InstallDate, LastLaunchUtc;
        internal string Id { get { return Package ? "Store|" + PackageFamily : Hive + "|" + View + "|" + Key; } }
    }

    internal sealed class Residue
    {
        internal readonly string Path;
        internal readonly List<TempCandidate> Files;
        internal Residue(string path, List<TempCandidate> files) { Path = path; Files = files; }
    }

    internal static App[] Installed()
    {
        var apps = new List<App>();
        var views = Environment.Is64BitOperatingSystem
            ? new[] { RegistryView.Registry64, RegistryView.Registry32 } : new[] { RegistryView.Default };
        foreach (RegistryHive hive in new[] { RegistryHive.LocalMachine, RegistryHive.CurrentUser })
            foreach (RegistryView view in views)
                using (var root = RegistryKey.OpenBaseKey(hive, view))
                using (var keys = root.OpenSubKey(UninstallKey))
                {
                    if (keys == null) continue;
                    foreach (string name in keys.GetSubKeyNames())
                        using (var key = keys.OpenSubKey(name))
                        {
                            var app = ReadDesktop(key, hive, view, name);
                            if (app != null) apps.Add(app);
                        }
                }
        return apps.GroupBy(app => new { app.Hive, app.Key, app.Name, app.Command, app.QuietCommand, app.Location })
            .Select(group => group.First()).OrderBy(app => app.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    internal static App[] Inventory(out string notice)
    {
        var desktop = Installed();
        App[] packaged;
        notice = "";
        try { packaged = AppPackageRemoval.Installed(); }
        catch (Exception ex) { packaged = new App[0]; notice = ex.Message; }
        var combined = desktop.Concat(packaged).OrderBy(app => app.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
        try { AppUseEvidence.MarkDormant(combined); }
        catch (Exception)
        {
            notice += (notice.Length > 0 ? Environment.NewLine : "") +
                Locale.Text("La cronologia di avvio non è disponibile.");
        }
        return combined;
    }

    private static App ReadDesktop(RegistryKey key, RegistryHive hive, RegistryView view, string name)
    {
        if (key == null || Equals(key.GetValue("SystemComponent"), 1) || key.GetValue("ParentKeyName") != null) return null;
        string title = key.GetValue("DisplayName") as string;
        if (string.IsNullOrWhiteSpace(title)) return null;
        DateTime date;
        DateTime.TryParseExact(key.GetValue("InstallDate") as string, "yyyyMMdd", CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeLocal | DateTimeStyles.AdjustToUniversal, out date);
        object noRemove = key.GetValue("NoRemove");
        return new App
        {
            Name = title.Trim(), Publisher = key.GetValue("Publisher") as string ?? "",
            Version = key.GetValue("DisplayVersion") as string ?? "", Command = key.GetValue("UninstallString") as string,
            QuietCommand = key.GetValue("QuietUninstallString") as string, Icon = key.GetValue("DisplayIcon") as string,
            Location = key.GetValue("InstallLocation") as string, Key = name, InstallDate = date, Hive = hive,
            View = view, Msi = Equals(key.GetValue("WindowsInstaller"), 1), NoRemove = noRemove != null && !Equals(noRemove, 0)
        };
    }

    internal static bool TryCommand(App app, out string executable, out string arguments)
    {
        Guid product;
        if (app.Msi && Guid.TryParseExact(app.Key, "B", out product))
        {
            executable = Path.Combine(Environment.SystemDirectory, "msiexec.exe");
            arguments = "/x " + product.ToString("B");
            return true;
        }
        return WindowsAppCommand.TrySplit(app.Command, true, out executable, out arguments);
    }

    internal static bool CanRemove(App app)
    {
        string executable, arguments;
        return PlanCommand(app, out executable, out arguments) != Mode.Unavailable && File.Exists(executable);
    }

    internal enum Mode { Unavailable, Silent, Interactive }

    internal static Mode PlanCommand(App app, out string executable, out string arguments)
    {
        executable = arguments = "";
        if (app.NoRemove || string.Equals(app.Name, "InfoAzi PC Sprint", StringComparison.OrdinalIgnoreCase) ||
            (string.Equals(app.Name, InfoAziBrand.ProductName, StringComparison.OrdinalIgnoreCase) &&
             string.Equals(app.Publisher, "InfoAzi", StringComparison.OrdinalIgnoreCase)))
            return Mode.Unavailable;
        if (app.Package)
        {
            if (!AppPackageRemoval.ValidIdentity(app.Key)) return Mode.Unavailable;
            executable = AppPackageRemoval.PowerShell;
            arguments = AppPackageRemoval.RemovalArguments(app.Key);
            return Mode.Silent;
        }
        Guid product;
        if (app.Msi && Guid.TryParseExact(app.Key, "B", out product))
        {
            executable = Path.Combine(Environment.SystemDirectory, "msiexec.exe");
            arguments = "/x " + product.ToString("B") + " /quiet /norestart";
            return Mode.Silent;
        }
        if (WindowsAppCommand.TrySplit(app.QuietCommand, true, out executable, out arguments) && File.Exists(executable))
            return Mode.Silent;
        return TryCommand(app, out executable, out arguments) ? Mode.Interactive : Mode.Unavailable;
    }

    internal enum ResultState { Removed, Absent, PendingRestart, NotConfirmed }

    internal static ResultState Uninstall(App app, Action<string> progress)
    {
        if (!IsRegistered(app)) return ResultState.Absent;
        if (!app.Package)
        {
            App current;
            using (var root = RegistryKey.OpenBaseKey(app.Hive, app.View))
            using (var key = root.OpenSubKey(UninstallKey + "\\" + app.Key))
                current = ReadDesktop(key, app.Hive, app.View, app.Key);
            if (current == null || current.Name != app.Name || current.Version != app.Version ||
                current.Command != app.Command || current.QuietCommand != app.QuietCommand || current.Msi != app.Msi)
                throw new IOException(Locale.Text("La voce è cambiata. Aggiorna l’elenco e conferma di nuovo."));
            app = current;
        }

        string executable, arguments;
        Mode mode = PlanCommand(app, out executable, out arguments);
        if (mode == Mode.Unavailable || !File.Exists(executable))
            throw new IOException(Locale.Text("Il comando registrato non è disponibile. Usa App installate di Windows."));
        progress(mode == Mode.Interactive
            ? Locale.Text("Completa eventuali passaggi nella finestra del produttore.")
            : Locale.Text("Windows sta eseguendo la disinstallazione automatica."));
        int exit = AppUninstallProcess.RunInteractive(executable, arguments,
            app.Msi && app.Hive == RegistryHive.LocalMachine && mode == Mode.Silent &&
            Path.GetFileName(executable).Equals("msiexec.exe", StringComparison.OrdinalIgnoreCase),
            () => progress(Locale.Text("In attesa del programma di disinstallazione…")));
        if (app.Msi && (exit == 3010 || exit == 1641)) return ResultState.PendingRestart;
        if (!IsRegistered(app)) return ResultState.Removed;
        if (exit == AppUninstallProcess.UserCancelled || exit == 1602) throw new IOException(Locale.Text("Disinstallazione annullata."));
        if (exit == AppUninstallProcess.WorkerFailed)
            throw new IOException(Locale.Text("Windows non ha potuto avviare il disinstallatore."));
        if (exit != 0)
            throw new IOException(string.Format(Locale.Text("Il disinstallatore ha restituito il codice {0}."),
                "0x" + unchecked((uint)exit).ToString("X8", CultureInfo.InvariantCulture)));
        // Some launchers finish before their registered uninstall entry disappears.
        for (int i = 0; i < 8; i++)
        {
            Thread.Sleep(750);
            if (!IsRegistered(app)) return ResultState.Removed;
        }
        return ResultState.NotConfirmed;
    }

    internal static void OpenSettings()
    {
        using (Process.Start(new ProcessStartInfo("ms-settings:appsfeatures") { UseShellExecute = true })) { }
    }

    private static bool IsRegistered(App app)
    {
        if (app.Package) return AppPackageRemoval.Registered(app.PackageFamily);
        using (var root = RegistryKey.OpenBaseKey(app.Hive, app.View))
        using (var key = root.OpenSubKey(UninstallKey + "\\" + app.Key))
            return key != null && !string.IsNullOrWhiteSpace(key.GetValue("DisplayName") as string);
    }

    internal static string InstallFolder(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        string path = Environment.ExpandEnvironmentVariables(value).Trim().Trim('"').TrimEnd('\\');
        if (path.Length < 4 || path[1] != ':' || path[2] != '\\' || path.IndexOf(':', 2) >= 0) return null;
        try
        {
            string full = Path.GetFullPath(path);
            if (!string.Equals(full, path, StringComparison.OrdinalIgnoreCase)) return null;
            return full;
        }
        catch (ArgumentException) { return null; }
        catch (IOException) { return null; }
        catch (NotSupportedException) { return null; }
    }

    internal static bool IsInside(string path, string parent)
    {
        return path != null && path.StartsWith(parent.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);
    }

    internal static bool Overlaps(string a, string b)
    {
        return a != null && b != null && (a.Equals(b, StringComparison.OrdinalIgnoreCase) || IsInside(a, b) || IsInside(b, a));
    }

    private static string ResidueRoot(App app)
    {
        if (app.Package) return null;
        if (IsRegistered(app)) throw new IOException(Locale.Text("L’app risulta ancora installata. Completa la disinstallazione e riprova."));
        string path = InstallFolder(app.Location);
        if (path == null || !Directory.Exists(path)) return null;
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var roots = new[] { Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), Path.Combine(local, "Programs") };
        string parent = roots.FirstOrDefault(folder => folder.Length != 0 && IsInside(path, folder));
        if (parent == null || SharedFolders.Contains(Path.GetFileName(path), StringComparer.OrdinalIgnoreCase) ||
            Overlaps(path, AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\'))) return null;
        path = TempCleanup.SafeRoot(path);
        if (Installed().Any(other => UsesFolder(other, path)))
            throw new IOException(Locale.Text("Cartella condivisa con un’app installata. Residui esclusi."));
        return path;
    }

    private static bool UsesFolder(App app, string folder)
    {
        if (Overlaps(InstallFolder(app.Location), folder)) return true;
        string executable, arguments;
        return TryCommand(app, out executable, out arguments) && IsInside(executable, folder);
    }

    internal static Residue[] FindResidues(App app, Action<string> progress)
    {
        string root = ResidueRoot(app);
        if (root == null) return new Residue[0];
        var leftovers = new List<Residue>();
        foreach (string name in CacheNames)
        {
            string path = Path.Combine(root, name);
            if (!Directory.Exists(path) || (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) continue;
            progress(path);
            var files = TempCleanup.FindBefore(path, DateTime.MaxValue, true);
            if (files.Count > 0) leftovers.Add(new Residue(path, files));
        }
        return leftovers.ToArray();
    }

    internal static string CleanResidues(App app, Residue[] residues, Action<string> progress)
    {
        string root = ResidueRoot(app);
        if (root == null) return Locale.Text("Nessun residuo idoneo trovato.");
        int removed = 0, skipped = 0;
        long bytes = 0;
        foreach (var residue in residues)
        {
            if (!string.Equals(Path.GetDirectoryName(residue.Path), root, StringComparison.OrdinalIgnoreCase) ||
                !CacheNames.Contains(Path.GetFileName(residue.Path), StringComparer.OrdinalIgnoreCase)) continue;
            progress(residue.Path);
            foreach (var file in residue.Files)
            {
                if (TempCleanup.DeleteBefore(residue.Path, file, DateTime.MaxValue, true))
                {
                    removed++;
                    bytes += file.Length;
                }
                else skipped++;
            }
        }
        return string.Format(Locale.Text("Residui rimossi: {0} file · {1} liberati · {2} saltati."),
            removed, WindowsToolWindow.FormatBytes(bytes), skipped);
    }
}
