// SPDX-License-Identifier: MPL-2.0

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

internal sealed class AppUninstallWindow : WindowsToolWindow
{
    internal const string ToolTitle = "Disinstalla applicazioni";
    private readonly TextBox search, report;
    private readonly ListView apps, dormant, residues;
    private readonly Button refresh, selectDormant, clear, uninstall, analyze, remove, stop;
    private readonly TabControl tabs;
    private readonly HashSet<string> selected = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> available = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    private AppRemoval.App[] installed = new AppRemoval.App[0], lastRemoved = new AppRemoval.App[0];
    private volatile bool stopAfterCurrent;
    private bool busy, runningQueue, updating;

    internal AppUninstallWindow() : base(ToolTitle,
        Locale.Text("Spunta più app per disinstallarle in sequenza. Le app con un ultimo avvio rilevato da almeno 90 giorni sono proposte a parte."))
    {
        ClientSize = new Size(1080, 695);
        MinimumSize = new Size(740, 525);
        Commands.Controls.Add(new Label { Text = Locale.Text("Cerca applicazione"), AutoSize = true, Margin = new Padding(0, 11, 7, 0) });
        search = new TextBox { Width = 165, Margin = new Padding(0, 7, 9, 5), AccessibleName = Locale.Text("Cerca applicazione") };
        CleanerTheme.StyleData(search);
        Commands.Controls.Add(search);
        refresh = AddButton(Locale.Text("Aggiorna elenco"), async (sender, args) => await LoadAppsAsync());
        AddButton(Locale.Text("App installate di Windows"), (sender, args) =>
        {
            try { AppRemoval.OpenSettings(); }
            catch (Exception ex) { Status.Text = ex.Message; }
        });
        selectDormant = AddButton(Locale.Text("Spunta le suggerite visibili"), (sender, args) =>
        {
            foreach (ListViewItem row in dormant.Items) selected.Add(((AppRemoval.App)row.Tag).Id);
            RefreshChecks();
        });
        clear = AddButton(Locale.Text("Azzera selezione"), (sender, args) => { selected.Clear(); RefreshChecks(); });
        uninstall = AddFooterButton(Locale.Text("Disinstalla app selezionate"), async (sender, args) => await StartUninstallAsync(), true);
        stop = AddFooterButton(Locale.Text("Ferma dopo questa app"), (sender, args) =>
        {
            stopAfterCurrent = true;
            UpdateActions();
        });
        analyze = AddFooterButton(Locale.Text("Verifica residui"), async (sender, args) => await ScanResiduesAsync());
        remove = AddFooterButton(Locale.Text("Pulisci residui selezionati"), async (sender, args) => await CleanResiduesAsync(), true);
        apps = MakeList(new[] { Locale.Text("Applicazione"), Locale.Text("Versione"), Locale.Text("Editore"), Locale.Text("Rimozione") },
            new[] { 280, 110, 205, 165 });
        dormant = MakeList(new[] { Locale.Text("Applicazione"), Locale.Text("Ultimo avvio rilevato"), Locale.Text("Editore"), Locale.Text("Rimozione") },
            new[] { 255, 165, 175, 165 });
        residues = MakeList(new[] { Locale.Text("Applicazione"), Locale.Text("Cartella residua"), Locale.Text("File"), Locale.Text("Dimensione") },
            new[] { 180, 385, 65, 100 });
        report = new TextBox { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill };
        tabs = new TabControl { Dock = DockStyle.Fill };
        AddPage(Locale.Text("Applicazioni installate"), apps);
        AddPage(Locale.Text("Possibili app dormienti"), dormant);
        AddPage(Locale.Text("Resoconto disinstallazione"), report);
        AddPage(Locale.Text("Residui da verificare"), residues);
        LayoutPanel.Controls.Add(tabs, 0, 3);
        tabs.SelectedIndexChanged += (sender, args) => UpdateActions();
        apps.ItemChecked += AppChecked;
        dormant.ItemChecked += AppChecked;
        residues.ItemChecked += (sender, args) => UpdateActions();
        search.TextChanged += (sender, args) => FilterApps();
        FormClosing += (sender, args) =>
        {
            if (!runningQueue || args.CloseReason == CloseReason.WindowsShutDown) return;
            args.Cancel = true;
            Status.Text = Locale.Text("La coda è attiva. Puoi fermarla alla fine dell’app corrente.");
        };
        UpdateActions();
        Shown += async (sender, args) => await LoadAppsAsync();
    }

    private static ListView MakeList(string[] captions, int[] widths)
    {
        var list = new ListView
        {
            Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, HideSelection = false,
            ShowItemToolTips = true, CheckBoxes = true
        };
        for (int i = 0; i < captions.Length; i++) list.Columns.Add(captions[i], widths[i]);
        CleanerTheme.StyleData(list);
        return list;
    }

    private void AddPage(string title, Control view)
    {
        var page = new TabPage(title) { BackColor = CleanerTheme.Window, Padding = new Padding(9) };
        page.Controls.Add(view);
        tabs.TabPages.Add(page);
    }

    private async Task LoadAppsAsync()
    {
        await RunAsync(Locale.Text("Ricerca delle applicazioni installate…"), async progress =>
        {
            string summary = await ReloadAsync();
            if (!IsDisposed) Status.Text = summary;
        });
    }

    private async Task<string> ReloadAsync()
    {
        var found = await Task.Run(() =>
        {
            string notice;
            return Tuple.Create(AppRemoval.Inventory(out notice), notice);
        });
        if (IsDisposed) return "";
        installed = found.Item1;
        available.Clear();
        foreach (var app in installed.Where(AppRemoval.CanRemove)) available.Add(app.Id);
        selected.IntersectWith(available);
        FilterApps();
        return string.Format(Locale.Text("{0} app rilevate · {1} con avvio rilevato almeno 90 giorni fa."),
            installed.Length, installed.Count(app => app.LastLaunchUtc != default(DateTime))) +
            (found.Item2.Length == 0 ? "" : Environment.NewLine + found.Item2);
    }

    private void FilterApps()
    {
        string query = search.Text.Trim();
        updating = true;
        foreach (var list in new[] { apps, dormant }) list.BeginUpdate();
        try
        {
            apps.Items.Clear();
            dormant.Items.Clear();
            var visible = installed.Where(app => app.Name.IndexOf(query, StringComparison.CurrentCultureIgnoreCase) >= 0 ||
                app.Publisher.IndexOf(query, StringComparison.CurrentCultureIgnoreCase) >= 0).ToArray();
            foreach (var app in visible) apps.Items.Add(Row(app, false));
            foreach (var app in visible.Where(app => app.LastLaunchUtc != default(DateTime)).OrderBy(app => app.LastLaunchUtc))
                dormant.Items.Add(Row(app, true));
        }
        finally
        {
            foreach (var list in new[] { apps, dormant }) list.EndUpdate();
            updating = false;
        }
        UpdateActions();
    }

    private ListViewItem Row(AppRemoval.App app, bool suggestion)
    {
        string executable, arguments;
        var mode = AppRemoval.PlanCommand(app, out executable, out arguments);
        var row = new ListViewItem(app.Name) { Tag = app, Checked = selected.Contains(app.Id),
            ToolTipText = suggestion ? Locale.Text("L’ultimo avvio registrato da Esplora file risale ad almeno 90 giorni fa. La cronologia può essere incompleta.") :
                app.Package ? Locale.Text("App pacchettizzata dell’utente corrente") : app.Location ?? app.Name };
        row.SubItems.Add(suggestion ? app.LastLaunchUtc.ToLocalTime().ToString("d") : app.Version);
        row.SubItems.Add(app.Publisher);
        row.SubItems.Add(!available.Contains(app.Id) ? Locale.Text("Da impostazioni Windows") :
            mode == AppRemoval.Mode.Silent ? Locale.Text("Automatica") : Locale.Text("Con finestra del produttore"));
        if (!available.Contains(app.Id)) row.ForeColor = CleanerTheme.Muted;
        return row;
    }

    private void AppChecked(object sender, ItemCheckedEventArgs args)
    {
        if (updating || !(args.Item.Tag is AppRemoval.App)) return;
        var app = (AppRemoval.App)args.Item.Tag;
        if (!args.Item.Checked) selected.Remove(app.Id);
        else if (!busy && available.Contains(app.Id)) selected.Add(app.Id);
        RefreshChecks();
    }

    private void RefreshChecks()
    {
        updating = true;
        try
        {
            foreach (var list in new[] { apps, dormant })
                foreach (ListViewItem row in list.Items) row.Checked = selected.Contains(((AppRemoval.App)row.Tag).Id);
        }
        finally { updating = false; }
        UpdateActions();
    }

    private async Task StartUninstallAsync()
    {
        var chosen = installed.Where(app => selected.Contains(app.Id)).ToArray();
        bool clean;
        if (busy || chosen.Length == 0 || !ConfirmSelection(chosen, out clean)) return;
        stopAfterCurrent = false;
        runningQueue = true;
        report.Clear();
        residues.Items.Clear();
        lastRemoved = new AppRemoval.App[0];
        tabs.SelectedIndex = 2;
        try
        {
            await RunAsync(Locale.Text("Avvio della coda di disinstallazione…"), async progress =>
            {
                var removed = new List<AppRemoval.App>();
                int processed = 0, absent = 0, pending = 0, failed = 0;
                for (; processed < chosen.Length && !stopAfterCurrent; processed++)
                {
                    Activity.Report(processed, chosen.Length);
                    var app = chosen[processed];
                    string stage = string.Format(Locale.Text("{0} di {1} · {2}"), processed + 1, chosen.Length, app.Name);
                    report.AppendText(stage + Environment.NewLine);
                    Status.Text = stage;
                    try
                    {
                        var outcome = await Task.Run(() => AppRemoval.Uninstall(app, phase => progress.Report(stage + " · " + phase)));
                        switch (outcome)
                        {
                            case AppRemoval.ResultState.Removed:
                                removed.Add(app);
                                selected.Remove(app.Id);
                                Log(Locale.Text("Rimozione verificata."));
                                if (clean && !app.Package)
                                    try
                                    {
                                        string result = await Task.Run(() => AppRemoval.CleanResidues(app,
                                            AppRemoval.FindResidues(app, progress.Report), progress.Report));
                                        Log(result);
                                    }
                                    catch (Exception ex) { Log(Locale.Text("Pulizia residui interrotta. ") + ex.Message); }
                                break;
                            case AppRemoval.ResultState.Absent:
                                absent++;
                                selected.Remove(app.Id);
                                Log(Locale.Text("App già assente."));
                                break;
                            case AppRemoval.ResultState.PendingRestart:
                                pending++;
                                selected.Remove(app.Id);
                                Log(Locale.Text("Serve un riavvio per completare la rimozione."));
                                break;
                            default:
                                failed++;
                                Log(Locale.Text("Windows mostra ancora l’app come installata."));
                                break;
                        }
                    }
                    catch (Exception ex) { failed++; Log(ex.Message); }
                }
                lastRemoved = removed.Where(app => !app.Package).ToArray();
                Activity.Report(0, 0);
                string summary = string.Format(Locale.Text("Rimosse: {0} · Già assenti: {1} · Da riavviare: {2} · Da verificare: {3} · Non avviate: {4}."),
                    removed.Count, absent, pending, failed, chosen.Length - processed);
                Log(summary);
                await ReloadAsync();
                if (!IsDisposed) Status.Text = summary;
            });
        }
        finally
        {
            runningQueue = false;
            if (!IsDisposed) UpdateActions();
        }
    }

    private void Log(string line) { report.AppendText("  " + line + Environment.NewLine + Environment.NewLine); }

    private bool ConfirmSelection(AppRemoval.App[] chosen, out bool clean)
    {
        using (var dialog = new Form { Text = Locale.Text("Conferma la disinstallazione"),
            StartPosition = FormStartPosition.CenterParent, ClientSize = new Size(650, 395),
            MinimumSize = new Size(550, 370), ShowInTaskbar = false, MinimizeBox = false, MaximizeBox = false })
        {
            CleanerTheme.Apply(dialog);
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(16), ColumnCount = 1, RowCount = 4 };
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.Controls.Add(new Label { AutoSize = true, MaximumSize = new Size(550, 0),
                Text = Locale.Text("Controlla le app selezionate. Service Desk le rimuove una alla volta. Windows o il produttore possono chiedere una conferma."),
                Margin = new Padding(0, 0, 0, 10) });
            var names = new ListBox { Dock = DockStyle.Fill, HorizontalScrollbar = true };
            names.Items.AddRange(chosen.Select(app => app.Name + (string.IsNullOrEmpty(app.Version) ? "" : " · " + app.Version)).ToArray());
            layout.Controls.Add(names);
            var option = new CheckBox { AutoSize = true, Margin = new Padding(0, 8, 0, 8),
                Text = Locale.Text("Pulisci anche cache, log e temporanei residui delle app rimosse") };
            layout.Controls.Add(option);
            var actions = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Dock = DockStyle.Fill };
            var start = new CleanerButton(Locale.Text("Avvia disinstallazione"), true) { DialogResult = DialogResult.OK };
            var cancel = new CleanerButton(Locale.Text("Annulla"), false) { DialogResult = DialogResult.Cancel };
            actions.Controls.Add(start);
            actions.Controls.Add(cancel);
            layout.Controls.Add(actions);
            dialog.Controls.Add(layout);
            dialog.CancelButton = cancel;
            dialog.ActiveControl = cancel;
            bool accepted = dialog.ShowDialog(this) == DialogResult.OK;
            clean = option.Checked;
            return accepted;
        }
    }

    private async Task ScanResiduesAsync()
    {
        var completed = lastRemoved;
        if (completed.Length == 0) return;
        await RunAsync(Locale.Text("Ricerca dei residui delle app rimosse…"), async progress =>
        {
            residues.Items.Clear();
            var found = await Task.Run(() => completed.SelectMany(app =>
            {
                try { return AppRemoval.FindResidues(app, progress.Report).Select(item => Tuple.Create(app, item)).ToArray(); }
                catch (Exception ex) { progress.Report(app.Name + " · " + ex.Message); return new Tuple<AppRemoval.App, AppRemoval.Residue>[0]; }
            }).ToArray());
            if (IsDisposed) return;
            foreach (var item in found)
            {
                var row = new ListViewItem(item.Item1.Name) { Tag = item, ToolTipText = item.Item2.Path };
                row.SubItems.Add(item.Item2.Path);
                row.SubItems.Add(item.Item2.Files.Count.ToString());
                row.SubItems.Add(FormatBytes(item.Item2.Files.Sum(file => file.Length)));
                residues.Items.Add(row);
            }
            tabs.SelectedIndex = 3;
            Status.Text = found.Length == 0 ? Locale.Text("Nessun residuo idoneo trovato.") :
                string.Format(Locale.Text("Cartelle residue trovate: {0}. Spunta le voci da pulire."), found.Length);
        });
    }

    private async Task CleanResiduesAsync()
    {
        var chosen = residues.CheckedItems.Cast<ListViewItem>()
            .Select(row => (Tuple<AppRemoval.App, AppRemoval.Residue>)row.Tag).ToArray();
        if (chosen.Length == 0 || MessageBox.Show(this, Locale.Text("Eliminare i file residui selezionati?"),
            Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        await RunAsync(Locale.Text("Pulizia dei residui selezionati…"), async progress =>
        {
            foreach (var group in chosen.GroupBy(item => item.Item1))
            {
                try
                {
                    string result = await Task.Run(() => AppRemoval.CleanResidues(group.Key,
                        group.Select(item => item.Item2).ToArray(), progress.Report));
                    Log(group.Key.Name + " · " + result);
                }
                catch (Exception ex) { Log(group.Key.Name + " · " + ex.Message); }
            }
            if (IsDisposed) return;
            residues.Items.Clear();
            tabs.SelectedIndex = 2;
            Status.Text = Locale.Text("Controlla il resoconto della pulizia.");
        });
    }

    private async Task RunAsync(string status, Func<IProgress<string>, Task> action)
    {
        if (busy) return;
        busy = true;
        UpdateActions();
        Status.Text = status;
        IProgress<string> progress = new Progress<string>(value => { if (busy && !IsDisposed) Status.Text = value; });
        try { using (Activity.Begin()) await action(progress); }
        catch (Exception ex) { if (!IsDisposed) Status.Text = ex.Message; }
        finally { busy = false; if (!IsDisposed) UpdateActions(); }
    }

    private void UpdateActions()
    {
        int page = tabs.SelectedIndex;
        search.Enabled = refresh.Enabled = apps.Enabled = dormant.Enabled = residues.Enabled = !busy;
        selectDormant.Visible = page == 1;
        selectDormant.Enabled = !busy && dormant.Items.Count > 0;
        clear.Visible = page < 2;
        clear.Enabled = !busy && selected.Count > 0;
        uninstall.Visible = page < 2 && !runningQueue;
        uninstall.Enabled = !busy && selected.Count > 0;
        uninstall.Text = selected.Count > 0 ? string.Format(Locale.Text("Disinstalla selezionate ({0})"), selected.Count) :
            Locale.Text("Disinstalla app selezionate");
        stop.Visible = runningQueue;
        stop.Enabled = runningQueue && !stopAfterCurrent;
        analyze.Visible = !runningQueue && page >= 2;
        analyze.Enabled = !busy && lastRemoved.Length > 0;
        remove.Visible = page == 3;
        remove.Enabled = !busy && residues.CheckedItems.Count > 0;
    }
}
