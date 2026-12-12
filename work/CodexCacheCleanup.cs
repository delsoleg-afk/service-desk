// SPDX-License-Identifier: MPL-2.0

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security;
using System.Text.RegularExpressions;

internal static class CodexCacheCleanup
{
    internal const string Family = "OpenAI.Codex_2p2nqsd0c76g0";
    private const string PackagePath = @"\WindowsApps\OpenAI.Codex_";
    private static readonly string[] BrowserCaches = { "Cache", "Code Cache", "GPUCache", "DawnGraphiteCache",
        "DawnWebGPUCache", "GrShaderCache", "ShaderCache", "GPUPersistentCache" };
    private static readonly string[] RuntimeCaches = { @"pip\cache\http-v2", @"pip\cache\wheels", @"fontconfig\cache" };

    internal static IEnumerable<JunkCleanup.Target> Targets(string local, string roaming, DateTime now,
        Func<bool> desktopClosed, Func<bool> runtimeClosed)
    {
        string packaged = Path.Combine(local, "Packages", Family, "LocalCache");
        string[] profiles = {
            Path.Combine(packaged, "Roaming", "Codex"), Path.Combine(packaged, "Local", "Codex"),
            Path.Combine(packaged, "Roaming", "OpenAI", "Codex"), Path.Combine(packaged, "Local", "OpenAI", "Codex"),
            Path.Combine(local, "OpenAI", "Codex"), Path.Combine(roaming, "OpenAI", "Codex"),
            Path.Combine(local, "Codex"), Path.Combine(roaming, "Codex")
        };

        bool inspectBrowser = desktopClosed();
        foreach (string profile in profiles.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            string logs = Path.Combine(profile, "Logs");
            if (Directory.Exists(logs))
                yield return new JunkCleanup.Target("Codex · log diagnostici (oltre 30 giorni)", logs, now.AddDays(-30),
                    includeFile: file => file.Extension.Equals(".log", StringComparison.OrdinalIgnoreCase));

            string browser = Path.Combine(profile, "web", "Codex");
            if (!inspectBrowser || !Directory.Exists(browser)) continue;
            string[] browserRoots = BrowserRoots(browser);
            if (browserRoots.Length == 0) continue;
            foreach (string root in browserRoots)
                foreach (string cache in BrowserCaches)
                {
                    string folder = Path.Combine(root, cache);
                    if (Directory.Exists(folder))
                        yield return new JunkCleanup.Target("Codex · cache del browser · " + Path.GetFileName(root) + "\\" + cache,
                            folder, DateTime.MaxValue, desktopClosed, checkActivity: true);
                }

            string reports = Path.Combine(browser, "Crashpad", "reports");
            if (Directory.Exists(reports))
                yield return new JunkCleanup.Target("Codex · rapporti di arresto (oltre 30 giorni)", reports, now.AddDays(-30),
                    desktopClosed, includeFile: file => file.Extension.Equals(".dmp", StringComparison.OrdinalIgnoreCase),
                    checkActivity: true);
        }

        if (!runtimeClosed()) yield break;
        foreach (string cache in RuntimeCaches)
        {
            string folder = Path.Combine(packaged, "Local", cache);
            if (Directory.Exists(folder))
                yield return new JunkCleanup.Target("Codex · cache degli strumenti (oltre 14 giorni) · " + cache,
                    folder, now.AddDays(-14), runtimeClosed, checkActivity: true);
        }
    }

    internal static long EstimateBrowserBytes(string local, string roaming, DateTime now, Action<string> progress)
    {
        progress(Locale.Text("Stima delle cache del browser di Codex…"));
        long bytes = 0;
        foreach (var target in Targets(local, roaming, now, () => true, () => false)
            .Where(target => target.CheckActivity && target.Cutoff == DateTime.MaxValue))
        {
            try { bytes += TempCleanup.FindBefore(target.Folder, target.Cutoff, true).Sum(file => file.Length); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (SecurityException) { }
        }
        return bytes;
    }

    private static string[] BrowserRoots(string browser)
    {
        try
        {
            var root = new DirectoryInfo(TempCleanup.SafeRoot(browser));
            return new[] { root.FullName }.Concat(root.GetDirectories()
                .Where(folder => IsBrowserProfile(folder.Name) && (folder.Attributes & FileAttributes.ReparsePoint) == 0)
                .Select(folder => folder.FullName)).ToArray();
        }
        catch (IOException) { return new string[0]; }
        catch (UnauthorizedAccessException) { return new string[0]; }
        catch (SecurityException) { return new string[0]; }
    }

    internal static bool IsBrowserProfile(string name)
    {
        return name.Equals("Default", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("codex-browser-app", StringComparison.OrdinalIgnoreCase) ||
            Regex.IsMatch(name, @"^Profile [0-9]+$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

    internal static bool DesktopClosed(string local)
    {
        string standalone = Path.Combine(local, "OpenAI", "Codex");
        foreach (string name in new[] { "Codex", "ChatGPT", "Codex Browser" })
        {
            var processes = Process.GetProcessesByName(name);
            try
            {
                foreach (var process in processes)
                {
                    try
                    {
                        var module = process.MainModule;
                        if (module == null || IsDesktopImage(name, module.FileName, standalone)) return false;
                    }
                    catch (InvalidOperationException) { }
                    catch (Win32Exception) { return false; }
                    catch (NotSupportedException) { return false; }
                }
            }
            finally { foreach (var process in processes) process.Dispose(); }
        }
        return true;
    }

    internal static bool IsDesktopImage(string name, string image, string standalone)
    {
        if (string.IsNullOrEmpty(image)) return true;
        bool packaged = image.IndexOf(PackagePath, StringComparison.OrdinalIgnoreCase) >= 0 &&
            image.IndexOf(@"_2p2nqsd0c76g0\app\", StringComparison.OrdinalIgnoreCase) >= 0;
        if (name.Equals("Codex", StringComparison.OrdinalIgnoreCase))
            return !packaged || !image.EndsWith(@"\app\resources\codex.exe", StringComparison.OrdinalIgnoreCase);
        return packaged || image.StartsWith(standalone.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);
    }
}
