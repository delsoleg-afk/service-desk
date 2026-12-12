// SPDX-License-Identifier: MPL-2.0

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security;
using System.Text;
using System.Threading.Tasks;

internal static class DeepCleanup
{
    private static readonly HashSet<string> TempExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".tmp", ".temp" };
    private static readonly HashSet<string> DiagnosticExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".dmp", ".mdmp", ".hdmp", ".wer" };

    internal sealed class Item
    {
        internal readonly JunkCleanup.Target Target;
        internal readonly TempCandidate File;
        internal Item(JunkCleanup.Target target, TempCandidate file) { Target = target; File = file; }
    }

    internal sealed class Preview
    {
        internal readonly List<Item> Files = new List<Item>();
        internal int Unavailable;
        internal int Total;
    }

    internal static IEnumerable<JunkCleanup.Target> Targets(DateTime now)
    {
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        string programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        if (!string.IsNullOrEmpty(local))
        {
            yield return new JunkCleanup.Target("Temporanei utente oltre 30 giorni", Path.Combine(local, "Temp"), now.AddDays(-30),
                includeFile: file => TempExtensions.Contains(file.Extension));
            yield return new JunkCleanup.Target("Dump di arresto oltre 30 giorni", Path.Combine(local, "CrashDumps"), now.AddDays(-30),
                includeFile: file => DiagnosticExtensions.Contains(file.Extension));
            yield return new JunkCleanup.Target("Rapporti di errore utente oltre 60 giorni", Path.Combine(local, @"Microsoft\Windows\WER\ReportArchive"),
                now.AddDays(-60), includeFile: file => DiagnosticExtensions.Contains(file.Extension));
        }
        if (!string.IsNullOrEmpty(windows))
            yield return new JunkCleanup.Target("Temporanei Windows oltre 30 giorni", Path.Combine(windows, "Temp"), now.AddDays(-30),
                includeFile: file => TempExtensions.Contains(file.Extension));
        if (!string.IsNullOrEmpty(programData))
            yield return new JunkCleanup.Target("Rapporti di errore di sistema oltre 60 giorni", Path.Combine(programData, @"Microsoft\Windows\WER\ReportArchive"),
                now.AddDays(-60), includeFile: file => DiagnosticExtensions.Contains(file.Extension));
    }

    internal static Preview Inspect(IEnumerable<JunkCleanup.Target> targets, string downloads, Action<string> progress)
    {
        const int displayedLimit = 1000;
        var preview = new Preview();
        foreach (JunkCleanup.Target target in targets)
        {
            progress(Locale.Text(target.Name));
            if (!JunkCleanup.CanScan(target, downloads)) continue;
            try
            {
                var candidates = TempCleanup.FindBefore(target.Folder, target.Cutoff, includeFile: target.IncludeFile);
                preview.Total += candidates.Count;
                preview.Files.AddRange(candidates.Take(displayedLimit).Select(file => new Item(target, file)));
            }
            catch (IOException) { preview.Unavailable++; }
            catch (UnauthorizedAccessException) { preview.Unavailable++; }
            catch (SecurityException) { preview.Unavailable++; }
        }
        var largest = preview.Files.OrderByDescending(item => item.File.Length).Take(displayedLimit).ToList();
        preview.Files.Clear();
        preview.Files.AddRange(largest);
        return preview;
    }

    internal static TempPurgeResult Remove(IList<Item> selected, string downloads, Action<int, int> progress)
    {
        var result = new TempPurgeResult();
        for (int index = 0; index < selected.Count; index++)
        {
            Item item = selected[index];
            if (JunkCleanup.CanScan(item.Target, downloads) && TempCleanup.DeleteBefore(item.Target.Folder, item.File, item.Target.Cutoff))
            {
                result.Files++;
                result.Bytes += item.File.Length;
            }
            else result.Skipped++;
            progress(index + 1, selected.Count);
        }
        return result;
    }
}

internal static class DefenderFullScan
{
    private const string Script = @"
[Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
$ErrorActionPreference = 'Stop'
Import-Module Defender
$initial = Get-MpComputerStatus
if (-not ($initial.AMServiceEnabled -and $initial.AntivirusEnabled) -or
    ($initial.AMRunningMode -and $initial.AMRunningMode -ne 'Normal')) {
    'INACTIVE'
    exit 0
}
'UPDATING'
try { Update-MpSignature | Out-Null; 'SIGNATURES_UPDATED' }
catch { 'SIGNATURES_EXISTING' }
$started = Get-Date
'SCANNING'
Start-MpScan -ScanType FullScan | Out-Null
$after = Get-MpComputerStatus
if ($after.FullScanStartTime -ge $started.AddSeconds(-2) -and $after.FullScanEndTime -ge $after.FullScanStartTime) {
    'COMPLETED'
    try {
        $detections = @(Get-MpThreatDetection | Where-Object { $_.InitialDetectionTime -ge $started.AddSeconds(-2) })
        'DETECTIONS=' + $detections.Count
    } catch { 'DETECTIONS_UNKNOWN' }
} else { 'REQUESTED' }
";

    internal static async Task<string> RunAsync(IProgress<string> progress)
    {
        string encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(Script));
        var command = new ProcessStartInfo(AppPackageRemoval.PowerShell, "-NoProfile -NonInteractive -EncodedCommand " + encoded)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
        };
        using (var process = new Process { StartInfo = command })
        {
            process.Start();
            Task<string> stderr = process.StandardError.ReadToEndAsync();
            var lines = new List<string>();
            for (string line; (line = await process.StandardOutput.ReadLineAsync().ConfigureAwait(false)) != null; )
            {
                lines.Add(line);
                if (line == "UPDATING") progress.Report(Locale.Text("Aggiornamento delle definizioni Microsoft Defender…"));
                if (line == "SCANNING") progress.Report(Locale.Text("Scansione completa Microsoft Defender in corso…"));
            }
            string error = await stderr.ConfigureAwait(false);
            process.WaitForExit();
            if (process.ExitCode != 0)
                return Locale.Text("Microsoft Defender non ha completato il comando. Controlla Sicurezza di Windows.") +
                    (string.IsNullOrWhiteSpace(error) ? "" : Environment.NewLine + error.Trim());
            return Summarize(lines);
        }
    }

    internal static string Summarize(IList<string> lines)
    {
        if (lines.Contains("INACTIVE")) return Locale.Text("Microsoft Defender non è l’antivirus attivo. Apri Sicurezza di Windows per verificare il provider attivo.");
        string definitions = lines.Contains("SIGNATURES_UPDATED") ? Locale.Text("Definizioni aggiornate.") :
            Locale.Text("Aggiornamento delle definizioni non riuscito. Usate quelle già disponibili.");
        string result = lines.Contains("COMPLETED") ? Locale.Text("Scansione completa terminata.") :
            Locale.Text("Scansione completa richiesta. Controlla l’avanzamento in Sicurezza di Windows.");
        string detections = lines.FirstOrDefault(line => line.StartsWith("DETECTIONS=", StringComparison.Ordinal));
        int count;
        if (detections != null && int.TryParse(detections.Substring("DETECTIONS=".Length), out count))
            result += " " + string.Format(Locale.Text("Rilevamenti registrati durante la scansione: {0}."), count);
        return definitions + Environment.NewLine + result + Environment.NewLine +
            Locale.Text("Apri Cronologia della protezione per verificare le azioni o la quarantena.");
    }
}
