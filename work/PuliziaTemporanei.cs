// SPDX-License-Identifier: MPL-2.0

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows.Forms;

#if !INFOAZI_SUITE
[assembly: AssemblyTitle("Pulizia Temporanei | InfoAzi")]
[assembly: AssemblyProduct("Strumenti Windows InfoAzi")]
[assembly: AssemblyVersion("1.0.3.0")]
[assembly: AssemblyFileVersion("1.0.3.0")]

internal static class PuliziaTemporanei
{
    [STAThread]
    private static void Main()
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        if (!AdminStartup.CanRun()) return;
        Task startup = AutomaticTempCleanup.StartOnOpen();
        using (var form = new PuliziaWindow())
            Application.Run(form);
        startup.GetAwaiter().GetResult();
    }
}
#endif

internal sealed class PuliziaWindow : WindowsToolWindow
{
    private readonly ListView files;
    private readonly TextBox cleanupReport;
    internal const string EmptyLabel = "Pulisci cartella %TEMP%";
    internal const string DeveloperAppsLabel = "Pulisci Codex e altre app";
    private readonly Button cleanAll, cleanDeveloperApps, empty, scan, select, delete;
    private readonly CheckBox automatic;
    private readonly string root, rootError;
    private bool busy, updatingPreference;

    internal PuliziaWindow(bool startOnShown = true) : base(Locale.Text("Pulizia temporanei"),
        Locale.Text("Pulizia completa svuota %TEMP%, ripulisce la cache DirectX e rimuove i residui Windows idonei. ") +
        Locale.Text("Per Download scegli tu. Analizza mostra i file di %TEMP% datati di almeno 7 giorni."))
    {
        try { root = AutomaticTempCleanup.CurrentFolder(); }
        catch (Exception error) { rootError = error.Message; }
        cleanAll = AddButton(Locale.Text("Pulizia completa"), async (sender, args) => await CleanAllAsync(), true);
        cleanDeveloperApps = AddButton(Locale.Text(DeveloperAppsLabel), async (sender, args) =>
            await RunCleanupAsync(Locale.Text("Preparazione della pulizia di Codex e altre app…"),
                (progress, count) => Task.Run(() => DeveloperAppCleanup.CleanFocused(progress, count))));
        cleanDeveloperApps.AccessibleDescription = Locale.Text("Controlla cache e vecchie versioni idonee di Codex, Claude, Cursor e Windsurf.");
        empty = AddButton(EmptyLabel, async (sender, args) => await EmptyAsync());
        scan = AddButton(Locale.Text("&Analizza"), async (sender, args) => await ScanAsync());
        select = AddButton(Locale.Text("Seleziona &tutti"), (sender, args) =>
        {
            foreach (ListViewItem row in files.Items)
                row.Checked = true;
        });
        delete = AddButton(Locale.Text("&Elimina selezionati"), async (sender, args) => await DeleteAsync());
        AddButton(Locale.Text("&Archiviazione Windows"), (sender, args) =>
        {
            try { using (Process.Start(new ProcessStartInfo("ms-settings:storagesense") { UseShellExecute = true })) { } }
            catch (Exception error) { Status.Text = error.Message; }
        });
        automatic = new CheckBox
        {
            Text = Locale.Text("Pulisci %TEMP% automaticamente all’apertura"), AutoSize = true,
            Margin = new Padding(0, 7, 0, 5),
            Checked = root != null && AutomaticTempCleanup.IsEnabled()
        };
        automatic.CheckedChanged += (sender, args) => ChangeAutomaticPreference();
        Commands.Controls.Add(automatic);

        files = new ListView
        {
            AccessibleName = Locale.Text("File temporanei selezionabili"),
            Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true,
            CheckBoxes = true, HideSelection = false, UseCompatibleStateImageBehavior = false, ShowItemToolTips = true
        };
        files.Columns.Add("File", 365);
        files.Columns.Add(Locale.Text("Dimensione"), 125, HorizontalAlignment.Right);
        files.Columns.Add(Locale.Text("Ultima modifica"), 155);
        files.ItemChecked += (sender, args) => UpdateButtons();
        cleanupReport = new TextBox
        {
            Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, Visible = false,
            ScrollBars = ScrollBars.Vertical, AccessibleName = Locale.Text("Resoconto della pulizia completa")
        };
        var content = new Panel { Dock = DockStyle.Fill };
        content.Controls.Add(files);
        content.Controls.Add(cleanupReport);
        CleanerTheme.StyleData(files);
        CleanerTheme.StyleData(cleanupReport);
        LayoutPanel.Controls.Add(content, 0, 3);
        if (startOnShown) Shown += async (sender, args) => await OnOpenedAsync();
        UpdateButtons();
    }

    private async Task OnOpenedAsync()
    {
        if (root == null)
        {
            Status.Text = rootError;
            return;
        }
        busy = true;
        UpdateButtons();
        Status.Text = Locale.Text("Pulizia dei temporanei in corso…");
        try { using (Activity.Begin()) await AutomaticTempCleanup.StartOnOpen(); }
        finally { busy = false; }
        if (!IsDisposed) await ScanAsync();
    }

    private void ChangeAutomaticPreference()
    {
        if (updatingPreference || root == null) return;
        bool enable = automatic.Checked;
        try
        {
            AutomaticTempCleanup.SetEnabled(enable);
        }
        catch (Exception error)
        {
            RestoreCheckbox(!enable);
            Status.Text = error.Message;
        }
    }

    private void RestoreCheckbox(bool value)
    {
        updatingPreference = true;
        automatic.Checked = value;
        updatingPreference = false;
    }

    private async Task EmptyAsync()
    {
        if (busy || root == null) return;
        busy = true;
        UpdateButtons();
        Status.Text = Locale.Text("Pulizia completa di %TEMP% in corso…");
        bool completed = false;
        IProgress<string> progress = new Progress<string>(message =>
        {
            if (!completed && !IsDisposed) Status.Text = "%TEMP% · " + message;
        });
        string summary;
        try
        {
            using (Activity.Begin())
            {
                var count = Activity.CreateCounter();
                summary = await Task.Run(() => AutomaticTempCleanup.Run(emptyFolder: true, progress: progress.Report, count: count));
            }
        }
        finally { completed = true; busy = false; }
        if (!IsDisposed) await ScanAsync(summary);
    }

    private async Task CleanAllAsync()
    {
        if (busy) return;
        string closure = "";
#if INFOAZI_SUITE
        var caches = BrowserCleanup.CacheOptions();
        OneClickPreparationWindow.Choices choices;
        busy = true;
        UpdateButtons();
        try
        {
            Status.Text = Locale.Text("Preparazione della pulizia completa…");
            using (Activity.Begin()) choices = await Task.Run(() => OneClickPreparationWindow.FindChoices(caches));
        }
        catch (Exception error)
        {
            if (!IsDisposed) Status.Text = Locale.Text("Pulizia interrotta. ") + error.Message;
            return;
        }
        finally { busy = false; if (!IsDisposed) UpdateButtons(); }
        if (IsDisposed) return;
        MemoryWindow.OpenApp[] selected;
        string downloads;
        if (!OneClickPreparationWindow.TryChoose(this, caches, choices, out selected, out downloads))
        {
            Status.Text = Locale.Text("Pulizia annullata.");
            return;
        }
#else
        string downloads = JunkCleanup.ChooseDownloads(this);
#endif
        await RunCleanupAsync(Locale.Text("Preparazione della pulizia completa…"), async (progress, count) =>
        {
#if INFOAZI_SUITE
            if (selected.Length > 0 || choices.BrowserProcesses.Length > 0)
            {
                progress(Locale.Text("Chiusura delle app e dei browser"));
                closure = await Task.Run(() => OneClickPreparationWindow.CloseSelected(selected.Concat(choices.BrowserProcesses)));
                if (closure.Length > 0) closure += Environment.NewLine + Environment.NewLine;
            }
#endif
            await AutomaticTempCleanup.StartOnOpen();
            return closure + await Task.Run(() => JunkCleanup.Run(downloads, progress, count));
        });
    }

    private async Task RunCleanupAsync(string initialStatus, Func<Action<string>, Action<int, int>, Task<string>> run)
    {
        if (busy) return;
        busy = true;
        files.Hide();
        cleanupReport.Show();
        cleanupReport.Clear();
        UpdateButtons();
        Status.Text = initialStatus;
        IProgress<string> progress = new Progress<string>(message =>
        {
            if (!busy || IsDisposed) return;
            Status.Text = message;
        });
        using (Activity.Begin())
        try
        {
            string summary = await run(progress.Report, Activity.CreateCounter());
            if (IsDisposed) return;
            cleanupReport.Text = summary;
            Status.Text = Locale.Text("Pulizia terminata. Consulta il risultato per ogni cartella.");
        }
        catch (Exception error) { if (!IsDisposed) Status.Text = Locale.Text("Pulizia interrotta. ") + error.Message; }
        finally { busy = false; if (!IsDisposed) UpdateButtons(); }
    }

    private async Task ScanAsync(string completion = null)
    {
        if (busy) return;
        cleanupReport.Hide();
        files.Show();
        busy = true;
        UpdateButtons();
        Status.Text = Locale.Text("Analisi dei file temporanei…");
        files.Items.Clear();
        using (Activity.Begin())
        try
        {
            List<TempCandidate> candidates = await Task.Run(() => TempCleanup.Find(root, DateTime.UtcNow));
            files.BeginUpdate();
            try
            {
                foreach (TempCandidate file in candidates)
                {
                    var item = new ListViewItem(file.Path.Substring(root.Length + 1)) { Tag = file, ToolTipText = file.Path };
                    item.SubItems.Add(FormatBytes(file.Length));
                    item.SubItems.Add(file.ModifiedUtc.ToLocalTime().ToString("g"));
                    files.Items.Add(item);
                }
            }
            finally { files.EndUpdate(); }
            Status.Text = completion ?? string.Format(Locale.Text("{0} file trovati · {1} totali"), candidates.Count,
                FormatBytes(candidates.Sum(file => file.Length)));
        }
        catch (Exception error) { Status.Text = completion ?? error.Message; }
        finally { busy = false; UpdateButtons(); }
    }

    private async Task DeleteAsync()
    {
        if (busy) return;
        List<ListViewItem> selected = files.CheckedItems.Cast<ListViewItem>().ToList();
        if (selected.Count == 0) return;
        if (MessageBox.Show(this,
            string.Format(Locale.Text("Eliminare definitivamente {0} file temporanei selezionati?"), selected.Count),
            Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            return;

        busy = true;
        UpdateButtons();
        Status.Text = string.Format(Locale.Text("Verifica ed eliminazione di {0} file selezionati…"), selected.Count);
        using (Activity.Begin())
        try
        {
            List<TempCandidate> input = selected.Select(row => (TempCandidate)row.Tag).ToList();
            var progress = new Progress<int>(count => { if (busy) Activity.Report(count, input.Count); });
            Activity.Report(0, input.Count);
            List<TempCandidate> removed = await Task.Run(() =>
            {
                var deleted = new List<TempCandidate>();
                for (int i = 0; i < input.Count; i++)
                {
                    if (TempCleanup.Delete(root, input[i], DateTime.UtcNow)) deleted.Add(input[i]);
                    if ((i + 1) % 25 == 0 || i + 1 == input.Count) ((IProgress<int>)progress).Report(i + 1);
                }
                return deleted;
            });
            if (IsDisposed) return;
            var removedSet = new HashSet<TempCandidate>(removed);
            foreach (ListViewItem row in selected)
                if (removedSet.Contains((TempCandidate)row.Tag))
                    files.Items.Remove(row);
            Status.Text = string.Format(Locale.Text("{0} eliminati · {1} rimossi · {2} saltati o cambiati"),
                removed.Count, FormatBytes(removed.Sum(file => file.Length)), selected.Count - removed.Count);
        }
        finally { busy = false; if (!IsDisposed) UpdateButtons(); }
    }

    private void UpdateButtons()
    {
        empty.Enabled = scan.Enabled = !busy && root != null;
        cleanAll.Enabled = cleanDeveloperApps.Enabled = !busy;
        automatic.Enabled = !busy && root != null;
        select.Enabled = !busy && files != null && !cleanupReport.Visible && files.Items.Count > 0;
        delete.Enabled = !busy && files != null && !cleanupReport.Visible && files.CheckedItems.Count > 0;
        if (files != null) files.Enabled = !busy;
        UseWaitCursor = busy;
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (busy && e.CloseReason == CloseReason.UserClosing) e.Cancel = true;
        base.OnFormClosing(e);
    }
}
