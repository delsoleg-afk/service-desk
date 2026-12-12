// SPDX-License-Identifier: MPL-2.0

using System;
using System.IO;
using System.Security;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

internal static class AutomaticTempCleanup
{
    private const string RegistryPath = @"Software\InfoAzi\OttimizzazioniWindows";
    private const string EnabledValue = "PuliziaTempAutomatica";
    private static readonly object StartupLock = new object();
    private static Task<string> startupCleanup;

    internal static string CurrentFolder()
    {
        string configured = Environment.GetEnvironmentVariable("TEMP", EnvironmentVariableTarget.User);
        if (string.IsNullOrWhiteSpace(configured))
        {
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrWhiteSpace(local))
                throw new IOException(Locale.Text("La cartella temporanea locale non è disponibile."));
            configured = Path.Combine(local, "Temp");
        }
        return TempCleanup.ResolveUserTemp(Environment.ExpandEnvironmentVariables(configured),
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
    }

    internal static bool IsEnabled()
    {
        using (var preferences = Registry.CurrentUser.OpenSubKey(RegistryPath))
            return preferences != null && Equals(preferences.GetValue(EnabledValue), 1);
    }

    internal static void SetEnabled(bool enabled)
    {
        using (var preferences = Registry.CurrentUser.CreateSubKey(RegistryPath))
            preferences.SetValue(EnabledValue, enabled ? 1 : 0, RegistryValueKind.DWord);
    }

    internal static Task<string> StartOnOpen()
    {
        lock (StartupLock)
        {
            if (startupCleanup == null)
                startupCleanup = Task.Run(() => Run(true));
            return startupCleanup;
        }
    }

    internal static string Run(bool automatic = false, bool emptyFolder = false, Action<string> progress = null,
        Action<int, int> count = null)
    {
        try
        {
            if (automatic && !IsEnabled()) return Locale.Text("La pulizia automatica dei file temporanei è disattivata.");
            string folder = CurrentFolder();
            string owner;
            using (var identity = WindowsIdentity.GetCurrent())
                owner = identity.User.Value;

            using (var gate = new Mutex(false, @"Local\InfoAziTemp-" + owner))
            {
                bool acquired;
                try { acquired = gate.WaitOne(0); }
                catch (AbandonedMutexException) { acquired = true; }
                if (!acquired) return Locale.Text("La pulizia dei file temporanei è già in corso.");
                try
                {
                    if (!emptyFolder) return Purge(folder, DateTime.UtcNow);
                    TempPurgeResult result = TempCleanup.EmptyFolder(folder, progress, count);
                    return string.Format(Locale.Text("{0} file e {1} sottocartelle rimossi · {2} liberati. {3}"),
                        result.Files, result.Directories, WindowsToolWindow.FormatBytes(result.Bytes),
                        result.IsEmpty ? Locale.Text("%TEMP% è vuota.") : Locale.Text("Restano elementi in uso, protetti o appena creati."));
                }
                finally { gate.ReleaseMutex(); }
            }
        }
        catch (IOException ex) { return ex.Message; }
        catch (UnauthorizedAccessException ex) { return ex.Message; }
        catch (SecurityException ex) { return ex.Message; }
        catch (ArgumentException ex) { return ex.Message; }
        catch (NotSupportedException ex) { return ex.Message; }
    }

    internal static string Purge(string folder, DateTime nowUtc)
    {
        int count = 0;
        long bytes = 0;
        foreach (TempCandidate file in TempCleanup.Find(folder, nowUtc))
        {
            if (!TempCleanup.Delete(folder, file, nowUtc)) continue;
            count++;
            bytes += file.Length;
        }
        return string.Format(Locale.Text("{0} file rimossi. Spazio liberato {1}."), count,
            WindowsToolWindow.FormatBytes(bytes));
    }
}
