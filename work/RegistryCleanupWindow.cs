// SPDX-License-Identifier: MPL-2.0

using System;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

internal sealed class RegistryCleanupWindow : WindowsToolWindow
{
    internal const string ToolTitle = "Pulizia del registro";
    private readonly ListView candidates, backups;
    private readonly Button scan, clean, restore;
    private readonly CheckBox automatic;
    private readonly TabControl tabs;
    private bool busy, savingPreference;

    internal RegistryCleanupWindow(Task<string> startup) : base(ToolTitle,
        Locale.Text("Controlla le voci di avvio dell’utente che puntano a programmi mancanti. Ogni rimozione ha una copia di ripristino."))
    {
        ClientSize = new Size(1080, 680);
        scan = AddButton(Locale.Text("Cerca voci orfane"), async (sender, args) => await RunAsync(null));
        automatic = new CheckBox
        {
            Text = Locale.Text("Pulisci automaticamente le voci ancora orfane dopo 7 giorni"),
            AutoSize = true, Margin = new Padding(5, 10, 0, 7), Checked = RegistryStartupCleanup.Automatic
        };
        automatic.CheckedChanged += (sender, args) =>
        {
            if (savingPreference) return;
            try { RegistryStartupCleanup.Automatic = automatic.Checked; }
            catch (Exception ex)
            {
                savingPreference = true;
                automatic.Checked = !automatic.Checked;
                savingPreference = false;
                Status.Text = ex.Message;
            }
        };
        Commands.Controls.Add(automatic);
        clean = AddFooterButton(Locale.Text("Rimuovi voci selezionate"), async (sender, args) => await CleanAsync(), true);
        restore = AddFooterButton(Locale.Text("Ripristina voce"), async (sender, args) => await RestoreAsync());

        candidates = MakeList(true);
        backups = MakeList(false);
        tabs = new TabControl { Dock = DockStyle.Fill };
        AddPage(Locale.Text("Voci orfane"), candidates);
        AddPage(Locale.Text("Copie di ripristino"), backups);
        LayoutPanel.Controls.Add(tabs, 0, 3);
        tabs.SelectedIndexChanged += (sender, args) => UpdateActions();
        candidates.ItemChecked += (sender, args) => UpdateActions();
        backups.SelectedIndexChanged += (sender, args) => UpdateActions();
        UpdateActions();
        Shown += async (sender, args) => await RunAsync(startup == null ? null :
            new Func<string>(() => startup.GetAwaiter().GetResult()));
    }

    private static ListView MakeList(bool checkBoxes)
    {
        var list = new ListView
        {
            Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, MultiSelect = false,
            CheckBoxes = checkBoxes, ShowItemToolTips = true, HideSelection = false
        };
        list.Columns.Add(Locale.Text("Voce di avvio"), 175);
        if (!checkBoxes) list.Columns.Add(Locale.Text("Data della copia"), 160);
        list.Columns.Add(Locale.Text("Comando registrato"), 410);
        list.Resize += (sender, args) =>
        {
            int fixedWidth = list.Columns.Cast<ColumnHeader>().Take(list.Columns.Count - 1).Sum(column => column.Width);
            list.Columns[list.Columns.Count - 1].Width = Math.Max(200, list.ClientSize.Width - fixedWidth - 22);
        };
        CleanerTheme.StyleData(list);
        return list;
    }

    private void AddPage(string caption, Control content)
    {
        var page = new TabPage(caption) { BackColor = CleanerTheme.Window, Padding = new Padding(9) };
        page.Controls.Add(content);
        tabs.TabPages.Add(page);
    }

    private Task CleanAsync()
    {
        var chosen = candidates.CheckedItems.Cast<ListViewItem>().Select(row => (RegistryStartupCleanup.Entry)row.Tag).ToArray();
        if (chosen.Length == 0 || MessageBox.Show(this, Locale.Text("Salvare una copia e rimuovere le voci selezionate?"),
            Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            return Task.FromResult(false);
        return RunAsync(() => RegistryStartupCleanup.Clean(chosen));
    }

    private Task RestoreAsync()
    {
        if (backups.SelectedItems.Count != 1) return Task.FromResult(false);
        var entry = (RegistryStartupCleanup.Entry)backups.SelectedItems[0].Tag;
        return RunAsync(() => RegistryStartupCleanup.Restore(entry));
    }

    private async Task RunAsync(Func<string> operation)
    {
        busy = true;
        UpdateActions();
        Status.Text = Locale.Text("Controllo delle voci di avvio…");
        using (Activity.Begin())
        try
        {
            var output = await Task.Run(() =>
            {
                string message = operation == null ? null : operation();
                return Tuple.Create(message, RegistryStartupCleanup.Candidates(), RegistryStartupCleanup.Backups());
            });
            if (IsDisposed) return;
            Fill(candidates, output.Item2);
            Fill(backups, output.Item3);
            Status.Text = output.Item1 ?? string.Format(Locale.Text("Voci orfane rilevate: {0} · Copie di ripristino: {1}"),
                output.Item2.Length, output.Item3.Length);
        }
        catch (Exception ex) { if (!IsDisposed) Status.Text = ex.Message; }
        finally
        {
            busy = false;
            if (!IsDisposed) UpdateActions();
        }
    }

    private static void Fill(ListView list, RegistryStartupCleanup.Entry[] entries)
    {
        list.BeginUpdate();
        try
        {
            list.Items.Clear();
            foreach (var entry in entries)
            {
                var row = new ListViewItem(entry.Name) { Tag = entry, ToolTipText = entry.Value };
                if (entry.Backup != null) row.SubItems.Add(entry.SavedUtc.ToLocalTime().ToString("g"));
                row.SubItems.Add(entry.Value);
                list.Items.Add(row);
            }
        }
        finally { list.EndUpdate(); }
    }

    private void UpdateActions()
    {
        scan.Enabled = automatic.Enabled = !busy;
        clean.Enabled = !busy && tabs.SelectedIndex == 0 && candidates.CheckedItems.Count > 0;
        restore.Enabled = !busy && tabs.SelectedIndex == 1 && backups.SelectedItems.Count == 1;
    }
}
