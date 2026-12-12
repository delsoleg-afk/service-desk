// SPDX-License-Identifier: MPL-2.0

using System;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

internal sealed class DeepCleanupWindow : WindowsToolWindow
{
    internal const string ToolTitle = "Pulizia approfondita";
    private readonly ListView candidates;
    private readonly TextBox report;
    private readonly Button inspect, remove, defender;
    private bool busy;

    internal DeepCleanupWindow() : base(ToolTitle, Locale.Text(
        "Funzione facoltativa. Esamina i residui da rimuovere oppure esegui una scansione antivirus completa con Microsoft Defender."))
    {
        ClientSize = new Size(1080, 680);
        inspect = AddButton(Locale.Text("Analizza residui obsoleti"), async (sender, args) => await InspectAsync(), true);
        defender = AddButton(Locale.Text("Scansione completa Defender"), async (sender, args) => await ScanAsync());
        AddButton(Locale.Text("Apri Sicurezza di Windows"), (sender, args) => OpenSecurity());
        remove = AddFooterButton(Locale.Text("Elimina i file selezionati"), async (sender, args) => await RemoveAsync(), true);

        candidates = new ListView
        {
            Dock = DockStyle.Fill, View = View.Details, CheckBoxes = true, FullRowSelect = true, ShowItemToolTips = true,
            AccessibleName = Locale.Text("File obsoleti da verificare")
        };
        candidates.Columns.Add(Locale.Text("Categoria"), 226);
        candidates.Columns.Add(Locale.Text("Percorso"), 590);
        candidates.Columns.Add(Locale.Text("Dimensione"), 102, HorizontalAlignment.Right);
        candidates.Resize += (sender, args) => candidates.Columns[1].Width = Math.Max(230,
            candidates.ClientSize.Width - candidates.Columns[0].Width - candidates.Columns[2].Width - SystemInformation.VerticalScrollBarWidth - 6);
        candidates.ItemChecked += (sender, args) => UpdateActions();
        report = new TextBox
        {
            Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical,
            AccessibleName = Locale.Text("Resoconto della pulizia approfondita")
        };
        var content = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2 };
        content.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        content.RowStyles.Add(new RowStyle(SizeType.Percent, 70));
        content.RowStyles.Add(new RowStyle(SizeType.Percent, 30));
        content.Controls.Add(candidates, 0, 0);
        content.Controls.Add(report, 0, 1);
        CleanerTheme.StyleData(candidates);
        CleanerTheme.StyleData(report);
        LayoutPanel.Controls.Add(content, 0, 3);
        UpdateActions();
    }

    private async Task InspectAsync()
    {
        candidates.Items.Clear();
        await RunAsync(Locale.Text("Analisi dei residui in corso…"), async progress =>
        {
            DeepCleanup.Preview snapshot = await Task.Run(() => DeepCleanup.Inspect(DeepCleanup.Targets(DateTime.UtcNow),
                JunkCleanup.DownloadsPath(), progress.Report));
            if (IsDisposed) return;
            candidates.BeginUpdate();
            try
            {
                foreach (DeepCleanup.Item entry in snapshot.Files)
                {
                    var row = new ListViewItem(Locale.Text(entry.Target.Name)) { Tag = entry, ToolTipText = entry.File.Path };
                    row.SubItems.Add(entry.File.Path);
                    row.SubItems.Add(FormatBytes(entry.File.Length));
                    candidates.Items.Add(row);
                }
            }
            finally { candidates.EndUpdate(); }
            report.Text = string.Format(Locale.Text("{0} file in anteprima su {1} idonei · {2} nella lista. Seleziona i file da rimuovere."),
                snapshot.Files.Count, snapshot.Total, FormatBytes(snapshot.Files.Sum(entry => entry.File.Length)));
            if (snapshot.Unavailable > 0)
                report.AppendText(Environment.NewLine + string.Format(Locale.Text("Cartelle non accessibili: {0}."), snapshot.Unavailable));
        });
    }

    private async Task RemoveAsync()
    {
        if (busy) return;
        var files = candidates.CheckedItems.Cast<ListViewItem>().Select(row => (DeepCleanup.Item)row.Tag).ToList();
        if (files.Count == 0) return;
        string message = string.Format(Locale.Text("Eliminare definitivamente i {0} file selezionati ({1})?"),
            files.Count, FormatBytes(files.Sum(entry => entry.File.Length)));
        if (MessageBox.Show(this, message, Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            return;
        await RunAsync(Locale.Text("Rimozione dei file selezionati…"), async progress =>
        {
            Action<int, int> counts = Activity.CreateCounter();
            TempPurgeResult result = await Task.Run(() => DeepCleanup.Remove(files, JunkCleanup.DownloadsPath(), counts));
            if (IsDisposed) return;
            candidates.Items.Clear();
            report.Text = string.Format(Locale.Text("{0} file rimossi · {1} liberati · {2} saltati perché in uso, protetti o cambiati."),
                result.Files, FormatBytes(result.Bytes), result.Skipped);
        });
    }

    private async Task ScanAsync()
    {
        if (busy) return;
        if (MessageBox.Show(this, Locale.Text("Aggiornare le definizioni e avviare la scansione completa? La scansione può durare a lungo. Microsoft Defender gestisce le minacce con le impostazioni di protezione correnti."),
            Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        await RunAsync(Locale.Text("Verifica dello stato di Microsoft Defender…"), async progress =>
        {
            string result = await DefenderFullScan.RunAsync(progress);
            if (!IsDisposed) report.Text = result;
        });
    }

    private void OpenSecurity()
    {
        try
        {
            using (System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("windowsdefender://threat") { UseShellExecute = true })) { }
        }
        catch (System.ComponentModel.Win32Exception)
        {
            MessageBox.Show(this, Locale.Text("Apri Sicurezza di Windows dal menu Start e scegli Protezione da virus e minacce."), Text);
        }
    }

    private async Task RunAsync(string text, Func<IProgress<string>, Task> operation)
    {
        if (busy) return;
        busy = true;
        UpdateActions();
        Status.Text = text;
        var progress = new Progress<string>(phase => { if (busy && !IsDisposed) Status.Text = phase; });
        using (Activity.Begin())
        {
            try { await operation(progress); }
            catch (Exception error)
            {
                if (!IsDisposed) report.Text = Locale.Text("Operazione non completata.") + Environment.NewLine + error.Message;
            }
        }
        if (IsDisposed) return;
        busy = false;
        Status.Text = "";
        UpdateActions();
    }

    private void UpdateActions()
    {
        inspect.Enabled = defender.Enabled = candidates.Enabled = !busy;
        remove.Enabled = !busy && candidates.CheckedItems.Count > 0;
    }
}
