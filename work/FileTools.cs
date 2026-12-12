// SPDX-License-Identifier: MPL-2.0

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

internal enum FileToolMode { Space, Duplicates, EmptyFolders, Search }

internal sealed class FileToolResult
{
    internal readonly string Path;
    internal readonly long? Bytes;
    internal readonly string Detail;

    internal FileToolResult(string path, long? bytes, string detail)
    {
        Path = path;
        Bytes = bytes;
        Detail = detail;
    }
}

internal sealed class FileToolReport
{
    internal const int DisplayLimit = 1000;
    internal readonly List<FileToolResult> Items = new List<FileToolResult>();
    internal int Skipped, Omitted;

    internal void Add(string path, long? bytes, string detail)
    {
        if (Items.Count < DisplayLimit) Items.Add(new FileToolResult(path, bytes, detail));
        else Omitted++;
    }
}

internal static class FileTools
{
    private const FileAttributes Excluded = FileAttributes.ReparsePoint | FileAttributes.Offline;

    internal static FileToolReport Scan(string folder, FileToolMode mode, string query, CancellationToken token)
    {
        string root = TempCleanup.SafeRoot(folder);
        var report = new FileToolReport();
        var files = new List<FileInfo>();
        var totals = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        var pending = new Stack<KeyValuePair<string, string>>();
        pending.Push(new KeyValuePair<string, string>(root, null));
        while (pending.Count != 0)
        {
            token.ThrowIfCancellationRequested();
            var current = pending.Pop();
            FileSystemInfo[] entries;
            try { entries = new DirectoryInfo(TempCleanup.SafeRoot(current.Key)).GetFileSystemInfos(); }
            catch (IOException) { if (current.Value == null) throw; report.Skipped++; continue; }
            catch (UnauthorizedAccessException) { if (current.Value == null) throw; report.Skipped++; continue; }
            if (mode == FileToolMode.EmptyFolders && entries.Length == 0 && current.Value != null)
                report.Add(current.Key, null, Locale.Text("Cartella vuota"));
            foreach (var entry in entries)
            {
                token.ThrowIfCancellationRequested();
                string branch = current.Value ?? entry.FullName;
                try
                {
                    if ((entry.Attributes & Excluded) != 0) { report.Skipped++; continue; }
                    var file = entry as FileInfo;
                    if (mode == FileToolMode.Search &&
                        entry.Name.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0)
                        report.Add(entry.FullName, file == null ? (long?)null : file.Length, file == null ? Locale.Text("Cartella") : "File");
                    if (file == null)
                    {
                        if (mode == FileToolMode.Space && !totals.ContainsKey(branch)) totals.Add(branch, 0);
                        pending.Push(new KeyValuePair<string, string>(entry.FullName, branch));
                    }
                    else if (mode == FileToolMode.Space)
                    {
                        long total;
                        totals.TryGetValue(branch, out total);
                        totals[branch] = total + file.Length;
                        files.Add(file);
                    }
                    else if (mode == FileToolMode.Duplicates && file.Length != 0) files.Add(file);
                }
                catch (IOException) { report.Skipped++; }
                catch (UnauthorizedAccessException) { report.Skipped++; }
            }
        }
        if (mode == FileToolMode.Space)
        {
            foreach (var entry in totals.OrderByDescending(x => x.Value).Take(30))
                report.Add(entry.Key, entry.Value, Locale.Text("Nel primo livello"));
            foreach (var file in files.OrderByDescending(x => x.Length).Take(100))
                report.Add(file.FullName, file.Length, Locale.Text("File più grande"));
        }
        else if (mode == FileToolMode.Duplicates)
            FindDuplicates(files, report, token);
        token.ThrowIfCancellationRequested();
        return report;
    }

    private static void FindDuplicates(List<FileInfo> files, FileToolReport report, CancellationToken token)
    {
        var buffer = new byte[128 * 1024];
        int number = 0;
        foreach (var sameSize in files.GroupBy(file => file.Length).Where(group => group.Count() > 1)
            .OrderByDescending(group => group.Key))
        {
            var hashes = new Dictionary<string, List<FileInfo>>();
            foreach (var file in sameSize)
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    string parent = TempCleanup.SafeRoot(file.DirectoryName);
                    string path = Path.Combine(parent, file.Name);
                    if ((File.GetAttributes(path) & Excluded) != 0) { report.Skipped++; continue; }
                    using (var input = new FileStream(path, FileMode.Open, FileAccess.Read,
                        FileShare.Read, buffer.Length, FileOptions.SequentialScan))
                    using (var sha = SHA256.Create())
                    {
                        if (!TempCleanup.IsSamePath(input.SafeFileHandle, file.FullName) || input.Length != sameSize.Key)
                        { report.Skipped++; continue; }
                        int read;
                        while ((read = input.Read(buffer, 0, buffer.Length)) != 0)
                        {
                            token.ThrowIfCancellationRequested();
                            sha.TransformBlock(buffer, 0, read, buffer, 0);
                        }
                        sha.TransformFinalBlock(buffer, 0, 0);
                        string hash = Convert.ToBase64String(sha.Hash);
                        List<FileInfo> group;
                        if (!hashes.TryGetValue(hash, out group))
                            hashes.Add(hash, group = new List<FileInfo>());
                        group.Add(file);
                    }
                }
                catch (IOException) { report.Skipped++; }
                catch (UnauthorizedAccessException) { report.Skipped++; }
            }
            foreach (var group in hashes.Values.Where(group => group.Count > 1))
            {
                string detail = Locale.Text("Gruppo ") + (++number) + " · " + group.Count + Locale.Text(" file");
                foreach (var file in group) report.Add(file.FullName, sameSize.Key, detail);
            }
        }
    }
}

internal sealed class FileToolsWindow : WindowsToolWindow
{
    private readonly TextBox folder, query;
    private readonly ComboBox mode;
    private readonly ListView results;
    private readonly Button scan, stop, browse, locate;
    private CancellationTokenSource active;

    internal FileToolsWindow() : base(Locale.Text("File e cartelle"), Locale.Text("Analizza lo spazio, cerca duplicati, cartelle vuote o nomi. I risultati si aprono in Esplora file."))
    {
        ClientSize = new Size(930, 580);
        folder = new TextBox { Width = 370, AccessibleName = Locale.Text("Cartella da analizzare"),
            Text = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), Margin = new Padding(0, 7, 8, 5) };
        CleanerTheme.StyleData(folder);
        Commands.Controls.Add(folder);
        browse = AddButton(Locale.Text("Scegli cartella"), (sender, args) =>
        {
            using (var dialog = new FolderBrowserDialog { SelectedPath = folder.Text, ShowNewFolderButton = false })
                if (dialog.ShowDialog(this) == DialogResult.OK) folder.Text = dialog.SelectedPath;
        });
        Commands.SetFlowBreak(browse, true);
        mode = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 172, AccessibleName = Locale.Text("Tipo di analisi"),
            Margin = new Padding(0, 7, 8, 5) };
        mode.Items.AddRange(new object[] { Locale.Text("Spazio e file grandi"), Locale.Text("File duplicati"), Locale.Text("Cartelle vuote"), Locale.Text("Cerca per nome") });
        mode.SelectedIndex = 0;
        CleanerTheme.StyleData(mode);
        Commands.Controls.Add(mode);
        query = new TextBox { Width = 125, AccessibleName = Locale.Text("Nome da cercare"), Visible = false, Margin = new Padding(0, 7, 8, 5) };
        CleanerTheme.StyleData(query);
        Commands.Controls.Add(query);
        mode.SelectedIndexChanged += (sender, args) => query.Visible = mode.SelectedIndex == (int)FileToolMode.Search;
        scan = AddButton(Locale.Text("Analizza"), async (sender, args) => await ScanAsync(), true);
        stop = AddButton(Locale.Text("Interrompi"), (sender, args) => { if (active != null) active.Cancel(); });
        locate = AddButton(Locale.Text("Mostra cartella"), (sender, args) => OpenResult());
        stop.Enabled = locate.Enabled = false;
        results = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, MultiSelect = false,
            HideSelection = false, ShowItemToolTips = true, AccessibleName = Locale.Text("Risultati analisi file e cartelle") };
        results.Columns.Add(Locale.Text("Risultato"), 180);
        results.Columns.Add(Locale.Text("Dimensione"), 105);
        results.Columns.Add(Locale.Text("Percorso"), 560);
        results.SelectedIndexChanged += (sender, args) => locate.Enabled = results.SelectedItems.Count == 1;
        results.DoubleClick += (sender, args) => OpenResult();
        LayoutPanel.Controls.Add(results, 0, 3);
    }

    private async Task ScanAsync()
    {
        if (active != null) return;
        string path = folder.Text.Trim();
        string name = query.Text.Trim();
        var selected = (FileToolMode)mode.SelectedIndex;
        if (path.Length < 3 || path[1] != ':' || (path[2] != '\\' && path[2] != '/') ||
            (selected == FileToolMode.Search && name.Length == 0))
        { Status.Text = Locale.Text("Indica una cartella locale e, per la ricerca, un nome."); return; }
        var cancel = new CancellationTokenSource();
        active = cancel;
        scan.Enabled = browse.Enabled = folder.Enabled = mode.Enabled = query.Enabled = false;
        stop.Enabled = true;
        results.Items.Clear();
        Status.Text = Locale.Text("Analisi in corso…");
        using (Activity.Begin())
        try
        {
            var report = await Task.Run(() => FileTools.Scan(path, selected, name, cancel.Token));
            if (IsDisposed) return;
            results.BeginUpdate();
            try
            {
                foreach (var item in report.Items)
                {
                    var row = new ListViewItem(item.Detail) { Tag = item.Path, ToolTipText = item.Path };
                    row.SubItems.Add(item.Bytes.HasValue ? FormatBytes(item.Bytes.Value) : "—");
                    row.SubItems.Add(item.Path);
                    results.Items.Add(row);
                }
            }
            finally { results.EndUpdate(); }
            Status.Text = string.Format(Locale.Text("{0} risultati mostrati · {1} elementi saltati"), report.Items.Count, report.Skipped) +
                (report.Omitted == 0 ? "" : " · " + report.Omitted + Locale.Text(" oltre il limite")) +
                (selected == FileToolMode.Space ? Locale.Text(" · Fino a 30 voci principali e 100 file") : "");
        }
        catch (OperationCanceledException) { if (!IsDisposed) Status.Text = Locale.Text("Analisi interrotta."); }
        catch (Exception ex) { if (!IsDisposed) Status.Text = ex.Message; }
        finally
        {
            active = null;
            cancel.Dispose();
            if (!IsDisposed)
            {
                scan.Enabled = browse.Enabled = folder.Enabled = mode.Enabled = query.Enabled = true;
                stop.Enabled = false;
            }
        }
    }

    private void OpenResult()
    {
        if (results.SelectedItems.Count != 1) return;
        var path = (string)results.SelectedItems[0].Tag;
        try
        {
            string target = TempCleanup.SafeRoot(Directory.Exists(path) ? path : Path.GetDirectoryName(path));
            using (Process.Start(new ProcessStartInfo(target) { UseShellExecute = true })) { }
        }
        catch (IOException ex) { Status.Text = ex.Message; }
        catch (Win32Exception ex) { Status.Text = ex.Message; }
        catch (UnauthorizedAccessException ex) { Status.Text = ex.Message; }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (active != null) active.Cancel();
        base.OnFormClosing(e);
    }
}
