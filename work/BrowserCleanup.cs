// SPDX-License-Identifier: MPL-2.0

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

internal static class BrowserCleanup
{
    private const string Preferences = @"Software\InfoAzi\Cleaner";
    private const string Automatic = "CacheBrowserAutomatica";
    private const string FirefoxProfiles = @"Mozilla\Firefox\Profiles";
    private const string FirefoxStore = @"Packages\Mozilla.Firefox_n80bbvh6b1yt2\LocalCache\";
    private static readonly Browser[] Browsers = {
        new Browser("Chrome", "chrome", @"Google\Chrome\User Data", @"Google\Chrome Beta\User Data",
            @"Google\Chrome Dev\User Data", @"Google\Chrome SxS\User Data"),
        new Browser("Edge", "msedge", @"Microsoft\Edge\User Data", @"Microsoft\Edge Beta\User Data",
            @"Microsoft\Edge Dev\User Data", @"Microsoft\Edge SxS\User Data"),
        new Browser("Firefox", "firefox", Layout.Gecko, FirefoxProfiles,
            FirefoxStore + @"Local\" + FirefoxProfiles, FirefoxStore + @"Roaming\" + FirefoxProfiles),
        new Browser("Brave", "brave", @"BraveSoftware\Brave-Browser\User Data"),
        new Browser("Opera", "opera", Layout.Opera, @"Opera Software\Opera Stable"),
        new Browser("Opera GX", "opera", Layout.Opera, @"Opera Software\Opera GX Stable"),
        new Browser("Vivaldi", "vivaldi", @"Vivaldi\User Data"),
        new Browser("Chromium", "chrome", @"Chromium\User Data"),
        new Browser("DuckDuckGo", "DuckDuckGo",
            @"Packages\DuckDuckGo.DesktopBrowser_ya2fgkz3nks94\LocalState\DDGWebView")
            { BackgroundProcess = "DuckDuckGo.WebView" }
    };

    internal static bool IsEnabled()
    {
        using (var key = Registry.CurrentUser.OpenSubKey(Preferences))
            return key != null && Equals(key.GetValue(Automatic), 1);
    }

    internal static void SetEnabled(bool enabled)
    {
        using (var key = Registry.CurrentUser.CreateSubKey(Preferences))
            key.SetValue(Automatic, enabled ? 1 : 0, RegistryValueKind.DWord);
    }

    internal static Task<string> StartOnOpen()
    {
        return Task.Run(() =>
        {
            try
            {
                return IsEnabled() ? Run(DateTime.UtcNow.AddDays(-7), true)
                    : Locale.Text("La pulizia automatica delle cache è disattivata.");
            }
            catch (IOException ex) { return ex.Message; }
            catch (UnauthorizedAccessException ex) { return ex.Message; }
            catch (System.Security.SecurityException ex) { return ex.Message; }
        });
    }

    internal static CacheOption[] CacheOptions(string local = null, string roaming = null, bool includePersonalData = false)
    {
        if (local == null)
        {
            local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        }
        return Browsers.Where(browser => browser.FindRoots(local, roaming).Any())
            .SelectMany(browser => includePersonalData ? browser.Options : browser.Caches).ToArray();
    }

    internal static string[] OpenBrowsers(CacheOption[] options)
    {
        return Browsers.Where(browser => browser.Options.Any(options.Contains) && browser.IsOpen(IsRunning))
            .Select(browser => browser.Name).ToArray();
    }

    internal static bool IsSupportedProcess(string processName)
    {
        return Browsers.Any(browser => browser.HasProcess(processName));
    }

    internal static bool IsSelectedProcess(CacheOption[] options, Process process)
    {
        var matching = Browsers.Where(browser => browser.HasProcess(process.ProcessName)).ToArray();
        var selected = matching.Where(browser => browser.Options.Any(options.Contains)).ToArray();
        if (selected.Length == 0) return false;
        if (selected.Length == matching.Length) return true;

        // Some browsers share an executable name. A partial selection needs positive identification.
        var module = process.MainModule;
        string identity = module.FileName + " " + module.FileVersionInfo.ProductName;
        bool chromium = identity.IndexOf("Chromium", StringComparison.OrdinalIgnoreCase) >= 0;
        bool operaGx = identity.IndexOf("Opera GX", StringComparison.OrdinalIgnoreCase) >= 0;
        return selected.Any(browser =>
            (browser.Name == "Chromium" && chromium) ||
            (browser.Name == "Chrome" && !chromium && identity.IndexOf("Google Chrome", StringComparison.OrdinalIgnoreCase) >= 0) ||
            (browser.Name == "Opera GX" && operaGx) ||
            (browser.Name == "Opera" && !operaGx && identity.IndexOf("Opera", StringComparison.OrdinalIgnoreCase) >= 0));
    }

    internal static string Run(DateTime cutoff, bool delete, bool thorough = false, Action<string> progress = null,
        CacheOption[] options = null, Action<int, int> count = null)
    {
        string sid;
        using (var identity = WindowsIdentity.GetCurrent()) sid = identity.User.Value;
        using (var gate = new Mutex(false, @"Local\InfoAziBrowser-" + sid))
        {
            bool entered;
            try { entered = gate.WaitOne(0); }
            catch (AbandonedMutexException) { entered = true; }
            if (!entered) return Locale.Text("La pulizia delle cache è già in corso.");
            try
            {
                return RunAt(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    cutoff, delete, IsRunning, thorough, progress, options,
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), count);
            }
            finally { gate.ReleaseMutex(); }
        }
    }

    internal static string RunAt(string local, DateTime cutoff, bool delete, Func<string, bool> isRunning,
        bool thorough = false, Action<string> progress = null, CacheOption[] options = null, string roaming = null,
        Action<int, int> count = null)
    {
        local = TempCleanup.SafeRoot(local);
        var report = new StringBuilder();
        if (progress != null) progress(Locale.Text("Ricerca dei profili dei browser…"));
        if (count != null) count(0, 0);
        foreach (Browser browser in Browsers)
        {
            var selected = options == null ? browser.Caches : browser.Options.Where(options.Contains).ToArray();
            if (selected.Length == 0) continue;
            string[] roots = browser.FindRoots(local, roaming).ToArray();
            if (roots.Length == 0) continue;
            if (browser.IsOpen(isRunning))
            {
                report.AppendLine(browser.Name + Locale.Text(" è aperto, anche in background. Dati selezionati saltati."));
                continue;
            }
            int files = 0, skipped = 0, inaccessible = 0;
            long bytes = 0;
            bool open = false;
            if (progress != null) progress(Locale.Text("Analisi delle cache di ") + browser.Name + "…");
            foreach (string folder in roots)
            {
                string[] caches;
                try { caches = FindCacheFolders(folder, browser.ProfileLayout, selected.Where(option => !option.Personal).ToArray()).ToArray(); }
                catch (IOException) { inaccessible++; continue; }
                catch (UnauthorizedAccessException) { inaccessible++; continue; }
                foreach (string cache in caches)
                {
                    if (browser.IsOpen(isRunning)) { open = true; break; }
                    if (count != null) count(0, 0);
                    List<TempCandidate> candidates;
                    try { candidates = TempCleanup.FindBefore(cache, cutoff, thorough); }
                    catch (IOException) { inaccessible++; continue; }
                    catch (UnauthorizedAccessException) { inaccessible++; continue; }
                    if (browser.IsOpen(isRunning)) { open = true; break; }
                    if (delete && progress != null && candidates.Count > 0)
                        progress(string.Format(Locale.Text("{0} · pulizia {1} · {2} file già rimossi"),
                            browser.Name, Path.GetFileName(cache), files));
                    var elapsed = Stopwatch.StartNew();
                    for (int i = 0; i < candidates.Count; i++)
                    {
                        if (count != null && i % 25 == 0) count(i, candidates.Count);
                        TempCandidate file = candidates[i];
                        if (elapsed.ElapsedMilliseconds >= 500)
                        {
                            if (browser.IsOpen(isRunning)) { open = true; break; }
                            if (delete && progress != null)
                                progress(string.Format(Locale.Text("{0} · {1} file rimossi · {2} liberati"),
                                    browser.Name, files, WindowsToolWindow.FormatBytes(bytes)));
                            elapsed.Restart();
                        }
                        if (delete && !TempCleanup.DeleteBefore(cache, file, cutoff, thorough))
                        {
                            skipped++;
                            continue;
                        }
                        files++;
                        bytes += file.Length;
                    }
                    if (open) break;
                    if (count != null) count(candidates.Count, candidates.Count);
                }
                if (open) break;
            }
            if (selected.Any(choice => !choice.Personal))
            {
                report.Append(browser.Name).Append(" — ");
                if (files == 0 && skipped == 0 && inaccessible == 0 && !open)
                    report.Append(thorough ? Locale.Text("Nessun file di cache rimovibile trovato.") : Locale.Text("Nessun file di cache datato trovato."));
                else
                    report.AppendFormat(Locale.Text("{0} file {1}, {2}."), files,
                        delete ? Locale.Text("rimossi") : Locale.Text("disponibili"), WindowsToolWindow.FormatBytes(bytes));
                if (skipped != 0) report.AppendFormat(Locale.Text(" File in uso, protetti o cambiati: {0}."), skipped);
                if (inaccessible != 0) report.AppendFormat(Locale.Text(" Cartelle cache non accessibili: {0}."), inaccessible);
                if (open) report.Append(Locale.Text(" Il browser si è aperto durante il controllo. Operazione su questa cache interrotta."));
                report.AppendLine();
            }
            foreach (var option in selected.Where(choice => choice.Personal))
            {
                if (progress != null) progress(browser.Name + " · " + Locale.Text(option.Label));
                report.AppendLine(CleanPersonalData(browser, roots, option, delete, isRunning));
            }
        }
        return report.Length == 0 ? Locale.Text("Nessuna cache selezionata disponibile.") : report.ToString().TrimEnd();
    }

    private static IEnumerable<string> FindCacheFolders(string root, Layout layout, CacheOption[] options)
    {
        root = TempCleanup.SafeRoot(root);
        var caches = options.SelectMany(option => option.RootFolders.Select(folder => Path.Combine(root, folder)))
            .Concat(FindProfiles(root, layout).SelectMany(profile => options.Select(option => Path.Combine(profile, option.ProfileFolder))));
        return caches.Where(Directory.Exists);
    }

    private static IEnumerable<string> FindProfiles(string root, Layout layout)
    {
        var profiles = new DirectoryInfo(TempCleanup.SafeRoot(root)).EnumerateDirectories()
            .Where(profile => (profile.Attributes & FileAttributes.ReparsePoint) == 0 &&
                (layout == Layout.Gecko || IsChromiumProfile(profile)))
            .Select(profile => profile.FullName);
        return layout == Layout.Opera ? new[] { root }.Concat(profiles) : profiles;
    }

    private static string CleanPersonalData(Browser browser, string[] roots, CacheOption option, bool delete, Func<string, bool> isRunning)
    {
        int files = 0, skipped = 0;
        long bytes = 0;
        foreach (string root in roots)
        {
            try
            {
                foreach (string profile in FindProfiles(root, browser.ProfileLayout))
                foreach (string name in option.RootFolders)
                {
                    if (browser.IsOpen(isRunning)) { skipped++; break; }
                    string primary = Path.Combine(profile, name);
                    string parent = Path.GetDirectoryName(primary);
                    if (!Directory.Exists(parent)) continue;
                    TempCleanup.SafeRoot(parent);
                    string[] group = new[] { primary, primary + "-wal", primary + "-shm", primary + "-journal" };
                    foreach (string path in group)
                    {
                        if (browser.IsOpen(isRunning)) { skipped++; break; }
                        var file = new FileInfo(path);
                        if (!file.Exists) continue;
                        var candidate = new TempCandidate(file);
                        if ((file.Attributes & (FileAttributes.ReparsePoint | FileAttributes.System)) != 0 ||
                            (delete && !TempCleanup.DeleteBefore(profile, candidate, DateTime.MaxValue, true)))
                        {
                            skipped++;
                            break; // Keep database sidecars if the primary is busy or protected.
                        }
                        files++;
                        bytes += candidate.Length;
                    }
                }
            }
            catch (IOException) { skipped++; }
            catch (UnauthorizedAccessException) { skipped++; }
        }
        return string.Format(Locale.Text("{0} · {1}: {2} file {3}, {4}. Elementi in uso o saltati: {5}."),
            browser.Name, Locale.Text(option.Label), files, Locale.Text(delete ? "rimossi" : "disponibili"),
            WindowsToolWindow.FormatBytes(bytes), skipped);
    }

    private static bool IsChromiumProfile(DirectoryInfo profile)
    {
        string name = profile.Name;
        int number;
        return name.Equals("Default", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("Guest Profile", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("System Profile", StringComparison.OrdinalIgnoreCase) ||
            (name.StartsWith("Profile ", StringComparison.OrdinalIgnoreCase) &&
                int.TryParse(name.Substring(8), out number)) ||
            File.Exists(Path.Combine(profile.FullName, "Preferences"));
    }

    internal sealed class CacheOption
    {
        internal readonly string Browser, Label, ProfileFolder;
        internal readonly string[] RootFolders;
        internal readonly bool Recommended;
        internal readonly bool Personal;

        internal CacheOption(string browser, string label, string profileFolder, bool recommended,
            params string[] rootFolders)
        {
            Browser = browser;
            Label = label;
            ProfileFolder = profileFolder;
            RootFolders = rootFolders;
            Recommended = recommended;
        }

        internal CacheOption(string browser, string label, params string[] files)
            : this(browser, label, null, false, files) { Personal = true; }
    }

    private enum Layout { Chromium, Opera, Gecko }

    private static bool IsRunning(string processName)
    {
        Process[] processes = Process.GetProcessesByName(processName);
        foreach (Process process in processes) process.Dispose();
        return processes.Length != 0;
    }

    private sealed class Browser
    {
        internal readonly string Name;
        internal readonly Layout ProfileLayout;
        internal readonly CacheOption[] Caches;
        internal readonly CacheOption[] Options;
        private readonly string process;
        private readonly string[] folders;
        internal string BackgroundProcess;

        internal Browser(string name, string process, params string[] folders)
            : this(name, process, Layout.Chromium, folders) { }

        internal Browser(string name, string process, Layout profileLayout, params string[] folders)
        {
            Name = name;
            this.process = process;
            this.folders = folders;
            ProfileLayout = profileLayout;
            Caches = profileLayout == Layout.Gecko ? new[]
            {
                new CacheOption(name, "Cache dei siti", "cache2", true),
                new CacheOption(name, "Cache di avvio", "startupCache", false),
                new CacheOption(name, "Cache grafica", "shader-cache", false)
            } : new[]
            {
                new CacheOption(name, "Cache dei siti", "Cache", true),
                new CacheOption(name, "Cache script", "Code Cache", false),
                new CacheOption(name, "Cache grafica", "GPUCache", false,
                    "ShaderCache", "GrShaderCache", "GraphiteDawnCache", "GPUPersistentCache")
            };
            var cookies = profileLayout == Layout.Gecko
                ? new CacheOption(name, "Cookie e accessi ai siti", "cookies.sqlite")
                : new CacheOption(name, "Cookie e accessi ai siti", @"Network\Cookies", "Cookies");
            Options = Caches.Concat(profileLayout == Layout.Gecko || name == "DuckDuckGo"
                ? new[] { cookies }
                : new[] { new CacheOption(name, "Cronologia di navigazione e dei download", "History", "Visited Links"), cookies }).ToArray();
        }

        internal IEnumerable<string> FindRoots(string local, string roaming)
        {
            var roots = folders.Select(folder => Path.Combine(local, folder));
            if (!string.IsNullOrWhiteSpace(roaming) && ProfileLayout != Layout.Chromium)
                roots = roots.Concat(new[] { Path.Combine(roaming, folders[0]) });
            return roots.Distinct(StringComparer.OrdinalIgnoreCase).Where(Directory.Exists);
        }

        internal bool IsOpen(Func<string, bool> isRunning)
        {
            return isRunning(process) || (BackgroundProcess != null && isRunning(BackgroundProcess));
        }

        internal bool HasProcess(string name)
        {
            return string.Equals(process, name, StringComparison.OrdinalIgnoreCase) ||
                (BackgroundProcess != null && string.Equals(BackgroundProcess, name, StringComparison.OrdinalIgnoreCase));
        }
    }
}
