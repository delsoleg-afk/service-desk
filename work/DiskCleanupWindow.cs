// SPDX-License-Identifier: MPL-2.0

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

internal sealed class DiskCleanupWindow : WindowsToolWindow
{
    internal const string ToolTitle = "Libera spazio sul disco";
    private const string Delivery = "Cache di Ottimizzazione recapito";
    private readonly ListView choices;
    private readonly TextBox report;
    private readonly Label diskSpace;
    private readonly Button inspect, clean;
    private bool busy;
    private sealed class Option
    {
        internal readonly JunkCleanup.Target Target;
        internal readonly long Bytes;
        internal readonly int Files;
        internal Option(JunkCleanup.Target target, long bytes, int files)
        {
            Target = target; Bytes = bytes; Files = files;
        }
    }

    internal DiskCleanupWindow() : base(ToolTitle, Locale.Text("Analizza la cache di Windows, i temporanei e i rapporti di errore. Scegli cosa rimuovere e controlla lo spazio prima e dopo."))
    {
        ClientSize = new Size(1080, 680);
        MinimumSize = new Size(750, 515);
        inspect = AddButton(Locale.Text("Analizza spazio"), async (sender, args) => await InspectAsync(), true);
        AddButton(Locale.Text("Gestisci %TEMP%"), (sender, args) =>
        {
            using (var temp = new PuliziaWindow())
            {
                temp.StartPosition = FormStartPosition.CenterParent;
                temp.ShowInTaskbar = false;
                temp.ShowDialog(this);
            }
        });
        clean = AddFooterButton(Locale.Text("Libera spazio selezionato"), async (sender, args) => await CleanAsync(), true);
        diskSpace = new Label { Dock = DockStyle.Fill, AutoSize = true, Font = CleanerTheme.Semibold, Margin = new Padding(0, 5, 0, 12) };
        choices = new ListView
        {
            Dock = DockStyle.Fill, View = View.Details, CheckBoxes = true, FullRowSelect = true, ShowItemToolTips = true,
            AccessibleName = Locale.Text("Categorie di pulizia del disco")
        };
        choices.Columns.Add(Locale.Text("Categoria"), 405);
        choices.Columns.Add(Locale.Text("File"), 80, HorizontalAlignment.Right);
        choices.Columns.Add(Locale.Text("Stima"), 120, HorizontalAlignment.Right);
        choices.Resize += (sender, args) =>
            choices.Columns[0].Width = Math.Max(210, choices.ClientSize.Width - choices.Columns[1].Width -
                choices.Columns[2].Width - SystemInformation.VerticalScrollBarWidth - 6);
        choices.ItemChecked += (sender, args) => UpdateButtons();
        report = new TextBox
        {
            Dock = DockStyle.Fill, ReadOnly = true, Multiline = true, ScrollBars = ScrollBars.Vertical,
            AccessibleName = Locale.Text("Resoconto della pulizia del disco")
        };
        CleanerTheme.StyleData(choices);
        CleanerTheme.StyleData(report);
        var content = new TableLayoutPanel { ColumnCount = 1, RowCount = 3, Dock = DockStyle.Fill };
        content.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        content.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        content.RowStyles.Add(new RowStyle(SizeType.Percent, 62));
        content.RowStyles.Add(new RowStyle(SizeType.Percent, 38));
        content.Controls.Add(diskSpace, 0, 0);
        content.Controls.Add(choices, 0, 1);
        content.Controls.Add(report, 0, 2);
        LayoutPanel.Controls.Add(content, 0, 3);
        UpdateButtons();
        Shown += async (sender, args) =>
        {
            ReadFreeSpace();
            await InspectAsync();
        };
    }

    private void ReadFreeSpace()
    {
        try
        {
            var drive = new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory));
            diskSpace.Text = string.Format(Locale.Text("{0} · {1} liberi su {2}"), drive.Name,
                FormatBytes(drive.AvailableFreeSpace), FormatBytes(drive.TotalSize));
        }
        catch (IOException) { diskSpace.Text = Locale.Text("Spazio del disco di sistema non disponibile."); }
    }

    private async Task InspectAsync()
    {
        await RunAsync(Locale.Text("Stima dello spazio recuperabile…"), async progress =>
        {
            choices.Items.Clear();
            var notes = new List<string>();
            var found = await Task.Run(() =>
            {
                string downloads = JunkCleanup.DownloadsPath();
                var items = new List<Option>();
                foreach (var target in JunkCleanup.Targets())
                {
                    if (!JunkCleanup.CanScan(target, downloads)) continue;
                    progress.Report(DeveloperAppCleanup.Label(target.Name));
                    try
                    {
                        var files = TempCleanup.FindBefore(target.Folder, target.Cutoff, target.Cutoff == DateTime.MaxValue,
                            target.IncludeFile);
                        if (files.Count > 0) items.Add(new Option(target, files.Sum(file => file.Length), files.Count));
                    }
                    catch (IOException) { notes.Add(Locale.Text(target.Name) + " · " + Locale.Text("Cartella assente o non accessibile.")); }
                    catch (UnauthorizedAccessException) { notes.Add(Locale.Text(target.Name) + " · " + Locale.Text("Cartella assente o non accessibile.")); }
                }
                return items;
            });
            var delivery = await DeliveryCache(false);
            if (IsDisposed) return;
            if (delivery.Item1.HasValue && delivery.Item1.Value > 0)
                found.Add(new Option(null, delivery.Item1.Value, -1));
            else if (delivery.Item2 != null) notes.Add(Locale.Text(Delivery) + " · " + delivery.Item2);
            foreach (var option in found)
            {
                string name = option.Target == null ? Locale.Text(Delivery) : DeveloperAppCleanup.Label(option.Target.Name);
                var row = new ListViewItem(name) { Tag = option, ToolTipText = option.Target == null ? name : option.Target.Folder };
                row.SubItems.Add(option.Files < 0 ? "—" : option.Files.ToString());
                row.SubItems.Add(FormatBytes(option.Bytes));
                choices.Items.Add(row);
            }
            report.Text = string.Join(Environment.NewLine, notes);
            Status.Text = string.Format(Locale.Text("Stima complessiva: {0}. Seleziona le categorie da pulire."), FormatBytes(found.Sum(option => option.Bytes)));
        });
    }

    private async Task CleanAsync()
    {
        var selected = choices.CheckedItems.Cast<ListViewItem>().Select(row => (Option)row.Tag).ToArray();
        if (selected.Length == 0 || MessageBox.Show(this, Locale.Text("Pulire le categorie selezionate?"),
            Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        await RunAsync(Locale.Text("Pulizia del disco in corso…"), async progress =>
        {
            var targets = selected.Where(option => option.Target != null).Select(option => option.Target).ToArray();
            var count = Activity.CreateCounter();
            string text = await Task.Run(() => JunkCleanup.CleanTargets(targets, progress.Report, count: count));
            Activity.Report(0, 0);
            if (selected.Any(option => option.Target == null))
            {
                progress.Report(Locale.Text(Delivery));
                var before = await DeliveryCache(false);
                var after = before.Item1.HasValue ? await DeliveryCache(true) : before;
                text += Environment.NewLine + Environment.NewLine + Locale.Text(Delivery) + Environment.NewLine +
                    (after.Item1.HasValue ? string.Format(Locale.Text("Cache Windows prima: {0} · dopo: {1}."),
                        FormatBytes(before.Item1.Value), FormatBytes(after.Item1.Value)) : after.Item2);
            }
            if (IsDisposed) return;
            choices.Items.Clear();
            report.Text = text.Trim();
            ReadFreeSpace();
            Status.Text = Locale.Text("Pulizia del disco terminata. Consulta il resoconto.");
        });
    }

    private static async Task<Tuple<long?, string>> DeliveryCache(bool clean)
    {
        try
        {
            var result = await PowerPlanCommand.RunEmbeddedAsync("Pulizia-Cache-Windows.ps1", clean ? "-Clean" : "");
            long bytes;
            if (result.ExitCode == 0 && long.TryParse(result.Output, NumberStyles.Integer, CultureInfo.InvariantCulture, out bytes) && bytes >= 0)
                return Tuple.Create<long?, string>(bytes, null);
            return Tuple.Create<long?, string>(null, Locale.Text("Funzione non disponibile su questo PC. ") + result.Output);
        }
        catch (Exception ex) { return Tuple.Create<long?, string>(null, ex.Message); }
    }

    private async Task RunAsync(string status, Func<IProgress<string>, Task> action)
    {
        if (busy) return;
        busy = true;
        UpdateButtons();
        Status.Text = status;
        IProgress<string> progress = new Progress<string>(value => { if (busy && !IsDisposed) Status.Text = value; });
        try { using (Activity.Begin()) await action(progress); }
        catch (Exception ex) { if (!IsDisposed) Status.Text = ex.Message; }
        finally { busy = false; if (!IsDisposed) UpdateButtons(); }
    }

    private void UpdateButtons()
    {
        inspect.Enabled = choices.Enabled = !busy;
        clean.Enabled = !busy && choices.CheckedItems.Count > 0;
    }
}
