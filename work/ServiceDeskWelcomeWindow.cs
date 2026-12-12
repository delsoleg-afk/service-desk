// SPDX-License-Identifier: MPL-2.0

using System;
using System.Drawing;
using System.Security;
using System.Windows.Forms;
using Microsoft.Win32;

internal sealed class ServiceDeskWelcomeWindow : WindowsToolWindow
{
    private const string Settings = @"Software\InfoAzi\Cleaner";
    private const string Seen = "WelcomeWizardShown";
    private readonly FlowLayoutPanel backup;
    private readonly FlowLayoutPanel optimization;
    private readonly Button back;
    private readonly Button next;
    private readonly Label stepNumber;

    internal ServiceDeskWelcomeWindow()
        : base("Configurazione guidata", Locale.Text("Proteggi i file importanti e scegli cosa migliorare sul PC."))
    {
        ClientSize = new Size(760, 505);
        MinimumSize = new Size(620, 425);
        stepNumber = new Label { AutoSize = true, ForeColor = CleanerTheme.Muted, Margin = new Padding(3, 0, 0, 6) };
        LayoutPanel.Controls.Add(stepNumber, 0, 2);
        var content = new Panel { Dock = DockStyle.Fill };
        backup = Step("Backup dei tuoi file",
            "Parti da Desktop e Documenti. Aggiungi le cartelle che vuoi proteggere e scegli un disco esterno o una cartella di rete.");
        AddTool(backup, "Configura il backup", CleanerIcon.Shield, true, () => new BackupWindow(),
            "Scegli cosa copiare, dove salvare il backup e quando eseguirlo.");
        optimization = Step("Spazio e autonomia",
            "Controlla lo spazio recuperabile prima di eliminare file. Scegli un profilo energetico adatto a come usi il PC.");
        AddTool(optimization, "Analizza lo spazio", CleanerIcon.Disk, true, () => new DiskCleanupWindow(),
            "Esamina temporanei e cache. Decidi tu cosa rimuovere.");
        AddTool(optimization, "Apri i profili energetici", CleanerIcon.Energy, false, () => new PowerPlanWindow(),
            "Trova un equilibrio tra autonomia e prestazioni.");
        content.Controls.Add(optimization);
        content.Controls.Add(backup);
        LayoutPanel.Controls.Add(content, 0, 3);

        next = AddFooterButton("Avanti", (sender, args) =>
        {
            if (optimization.Visible) Close();
            else ShowStep(true);
        }, true);
        next.Name = "WelcomeNext";
        AcceptButton = next;
        back = AddFooterButton("Indietro", (sender, args) => ShowStep(false));
        back.Name = "WelcomeBack";
        var skip = AddFooterButton("Salta configurazione", (sender, args) => Close());
        skip.DialogResult = DialogResult.Cancel;
        CancelButton = skip;
        ShowStep(false);
    }

    private void ShowStep(bool optimizing)
    {
        backup.Visible = !optimizing;
        optimization.Visible = optimizing;
        back.Visible = optimizing;
        stepNumber.Text = Locale.Text(optimizing ? "Passaggio 2 di 2" : "Passaggio 1 di 2");
        next.Text = Locale.Text(optimizing ? "Fine" : "Avanti");
    }

    private static FlowLayoutPanel Step(string title, string description)
    {
        var panel = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false,
            AutoScroll = true, Padding = new Padding(3)
        };
        panel.Controls.Add(new Label
        {
            Text = Locale.Text(title), AutoSize = true, Font = CleanerTheme.Heading,
            Margin = new Padding(2, 0, 0, 8)
        });
        AddDescription(panel, description, new Padding(2, 0, 0, 15));
        return panel;
    }

    private void AddTool(FlowLayoutPanel panel, string title, CleanerIcon icon, bool primary, Func<Form> create,
        string description)
    {
        var button = new CleanerButton(title, primary, icon) { MinimumSize = new Size(190, 36) };
        button.Click += (sender, args) =>
        {
            using (Form tool = create())
            {
                tool.StartPosition = FormStartPosition.CenterParent;
                tool.ShowInTaskbar = false;
                tool.ShowDialog(this);
            }
        };
        panel.Controls.Add(button);
        AddDescription(panel, description, new Padding(2, 3, 0, 12));
    }

    private static void AddDescription(FlowLayoutPanel panel, string text, Padding margin)
    {
        var label = new Label
        {
            Text = Locale.Text(text), ForeColor = CleanerTheme.Muted, AutoSize = true, Margin = margin
        };
        panel.Controls.Add(label);
        panel.SizeChanged += (sender, args) =>
            label.MaximumSize = new Size(Math.Max(100, panel.ClientSize.Width - CleanerTheme.Scale(30)), 0);
    }

    internal static bool ShouldShowOnOpen()
    {
        try
        {
            using (var settings = Registry.CurrentUser.OpenSubKey(Settings))
                return settings == null || !Equals(settings.GetValue(Seen), 1);
        }
        catch (UnauthorizedAccessException) { return false; }
        catch (SecurityException) { return false; }
    }

    internal static void RememberShown()
    {
        try
        {
            using (var settings = Registry.CurrentUser.CreateSubKey(Settings))
                settings.SetValue(Seen, 1, RegistryValueKind.DWord);
        }
        catch (UnauthorizedAccessException) { }
        catch (SecurityException) { }
    }
}
