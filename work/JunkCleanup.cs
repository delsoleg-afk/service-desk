// SPDX-License-Identifier: MPL-2.0

using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Security;
using System.Text;
using System.Windows.Forms;

internal static class JunkCleanup
{
    private static readonly Guid DownloadsId = new Guid("374DE290-123F-4565-9164-39C4925E467B");

    internal sealed class Target
    {
        internal readonly string Name, Folder;
        internal readonly DateTime Cutoff;
        internal readonly Func<bool> SafeToClean;
        internal readonly Predicate<FileInfo> IncludeFile;
        internal readonly bool RemoveEmpty, CheckActivity;
        internal Target(string name, string folder, DateTime cutoff, Func<bool> safeToClean = null, bool removeEmpty = false,
            Predicate<FileInfo> includeFile = null, bool checkActivity = false)
        {
            Name = name; Folder = folder; Cutoff = cutoff; SafeToClean = safeToClean; RemoveEmpty = removeEmpty;
            IncludeFile = includeFile; CheckActivity = checkActivity;
        }
    }

    internal static IEnumerable<Target> Targets()
    {
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        string programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        DateTime old = DateTime.UtcNow.AddDays(-7);
        if (!string.IsNullOrEmpty(local))
        {
            yield return new Target("Cache grafica DirectX", Path.Combine(local, "D3DSCache"), DateTime.MaxValue);
            yield return new Target("Dump di arresto delle app (oltre 7 giorni)", Path.Combine(local, "CrashDumps"), old);
            yield return new Target("Rapporti errori archiviati (oltre 7 giorni)", Path.Combine(local, @"Microsoft\Windows\WER\ReportArchive"), old);
            yield return new Target("Rapporti errori in attesa (oltre 30 giorni)", Path.Combine(local, @"Microsoft\Windows\WER\ReportQueue"), old.AddDays(-23));
        }
        if (!string.IsNullOrEmpty(windows))
            yield return new Target("Temporanei di Windows (oltre 7 giorni)", Path.Combine(windows, "Temp"), old);
        if (!string.IsNullOrEmpty(programData))
            yield return new Target("Rapporti di sistema archiviati (oltre 30 giorni)",
                Path.Combine(programData, @"Microsoft\Windows\WER\ReportArchive"), old.AddDays(-23));
        foreach (var target in DeveloperAppCleanup.Targets(DateTime.UtcNow)) yield return target;
    }

    internal static bool CanScan(Target target, string downloads)
    {
        return !Overlaps(target.Folder, downloads) && Directory.Exists(target.Folder) &&
            (target.SafeToClean == null || target.SafeToClean());
    }

    internal static string CleanTargets(IEnumerable<Target> targets, Action<string> progress, bool summarize = false,
        Action<int, int> count = null)
    {
        var report = new StringBuilder();
        string downloads = DownloadsPath();
        int files = 0;
        long bytes = 0;
        foreach (Target target in targets)
        {
            var result = Clean(report, DeveloperAppCleanup.Label(target.Name), target.Folder, target.Cutoff,
                downloads, target.Cutoff == DateTime.MaxValue || target.RemoveEmpty, progress,
                canClean: target.SafeToClean, removeRoot: target.RemoveEmpty, includeFile: target.IncludeFile,
                checkActivity: target.CheckActivity, count: count);
            if (result == null) continue;
            files += result.Files;
            bytes += result.Bytes;
        }
        if (summarize)
            report.Insert(0, string.Format(Locale.Text("{0} file rimossi in totale · {1} liberati."),
                files, WindowsToolWindow.FormatBytes(bytes)) + Environment.NewLine);
        return report.ToString().Trim();
    }

    internal static string ChooseDownloads(IWin32Window owner)
    {
        string folder = AvailableDownloadsFolder();
        if (folder == null) return null;
        using (var choice = new DownloadsChoice(folder))
            return choice.ShowDialog(owner) == DialogResult.Yes ? folder : null;
    }

    internal static string AvailableDownloadsFolder()
    {
        string folder = DownloadsPath();
        if (!IsDownloadsFolder(folder) || !Directory.Exists(folder)) return null;
        try { return TempCleanup.SafeRoot(folder); }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
        catch (SecurityException) { return null; }
    }

    internal static string Run(string downloadsToEmpty, Action<string> progress, Action<int, int> count = null)
    {
        string downloads = DownloadsPath();
        string nowTemp;
        try { nowTemp = AutomaticTempCleanup.CurrentFolder(); }
        catch (IOException) { nowTemp = null; }
        catch (UnauthorizedAccessException) { nowTemp = null; }
        catch (SecurityException) { nowTemp = null; }
        catch (ArgumentException) { nowTemp = null; }
        catch (NotSupportedException) { nowTemp = null; }
        var report = new StringBuilder();
        progress(Locale.Text("%TEMP% · verifica della cartella dell’utente…"));
        report.AppendLine("%TEMP%");
        if (Overlaps(nowTemp, downloads))
            report.AppendLine(Locale.Text("Cartella saltata perché coincide con Download o ne contiene il percorso."));
        else
            report.AppendLine(AutomaticTempCleanup.Run(emptyFolder: true, progress: phase => progress("%TEMP% · " + phase),
                count: count));

        report.AppendLine().AppendLine(CleanTargets(Targets(), progress, count: count));
        ReportDownloads(report, downloads, downloadsToEmpty, progress, count);
        return report.ToString().TrimEnd();
    }

    internal static void ReportDownloads(StringBuilder report, string downloads, string downloadsToEmpty, Action<string> progress,
        Action<int, int> count = null)
    {
        if (downloadsToEmpty == null)
            report.AppendLine().AppendLine(Locale.Text("Download — contenuto conservato."));
        else if (SamePath(downloads, downloadsToEmpty) && IsDownloadsFolder(downloads))
            Clean(report, Locale.Text("Download"), downloadsToEmpty, DateTime.MaxValue, null, true, progress,
                describeRemaining: true, count: count);
        else
            report.AppendLine().AppendLine(Locale.Text("Download — percorso cambiato. Contenuto conservato."));
    }

    private static TempPurgeResult Clean(StringBuilder report, string name, string folder, DateTime cutoff,
        string keep, bool removeEmpty, Action<string> progress, bool describeRemaining = false,
        Func<bool> canClean = null, bool removeRoot = false, Predicate<FileInfo> includeFile = null,
        bool checkActivity = false, Action<int, int> count = null)
    {
        report.AppendLine().AppendLine(name);
        if (Overlaps(folder, keep))
        {
            report.AppendLine(Locale.Text("Cartella saltata perché il percorso si sovrappone a Download."));
            return null;
        }
        if (!Directory.Exists(folder))
        {
            report.AppendLine(Locale.Text("Cartella assente o non accessibile."));
            return null;
        }
        progress(name + Locale.Text(" · scansione…"));
        TempPurgeResult result = null;
        try
        {
            if (canClean != null && !canClean())
            {
                report.AppendLine(Locale.Text("App in uso o versione cambiata. Elementi conservati."));
                return null;
            }
            result = TempCleanup.PurgeFolder(folder, cutoff, removeEmpty,
                includeHiddenAndReadOnly: cutoff == DateTime.MaxValue,
                progress: phase => progress(name + " · " + phase),
                includeFile: includeFile, canContinue: checkActivity ? canClean : null, count: count);
            if (removeRoot && result.IsEmpty)
            {
                Directory.Delete(TempCleanup.SafeRoot(folder), false);
                result.Directories++;
            }
            if (result.Files == 0 && result.Directories == 0 && result.Skipped == 0)
                report.AppendLine(Locale.Text("Nessun elemento rimovibile trovato."));
            else
                report.AppendFormat(Locale.Text("{0} file e {1} sottocartelle rimossi · {2} liberati.\r\n"),
                    result.Files, result.Directories, WindowsToolWindow.FormatBytes(result.Bytes));
            if (result.Skipped != 0)
                report.AppendFormat(Locale.Text("File in uso, protetti o cambiati: {0}.\r\n"), result.Skipped);
            if (result.Interrupted)
                report.AppendLine(Locale.Text("App riaperta durante la pulizia. Operazione interrotta per questa cartella."));
            if (describeRemaining && !result.IsEmpty)
                report.AppendLine(Locale.Text("Alcuni elementi sono ancora presenti nella cartella."));
        }
        catch (IOException ex) { report.AppendLine(Locale.Text("Cartella saltata. ") + ex.Message); }
        catch (UnauthorizedAccessException ex) { report.AppendLine(Locale.Text("Cartella saltata. ") + ex.Message); }
        catch (SecurityException ex) { report.AppendLine(Locale.Text("Cartella saltata. ") + ex.Message); }
        return result;
    }

    private static bool Overlaps(string first, string second)
    {
        if (string.IsNullOrEmpty(first) || string.IsNullOrEmpty(second)) return false;
        first = first.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        second = second.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return first.StartsWith(second, StringComparison.OrdinalIgnoreCase) ||
            second.StartsWith(first, StringComparison.OrdinalIgnoreCase);
    }

    private static bool SamePath(string first, string second)
    {
        return first != null && second != null && string.Equals(first.TrimEnd(Path.DirectorySeparatorChar),
            second.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsDownloadsFolder(string folder)
    {
        if (string.IsNullOrEmpty(folder) || !Path.IsPathRooted(folder) || folder.StartsWith(@"\\", StringComparison.Ordinal)) return false;
        string leaf = Path.GetFileName(folder.TrimEnd(Path.DirectorySeparatorChar));
        return string.Equals(leaf, "Downloads", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(leaf, "Download", StringComparison.OrdinalIgnoreCase);
    }

    internal static string DownloadsPath()
    {
        Guid id = DownloadsId;
        IntPtr path;
        int result = SHGetKnownFolderPath(ref id, 0, IntPtr.Zero, out path);
        try { return result == 0 ? Marshal.PtrToStringUni(path) : null; }
        finally { if (path != IntPtr.Zero) Marshal.FreeCoTaskMem(path); }
    }

    [DllImport("shell32.dll", ExactSpelling = true)]
    private static extern int SHGetKnownFolderPath(ref Guid id, uint flags, IntPtr token, out IntPtr path);

    private sealed class DownloadsChoice : WindowsToolWindow
    {
        internal DownloadsChoice(string folder) : base(Locale.Text("Svuotare Download?"),
            Locale.Text("Il contenuto di Download può includere file personali. Se scegli di svuotarlo, i file rimovibili saranno eliminati definitivamente."))
        {
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(780, 395);
            MinimumSize = new Size(620, 330);
            var keep = AddFooterButton(Locale.Text("Mantieni Download"), (sender, args) => DialogResult = DialogResult.No, true);
            AddFooterButton(Locale.Text("Svuota Download"), (sender, args) => DialogResult = DialogResult.Yes);
            AcceptButton = CancelButton = keep;
            var path = new TextBox
            {
                Text = folder, Dock = DockStyle.Fill, ReadOnly = true, Multiline = true,
                AccessibleName = Locale.Text("Percorso"), ScrollBars = ScrollBars.Vertical
            };
            LayoutPanel.Controls.Add(path, 0, 3);
            WrapPath(path);
            FitBodyToContent(() => path.MinimumSize.Height + CleanerTheme.Scale(14));
            Shown += (sender, args) => keep.Focus();
        }
    }
}
