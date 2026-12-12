// SPDX-License-Identifier: MPL-2.0

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security;

internal static class DeveloperAppCleanup
{
    private static readonly string[] CacheFolders = { "Cache", "Code Cache", "GPUCache", "DawnGraphiteCache",
        "DawnWebGPUCache", "GrShaderCache", "ShaderCache", @"Crashpad\reports", @"EBWebView\Default\Cache",
        @"EBWebView\Default\Code Cache", @"EBWebView\Default\GPUCache" };
    private static readonly string[] Apps = { "Codex", "Claude", "Cursor", "Windsurf" };

    internal static string CleanFocused(Action<string> progress, Action<int, int> count = null)
    {
        progress(Locale.Text("Controllo delle cache e delle versioni precedenti…"));
        var targets = Targets(DateTime.UtcNow).ToArray();
        var active = Apps.Where(app => app != "Codex" && Running(ProcessNames(app))).ToArray();
        string result = targets.Length == 0 ? Locale.Text("Nessuna cache o versione precedente idonea alla pulizia.") :
            JunkCleanup.CleanTargets(targets, progress, summarize: true, count: count);
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        if (local.Length != 0 && roaming.Length != 0 && !CodexCacheCleanup.DesktopClosed(local))
        {
            if (count != null) count(0, 0);
            result += Environment.NewLine + Environment.NewLine +
                Locale.Text("Codex è aperto. Chiudilo per pulire le cache del browser integrato.");
            long bytes = CodexCacheCleanup.EstimateBrowserBytes(local, roaming, DateTime.UtcNow, progress);
            if (bytes > 0)
                result += Environment.NewLine + string.Format(Locale.Text("Cache del browser rilevate (stima): {0}."),
                    WindowsToolWindow.FormatBytes(bytes));
        }
        if (active.Length != 0)
            result += Environment.NewLine + Environment.NewLine + string.Format(
                Locale.Text("App aperte o in background, saltate: {0}."), string.Join(", ", active));
        return result;
    }

    private static string[] ProcessNames(string app)
    {
        return app == "Claude" ? new[] { "Claude", "Claude-3p" } : new[] { app };
    }

    internal static IEnumerable<JunkCleanup.Target> Targets(DateTime now)
    {
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        if (local.Length == 0 || roaming.Length == 0) yield break;
        Func<bool> codexClosed = () => CodexCacheCleanup.DesktopClosed(local);
        foreach (var target in CodexCacheCleanup.Targets(local, roaming, now, codexClosed,
            () => codexClosed() && !Running(new[] { "Codex", "codex-code-mode-host", "node_repl" })))
            yield return target;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string app in Apps)
        {
            string label = "Cache app di sviluppo · " + app;
            string[] processes = ProcessNames(app);
            Func<bool> closed = app == "Codex" ? codexClosed : (Func<bool>)(() => !Running(processes));
            if (!closed()) continue;
            string[] profiles = { Path.Combine(local, app), Path.Combine(roaming, app) };
            if (app == "Codex")
                profiles = profiles.Concat(new[] { Path.Combine(local, "OpenAI", app), Path.Combine(roaming, "OpenAI", app) }).ToArray();
            string family = app == "Codex" ? CodexCacheCleanup.Family :
                app == "Claude" ? "Claude_pzs8sxrjxfjjc" : null;
            if (family != null)
            {
                string cache = Path.Combine(local, "Packages", family, "LocalCache");
                profiles = profiles.Concat(new[] {
                    Path.Combine(cache, "Roaming", app), Path.Combine(cache, "Local", app),
                    Path.Combine(cache, "Roaming", "OpenAI", app), Path.Combine(cache, "Local", "OpenAI", app) }).ToArray();
            }
            foreach (string profile in profiles)
                foreach (string cache in CacheFolders)
                {
                    string path = Path.Combine(profile, cache);
                    if (Directory.Exists(path) && seen.Add(path))
                        yield return new JunkCleanup.Target(label, path, now.AddDays(-7), closed);
                }

            string root = Path.Combine(local, app);
            foreach (string path in RegisteredObsolete(root, app, now))
            {
                string version = Path.GetFileName(path).Substring(4);
                yield return new JunkCleanup.Target("Versione precedente di " + app + " · " + version, path, now.AddDays(-30),
                    () => closed() && !Running(new[] { "Update" }) &&
                        RegisteredObsolete(root, app, DateTime.UtcNow).Contains(path, StringComparer.OrdinalIgnoreCase), true);
            }
        }
    }

    internal static string Label(string value)
    {
        const string cache = "Cache app di sviluppo";
        const string version = "Versione precedente di ";
        const string browser = "Codex · cache del browser";
        const string tools = "Codex · cache degli strumenti (oltre 14 giorni)";
        if (value.StartsWith(cache, StringComparison.Ordinal)) return Locale.Text(cache) + value.Substring(cache.Length);
        if (value.StartsWith(version, StringComparison.Ordinal)) return Locale.Text(version) + value.Substring(version.Length);
        if (value.StartsWith(browser, StringComparison.Ordinal)) return Locale.Text(browser) + value.Substring(browser.Length);
        if (value.StartsWith(tools, StringComparison.Ordinal)) return Locale.Text(tools) + value.Substring(tools.Length);
        return Locale.Text(value);
    }

    private static string[] RegisteredObsolete(string root, string exe, DateTime now)
    {
        try
        {
            if (!File.Exists(Path.Combine(root, "Update.exe")) || !File.Exists(Path.Combine(root, "packages", "RELEASES")))
                return new string[0];
            string safeRoot = TempCleanup.SafeRoot(root);
            var registered = AppRemoval.Installed().Where(app =>
            {
                string folder = AppRemoval.InstallFolder(app.Location);
                return folder != null && (folder.Equals(safeRoot, StringComparison.OrdinalIgnoreCase) ||
                    (string.Equals(Path.GetDirectoryName(folder), safeRoot, StringComparison.OrdinalIgnoreCase) &&
                    Path.GetFileName(folder).Equals("app-" + app.Version, StringComparison.OrdinalIgnoreCase)));
            }).ToArray();
            if (registered.Length == 0 || registered.Select(app => app.Version).Distinct().Count() != 1) return new string[0];
            Version active;
            if (!Version.TryParse(registered[0].Version, out active)) return new string[0];
            return Obsolete(safeRoot, exe, active, now);
        }
        catch (IOException) { return new string[0]; }
        catch (UnauthorizedAccessException) { return new string[0]; }
        catch (SecurityException) { return new string[0]; }
    }

    internal static string[] Obsolete(string root, string executable, Version active, DateTime now)
    {
        var versions = new SortedList<Version, DirectoryInfo>();
        foreach (var folder in new DirectoryInfo(root).EnumerateDirectories("app-*", SearchOption.TopDirectoryOnly))
        {
            Version version;
            if ((folder.Attributes & FileAttributes.ReparsePoint) != 0 ||
                !Version.TryParse(folder.Name.Substring(4), out version) || versions.ContainsKey(version) ||
                !File.Exists(Path.Combine(folder.FullName, executable + ".exe"))) return new string[0];
            versions.Add(version, folder);
        }
        if (versions.Count < 3 || versions.Keys[versions.Count - 1] != active) return new string[0];
        return versions.Values.Take(versions.Count - 2).Where(folder => folder.LastWriteTimeUtc <= now.AddDays(-30))
            .Select(folder => folder.FullName).ToArray();
    }

    private static bool Running(IEnumerable<string> names)
    {
        foreach (string name in names)
        {
            var matches = Process.GetProcessesByName(name);
            foreach (var match in matches) match.Dispose();
            if (matches.Length != 0) return true;
        }
        return false;
    }
}
