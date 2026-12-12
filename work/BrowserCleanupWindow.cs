// SPDX-License-Identifier: MPL-2.0

using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;

internal sealed class BrowserCleanupWindow : WindowsToolWindow
{
    private readonly Task<string> startup;
    private readonly TextBox output;
    private readonly ListView cacheChoices;
    private readonly Button inspect, clean, recommended, selectAll;
    private bool busy;

    internal BrowserCleanupWindow(Task<string> startup) : base("Pulizia dei browser",
        Locale.Text("Scegli il browser e i dati da rimuovere. La selezione consigliata include solo la cache dei siti. I preferiti, le password salvate e i file scaricati restano al loro posto."))
    {
        this.startup = startup;
        ClientSize = new Size(1010, 675);
        MinimumSize = new Size(740, 510);
        recommended = AddButton(Locale.Text("Selezione consigliata"), (sender, args) => SelectCaches(false));
        selectAll = AddButton(Locale.Text("Seleziona tutte le cache"), (sender, args) => SelectCaches(true));
        clean = AddFooterButton("Pulisci i dati selezionati", async (sender, args) => await Run(true), true);
        inspect = AddFooterButton("Analizza i dati selezionati", async (sender, args) => await Run(false));
        AddButton(Locale.Text("Svuota Cestino"), async (sender, args) =>
        {
            if (busy) return;
            if (MessageBox.Show(this, Locale.Text("Vuoi eliminare definitivamente i file che hai spostato nel Cestino?"),
                Locale.Text("Svuota Cestino"), MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
                MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            busy = true;
            var button = (Button)sender;
            button.Enabled = false;
            UpdateActions();
            Status.Text = Locale.Text("Svuotamento del Cestino…");
            using (Activity.Begin())
            try
            {
                int result = await Task.Run(() => SHEmptyRecycleBinW(IntPtr.Zero, null, 1 | 2 | 4));
                if (!IsDisposed) Status.Text = result == 0 ? Locale.Text("Cestino svuotato.") :
                    Locale.Text("Windows ha segnalato un problema o il Cestino è già vuoto.");
            }
            catch (Exception ex) { if (!IsDisposed) Status.Text = ex.Message; }
            finally
            {
                busy = false;
                if (!IsDisposed) { button.Enabled = true; UpdateActions(); }
            }
        });
        var storage = AddButton(Locale.Text("Archiviazione Windows"), (sender, args) =>
        {
            try { using (Process.Start(new ProcessStartInfo("ms-settings:storagesense") { UseShellExecute = true })) { } }
            catch (Win32Exception ex) { Status.Text = ex.Message; }
        });
        Commands.SetFlowBreak(storage, true);
        var automatic = new CheckBox
        {
            Text = Locale.Text("All’apertura pulisci le cache datate dei browser chiusi"),
            Checked = BrowserCleanup.IsEnabled(), AutoSize = true, Margin = new Padding(1, 8, 0, 8)
        };
        automatic.CheckedChanged += (sender, args) => BrowserCleanup.SetEnabled(automatic.Checked);
        Commands.Controls.Add(automatic);
        cacheChoices = new ListView
        {
            Dock = DockStyle.Fill, View = View.Details, CheckBoxes = true, FullRowSelect = true,
            AccessibleName = Locale.Text("Browser e tipi di dati selezionabili")
        };
        cacheChoices.Columns.Add("Browser", 120);
        cacheChoices.Columns.Add(Locale.Text("Dati da pulire"), 225);
        var choices = BrowserCleanup.CacheOptions(includePersonalData: true);
        if (choices.Any(option => option.Browser == "Firefox"))
            AddButton("Cronologia di Firefox", (sender, args) => MessageBox.Show(this,
                Locale.Text("In Firefox premi Ctrl+Maiusc+Canc. Scegli l’intervallo e seleziona la cronologia da cancellare. I segnalibri restano disponibili."),
                Locale.Text("Cronologia di Firefox"), MessageBoxButtons.OK, MessageBoxIcon.Information));
        foreach (var option in choices)
        {
            var row = new ListViewItem(option.Browser) { Tag = option };
            row.SubItems.Add(Locale.Text(option.Label));
            cacheChoices.Items.Add(row);
        }
        cacheChoices.ItemChecked += (sender, args) => UpdateActions();
        cacheChoices.Resize += (sender, args) =>
        {
            cacheChoices.Columns[0].Width = TextRenderer.MeasureText("DuckDuckGo", cacheChoices.Font).Width + CleanerTheme.Scale(30);
            cacheChoices.Columns[1].Width = Math.Max(100, cacheChoices.ClientSize.Width -
                cacheChoices.Columns[0].Width - SystemInformation.VerticalScrollBarWidth - 5);
        };
        output = new TextBox
        {
            Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical,
            BackColor = Color.White, AccessibleName = Locale.Text("Resoconto della pulizia dei browser")
        };
        var sections = new TableLayoutPanel { ColumnCount = 2, RowCount = 2, Dock = DockStyle.Fill };
        sections.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 53));
        sections.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 47));
        sections.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        sections.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        sections.Controls.Add(SectionTitle(Locale.Text("Dati da controllare")), 0, 0);
        sections.Controls.Add(SectionTitle(Locale.Text("Resoconto")), 1, 0);
        sections.Controls.Add(cacheChoices, 0, 1);
        sections.Controls.Add(output, 1, 1);
        CleanerTheme.StyleData(cacheChoices);
        CleanerTheme.StyleData(output);
        LayoutPanel.Controls.Add(sections, 0, 3);
        SelectCaches(false);
        Shown += async (sender, args) =>
        {
            if (this.startup != null) await ShowReport(this.startup, Locale.Text("Pulizia automatica all’apertura"));
        };
    }

    private static Label SectionTitle(string title)
    {
        return new Label { Text = title, Font = CleanerTheme.Semibold, AutoSize = true, Margin = new Padding(3, 3, 3, 7) };
    }

    private void SelectCaches(bool all)
    {
        foreach (ListViewItem row in cacheChoices.Items)
            row.Checked = !((BrowserCleanup.CacheOption)row.Tag).Personal &&
                (all || ((BrowserCleanup.CacheOption)row.Tag).Recommended);
        UpdateActions();
    }

    private void UpdateActions()
    {
        inspect.Enabled = clean.Enabled = !busy && cacheChoices.CheckedItems.Count > 0;
        recommended.Enabled = selectAll.Enabled = !busy && cacheChoices.Items.Count > 0;
        cacheChoices.Enabled = !busy;
    }

    private async Task Run(bool delete)
    {
        if (busy) return;
        BrowserCleanup.CacheOption[] selected = cacheChoices.CheckedItems.Cast<ListViewItem>()
            .Select(row => (BrowserCleanup.CacheOption)row.Tag).ToArray();
        if (selected.Length == 0) return;
        var browsers = new MemoryWindow.OpenApp[0];
        bool force = false;
        if (delete)
        {
            if (selected.Any(choice => choice.Personal) && MessageBox.Show(this,
                Locale.Text("Confermi la rimozione dei dati selezionati da tutti i profili dei browser indicati? Eliminare i cookie può scollegarti dai siti. La cronologia dei download viene rimossa insieme alla cronologia di navigazione."),
                Locale.Text("Pulisci i dati selezionati"), MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
                MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            busy = true;
            UpdateActions();
            try
            {
                Status.Text = Locale.Text("Controllo dei browser aperti…");
                using (Activity.Begin())
                    browsers = await Task.Run(() => OneClickPreparationWindow.FindBrowserProcesses(selected));
            }
            finally { busy = false; if (!IsDisposed) UpdateActions(); }
            if (IsDisposed) return;
            DialogResult answer = BrowserClosureWindow.Ask(this, selected, browsers);
            if (answer == DialogResult.Cancel)
            {
                Status.Text = Locale.Text("Pulizia annullata.");
                return;
            }
            force = answer == DialogResult.Yes;
        }
        output.Clear();
        bool completed = false;
        IProgress<string> progress = new Progress<string>(message =>
        {
            if (!completed && !IsDisposed) Status.Text = message;
        });
        using (Activity.Begin())
        {
            var count = Activity.CreateCounter();
            await ShowReport(Task.Run(() =>
            {
                string closure = "";
                if (force)
                {
                    progress.Report(Locale.Text("Chiusura delle app e dei browser"));
                    closure = OneClickPreparationWindow.CloseAndReport(browsers, selected) + Environment.NewLine + Environment.NewLine;
                }
                return closure + BrowserCleanup.Run(DateTime.MaxValue, delete, thorough: true, progress: progress.Report,
                    options: selected, count: count);
            }),
                delete ? Locale.Text("Pulizia dei dati") : Locale.Text("Analisi dei dati"));
        }
        completed = true;
    }

    private async Task ShowReport(Task<string> report, string action)
    {
        busy = true;
        UpdateActions();
        Status.Text = action + Locale.Text(" in corso.");
        string text;
        try { using (Activity.Begin()) text = await report; }
        catch (Exception ex) { text = Locale.Text("Dati dei browser non disponibili. ") + ex.Message; }
        if (IsDisposed) return;
        output.Text = text;
        Status.Text = action + Locale.Text(" completata.");
        busy = false;
        UpdateActions();
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SHEmptyRecycleBinW(IntPtr owner, string rootPath, uint flags);
}

internal sealed class BrowserClosureWindow : WindowsToolWindow
{
    private readonly ListBox browsers;

    internal BrowserClosureWindow(string[] open, Func<string[]> findOpen, bool canForce = true)
        : base(Locale.Text("Chiudi i browser prima della pulizia"),
        Locale.Text("Salva il lavoro prima di proseguire. La chiusura forzata dei browser può perdere le modifiche non salvate. ") +
        Locale.Text("Se prosegui, la pulizia salta i dati dei browser ancora aperti."))
    {
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(780, 435);
        MinimumSize = new Size(630, 355);
        browsers = new ListBox
        {
            Dock = DockStyle.Fill, IntegralHeight = false, AccessibleName = Locale.Text("Browser aperti")
        };
        LayoutPanel.Controls.Add(browsers, 0, 3);
        browsers.Items.AddRange(open);
        var retry = AddButton(Locale.Text("Ricontrolla"), (sender, args) =>
        {
            string[] remaining = findOpen();
            if (remaining.Length == 0)
            {
                DialogResult = DialogResult.OK;
                return;
            }
            browsers.Items.Clear();
            browsers.Items.AddRange(remaining);
            Status.Text = Locale.Text("Alcuni browser sono ancora in esecuzione.");
        }, true);
        var force = AddFooterButton(Locale.Text("Forza chiusura e pulisci"), (sender, args) => DialogResult = DialogResult.Yes, true);
        force.Enabled = canForce;
        AddFooterButton("Pulisci i browser chiusi", (sender, args) => DialogResult = DialogResult.Ignore);
        var cancel = AddFooterButton(Locale.Text("Annulla"), (sender, args) => DialogResult = DialogResult.Cancel);
        CancelButton = cancel;
        Shown += (sender, args) => cancel.Focus();
        FitBodyToContent(() => (Math.Max(2, browsers.Items.Count) + 1) * browsers.ItemHeight + CleanerTheme.Scale(12));
    }

    internal static DialogResult Ask(IWin32Window owner, BrowserCleanup.CacheOption[] options, MemoryWindow.OpenApp[] candidates)
    {
        Func<string[]> findOpen = () => BrowserCleanup.OpenBrowsers(options);
        string[] open = OneClickPreparationWindow.BrowserNames(options, candidates);
        if (open.Length == 0) return DialogResult.OK;
        using (var dialog = new BrowserClosureWindow(open, findOpen, candidates.Length > 0))
            return dialog.ShowDialog(owner);
    }
}
