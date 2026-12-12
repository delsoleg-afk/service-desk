// SPDX-License-Identifier: MPL-2.0

using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

internal sealed class BackupHistoryWindow : WindowsToolWindow
{
    private readonly ListBox timeline;
    private readonly TextBox search;
    private readonly ListView files;
    private readonly TextBox location, versionStatus;
    private readonly Button openArchive, refresh, previous, restore, restoreOriginal, legacy, cancel;
    private BackupHistory.Snapshot snapshot;
    private string selection, legacyPath, folder = "";
    private BackupEngine.Destination savedDestination;
    private bool busy;
    private CancellationTokenSource restoreCancellation;

    internal BackupHistoryWindow(string path, BackupEngine.Destination savedDestination = null) : base("Cronologia backup",
        Locale.Text("Scegli una data, trova un file o una cartella e ripristina la copia desiderata."))
    {
        selection = path;
        this.savedDestination = savedDestination;
        ClientSize = new Size(1060, 675);
        MinimumSize = new Size(740, 555);
        var content = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 3 };
        content.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 26));
        content.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 74));
        content.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        content.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        content.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        location = ReadablePath("Archivio del backup");
        content.Controls.Add(location, 0, 0);
        content.SetColumnSpan(location, 2);
        content.Controls.Add(LabelText("Punti di ripristino"), 0, 1);
        var browsing = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2 };
        browsing.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        browsing.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        previous = new CleanerButton("Torna su", singleLineLabel: true);
        previous.Click += (sender, args) => { folder = BackupHistory.ParentOf(folder); UpdateFiles(); };
        versionStatus = ReadablePath("Percorso nel backup");
        versionStatus.Text = Locale.Text("Origini del backup");
        browsing.Controls.Add(previous, 0, 0);
        browsing.Controls.Add(versionStatus, 1, 0);
        content.Controls.Add(browsing, 1, 1);
        timeline = new ListBox
        {
            Dock = DockStyle.Fill, IntegralHeight = false, AccessibleName = Locale.Text("Punti di ripristino")
        };
        CleanerTheme.StyleData(timeline);
        timeline.SelectedIndexChanged += async (sender, args) => await LoadVersionAsync();
        content.Controls.Add(timeline, 0, 2);
        var explorer = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2 };
        explorer.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        explorer.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var searchRow = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2 };
        searchRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        searchRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        searchRow.Controls.Add(LabelText("Cerca in questa data"), 0, 0);
        search = new TextBox { Dock = DockStyle.Fill, AccessibleName = Locale.Text("Cerca in questa data") };
        CleanerTheme.StyleData(search);
        search.TextChanged += (sender, args) => UpdateFiles();
        searchRow.Controls.Add(search, 1, 0);
        explorer.Controls.Add(searchRow, 0, 0);
        files = new ListView
        {
            Dock = DockStyle.Fill, View = View.Details, MultiSelect = false, FullRowSelect = true,
            AccessibleName = Locale.Text("File e cartelle del punto di ripristino"), ShowItemToolTips = true
        };
        CleanerTheme.StyleData(files);
        files.Columns.Add(Locale.Text("Nome"), 300);
        files.Columns.Add(Locale.Text("Modificato"), 138);
        files.Columns.Add(Locale.Text("Dimensione"), 94, HorizontalAlignment.Right);
        files.ClientSizeChanged += (sender, args) =>
            files.Columns[0].Width = Math.Max(150, files.ClientSize.Width - 255);
        files.SelectedIndexChanged += (sender, args) => UpdateActions();
        files.ItemActivate += (sender, args) =>
        {
            var entry = Selected();
            if (entry == null || !entry.Directory) return;
            folder = entry.Relative;
            if (search.TextLength > 0) search.Clear();
            else UpdateFiles();
        };
        explorer.Controls.Add(files, 0, 1);
        content.Controls.Add(explorer, 1, 2);
        LayoutPanel.Controls.Add(content, 0, 3);
        restore = AddFooterButton(Locale.Text("Ripristina in…"), async (sender, args) => await RestoreAsync(false), true);
        restoreOriginal = AddFooterButton(Locale.Text("Ripristina in origine"), async (sender, args) => await RestoreAsync(true));
        openArchive = AddFooterButton(Locale.Text("Scegli archivio"), async (sender, args) =>
        {
            using (var browser = new BackupFolderBrowser(selection ?? "", true))
                if (browser.ShowDialog(this) == DialogResult.OK)
                {
                    this.savedDestination = null;
                    await LoadArchiveAsync(browser.SelectedPath);
                }
        });
        refresh = AddFooterButton(Locale.Text("Aggiorna"), async (sender, args) => await LoadArchiveAsync(selection));
        legacy = AddFooterButton(Locale.Text("Apri backup precedente"), async (sender, args) =>
        {
            string pathToOpen = legacyPath;
            if (pathToOpen == null) return;
            try
            {
                string safe = await Task.Run(() => BackupEngine.SafeDirectory(pathToOpen));
                if (!IsDisposed && legacyPath == pathToOpen) Process.Start(safe);
            }
            catch (Exception error) { if (!IsDisposed) Status.Text = error.Message; }
        });
        cancel = AddFooterButton(Locale.Text("Interrompi ripristino"), (sender, args) => restoreCancellation.Cancel());
        UpdateActions();
        Shown += async (sender, args) => await LoadArchiveAsync(selection);
        FormClosing += (sender, args) =>
        {
            if (restoreCancellation != null) { restoreCancellation.Cancel(); args.Cancel = true; }
        };
    }

    private static Label LabelText(string text)
    {
        return new Label { Text = Locale.Text(text), AutoSize = true, Dock = DockStyle.Fill,
            Padding = new Padding(3, 5, 0, 4), ForeColor = CleanerTheme.Text };
    }

    private static TextBox ReadablePath(string name)
    {
        var path = new TextBox
        {
            ReadOnly = true, BorderStyle = BorderStyle.None, Dock = DockStyle.Fill,
            AccessibleName = Locale.Text(name), BackColor = CleanerTheme.Window,
            Margin = new Padding(3, 5, 3, 4)
        };
        WrapPath(path);
        return path;
    }

    private async Task LoadArchiveAsync(string path)
    {
        if (busy) return;
        selection = path;
        legacyPath = null;
        location.Text = "";
        snapshot = null;
        folder = "";
        SetBusy(true, "Cerco i punti di ripristino…");
        timeline.Items.Clear();
        UpdateFiles();
        try
        {
            var saved = savedDestination;
            var lookup = Task.Run(() =>
            {
                string resolved = saved == null ? path : saved.Resolve();
                string found = string.IsNullOrWhiteSpace(resolved) ? null : BackupHistory.ResolveAccount(resolved);
                string previousBackup = found == null ? null : Path.Combine(found, BackupEngine.DataFolderName(found));
                if (previousBackup != null && !Directory.Exists(previousBackup)) previousBackup = null;
                int unavailable = 0;
                var versions = found == null ? new System.Collections.Generic.List<BackupHistory.Version>() : BackupHistory.ReadTimeline(found, out unavailable);
                return Tuple.Create(resolved, found, previousBackup, versions, unavailable);
            });
            if (await Task.WhenAny(lookup, Task.Delay(10000)) != lookup)
            {
                if (!IsDisposed) Status.Text = Locale.Text("L’archivio non risponde. Controlla il disco o la rete, poi premi Aggiorna.");
                return;
            }
            var catalogue = await lookup;
            if (IsDisposed) return;
            legacyPath = catalogue.Item3;
            location.Text = string.IsNullOrWhiteSpace(catalogue.Item1) ? "" : Locale.Text("Archivio: ") + catalogue.Item1;
            timeline.Items.AddRange(catalogue.Item4.ToArray());
            Status.Text = string.IsNullOrWhiteSpace(catalogue.Item1) ? Locale.Text("Collega il disco di backup o scegli l’archivio.") :
                catalogue.Item2 == null ? Locale.Text("Archivio assente. Scegli il disco di backup o la cartella dell’account.") :
                timeline.Items.Count == 0 ? Locale.Text("Il primo punto di ripristino verrà creato dal prossimo backup.") :
                string.Format(Locale.Text("Punti disponibili: {0} · non leggibili: {1}"), timeline.Items.Count, catalogue.Item5);
        }
        catch (Exception error) { if (!IsDisposed) Status.Text = error.Message; }
        finally { if (!IsDisposed) SetBusy(false, null); }
        if (!IsDisposed && timeline.Items.Count > 0) timeline.SelectedIndex = 0;
    }

    private async Task LoadVersionAsync()
    {
        var selected = timeline.SelectedItem as BackupHistory.Version;
        if (busy || selected == null) return;
        snapshot = null;
        folder = "";
        search.Clear();
        SetBusy(true, "Apro il punto di ripristino…");
        try
        {
            var read = Task.Run(() => BackupHistory.Read(selected));
            if (await Task.WhenAny(read, Task.Delay(15000)) != read)
            {
                if (!IsDisposed) Status.Text = Locale.Text("L’archivio non risponde. Controlla il disco o la rete, poi premi Aggiorna.");
                return;
            }
            var loaded = await read;
            if (IsDisposed) return;
            snapshot = loaded;
            Status.Text = selected.Skipped == 0 ? Locale.Text("Punto di ripristino pronto.") :
                string.Format(Locale.Text("Punto parziale. Elementi saltati durante il backup: {0}."), selected.Skipped);
        }
        catch (Exception error) { if (!IsDisposed) Status.Text = error.Message; }
        finally { if (!IsDisposed) { SetBusy(false, null); UpdateFiles(); } }
    }

    private void UpdateFiles()
    {
        files.BeginUpdate();
        try
        {
            files.Items.Clear();
            versionStatus.Text = string.IsNullOrEmpty(folder) || snapshot == null ? Locale.Text("Origini del backup") : BackupHistory.DisplayPath(snapshot, folder);
            if (snapshot == null) return;
            string query = search.Text.Trim();
            var rows = snapshot.Entries.Values.Where(entry => query.Length == 0
                ? string.Equals(BackupHistory.ParentOf(entry.Relative), folder, StringComparison.OrdinalIgnoreCase)
                : entry.Relative.IndexOf(query, StringComparison.CurrentCultureIgnoreCase) >= 0 ||
                    BackupHistory.DisplayName(snapshot, entry).IndexOf(query, StringComparison.CurrentCultureIgnoreCase) >= 0);
            var visible = rows.OrderBy(entry => entry.Directory ? 0 : 1).ThenBy(entry => entry.Name).Take(5001).ToArray();
            if (visible.Length > 5000) versionStatus.Text = Locale.Text("Mostro i primi 5.000 elementi. Usa la ricerca per restringere i risultati.");
            foreach (var entry in visible.Take(5000))
            {
                string title = BackupHistory.DisplayName(snapshot, entry);
                if (entry.Directory) title = "▸ " + title;
                if (query.Length > 0) title += "  ·  " + BackupHistory.DisplayPath(snapshot, BackupHistory.ParentOf(entry.Relative));
                files.Items.Add(new ListViewItem(new[] { title, entry.Directory ? "" : entry.Modified.ToLocalTime().ToString("g"),
                    entry.Directory ? "" : FormatBytes(entry.Bytes) }) { Tag = entry, ToolTipText = BackupHistory.DisplayPath(snapshot, entry.Relative) });
            }
        }
        finally { files.EndUpdate(); UpdateActions(); }
    }

    private BackupHistory.Entry Selected()
    {
        return files.SelectedItems.Count == 1 ? files.SelectedItems[0].Tag as BackupHistory.Entry : null;
    }

    private async Task RestoreAsync(bool original)
    {
        var entry = Selected();
        if (busy || entry == null || snapshot == null) return;
        try
        {
            string target;
            if (original) target = BackupHistory.OriginalParent(snapshot, entry);
            else
            {
                using (var browser = new BackupFolderBrowser(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), true))
                {
                    if (browser.ShowDialog(this) != DialogResult.OK) return;
                    target = browser.SelectedPath;
                }
            }
            if (string.IsNullOrEmpty(target)) return;
            if (MessageBox.Show(this, string.Format(Locale.Text("Ripristinare «{0}» in questa cartella?"), BackupHistory.DisplayName(snapshot, entry)) +
                Environment.NewLine + target + Environment.NewLine + Locale.Text("I file già presenti vengono conservati."), Text,
                MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            using (var source = new CancellationTokenSource())
            {
                restoreCancellation = source;
                SetBusy(true, "Verifica e ripristino in corso…");
                var progress = new Progress<string>(value => { if (!IsDisposed && busy) Status.Text = value; });
                var updates = (IProgress<string>)progress;
                var counter = Activity.CreateCounter();
                var result = await Task.Run(() => BackupHistory.Restore(snapshot, entry, target, source.Token,
                    (number, total, name) => { if (number == 1 || number == total || number % 25 == 0)
                        { counter(number - 1, total); updates.Report(number + "/" + total + " · " + name); } }));
                if (IsDisposed) return;
                Activity.ReportPercentage(100);
                Status.Text = string.Format(Locale.Text("Ripristinati: {0} file · saltati: {1}"), result.Files, result.Skipped);
                MessageBox.Show(this, Status.Text + Environment.NewLine + target + Environment.NewLine + string.Join(Environment.NewLine, result.Unavailable),
                    Text, MessageBoxButtons.OK, result.Skipped == 0 ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
            }
        }
        catch (OperationCanceledException) { if (!IsDisposed) Status.Text = Locale.Text("Ripristino interrotto. I file già recuperati sono disponibili."); }
        catch (Exception error) { if (!IsDisposed) Status.Text = error.Message; }
        finally { restoreCancellation = null; if (!IsDisposed) SetBusy(false, null); }
    }

    private void SetBusy(bool value, string status)
    {
        busy = value;
        if (status != null) Status.Text = Locale.Text(status);
        Activity.SetActive(value);
        UpdateActions();
    }

    private void UpdateActions()
    {
        if (restore == null) return;
        var entry = Selected();
        restore.Enabled = !busy && entry != null;
        string original = null;
        if (!busy && entry != null)
            try { original = BackupHistory.OriginalParent(snapshot, entry); } catch (Exception) { }
        restoreOriginal.Enabled = !string.IsNullOrEmpty(original);
        previous.Enabled = !busy && folder.Length > 0 && search.TextLength == 0;
        search.Enabled = !busy && snapshot != null;
        files.Enabled = timeline.Enabled = openArchive.Enabled = refresh.Enabled = !busy;
        legacy.Enabled = !busy && legacyPath != null;
        cancel.Enabled = restoreCancellation != null;
        cancel.Visible = cancel.Enabled;
    }
}
