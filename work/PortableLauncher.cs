// SPDX-License-Identifier: MPL-2.0

using System;
using System.Drawing;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows.Forms;

#if !INFOAZI_SUITE
[assembly: AssemblyTitle("Risparmio Batteria Portatile")]
[assembly: AssemblyDescription("Configura e ripristina il profilo energetico del notebook Windows.")]
[assembly: AssemblyProduct("Risparmio Batteria Portatile")]
[assembly: AssemblyVersion("2.0.2.0")]
[assembly: AssemblyFileVersion("2.0.2.0")]

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        if (!AdminStartup.CanRun()) return;
        using (var form = new PowerPlanWindow())
            Application.Run(form);
    }
}
#endif

internal sealed class PowerPlanWindow : Form
{
    internal const string EverydayProfileName = "Wi-Fi al massimo · Risparmio";
    internal const string AdaptiveProfileName = "Adattivo · Ethernet e Wi-Fi";
    private readonly Button preview;
    private readonly Button apply;
    private readonly Button restore;
    private readonly TextBox output;
    private readonly ComboBox profile;
    private readonly Label status;
    private readonly OperationProgressBar activity;
    private readonly Label battery;
    private readonly Label profileDescription;
    private readonly bool desktop;
    private bool busy;
    private static readonly Tuple<PowerPlanPreset, string, string>[] AdditionalProfiles =
    {
        Tuple.Create(PowerPlanPreset.Ufficio, "Ufficio",
            "Per documenti, browser e videochiamate. Buona reattività con consumi moderati."),
        Tuple.Create(PowerPlanPreset.Gaming, "Gaming",
            "Priorità alle prestazioni con l’alimentatore collegato. A batteria limita i consumi."),
        Tuple.Create(PowerPlanPreset.Lettura, "Lettura",
            "Consuma meno con carichi leggeri e lascia più tempo per leggere prima di spegnere lo schermo."),
        Tuple.Create(PowerPlanPreset.MassimoRisparmio, "Massimo risparmio",
            "Limita CPU, boost e luminosità. A batteria imposta il risparmio di Windows al 100%.")
    };

    internal PowerPlanWindow()
    {
        var charge = SystemInformation.PowerStatus.BatteryChargeStatus;
        desktop = charge != BatteryChargeStatus.Unknown && (charge & BatteryChargeStatus.NoSystemBattery) != 0;
        Text = Locale.Text("Profili energetici");
        CleanerTheme.Apply(this);
        AutoScaleMode = AutoScaleMode.Font;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(905, 565);
        MinimumSize = new Size(680, 450);

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(23, 21, 23, 16),
            ColumnCount = 1,
            RowCount = 10
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        Controls.Add(layout);
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        layout.Controls.Add(InfoAziBrand.Heading(Text), 0, 0);

        var description = new Label
        {
            Text = Locale.Text("Scegli un profilo e confronta i valori con il piano Windows attivo."),
            AutoSize = true,
            ForeColor = CleanerTheme.Muted,
            Margin = new Padding(0, 7, 0, 9)
        };
        layout.Controls.Add(description, 0, 1);

        battery = new Label { AutoSize = true, ForeColor = CleanerTheme.Muted, Margin = new Padding(0, 0, 0, 13) };
        layout.Controls.Add(battery, 0, 2);

        var selection = new FlowLayoutPanel
        {
            AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = new Padding(0, 0, 0, 10)
        };
        selection.Controls.Add(new Label { Text = Locale.Text("Profilo"), AutoSize = true, Margin = new Padding(0, 6, 10, 0) });
        profile = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList, Width = 310, AccessibleName = Locale.Text("Profilo energetico"),
            Margin = new Padding(0)
        };
        profile.Items.Add(Locale.Text(EverydayProfileName));
        profile.Items.Add(Locale.Text("Prestazioni massime"));
        foreach (var option in AdditionalProfiles) profile.Items.Add(Locale.Text(option.Item2));
#if INFOAZI_SUITE
        profile.Items.Add(Locale.Text(AdaptiveProfileName));
        profile.SelectedIndex = profile.Items.Count - 1;
#else
        profile.SelectedIndex = 0;
#endif
        CleanerTheme.StyleData(profile);
        selection.Controls.Add(profile);
        layout.Controls.Add(selection, 0, 3);

        profileDescription = new Label
        {
            AutoSize = true, ForeColor = CleanerTheme.Muted, Margin = new Padding(0, 0, 0, 9)
        };
        layout.Controls.Add(profileDescription, 0, 4);
        layout.SizeChanged += (sender, args) =>
            profileDescription.MaximumSize = description.MaximumSize = new Size(
                Math.Max(100, layout.ClientSize.Width - layout.Padding.Horizontal), 0);
        UpdateProfileDescription();
        var buttons = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Margin = new Padding(0, 0, 0, 10),
            WrapContents = false
        };
        apply = MakeButton(Locale.Text("&Applica profilo"), true);
        preview = MakeButton(Locale.Text("A&nteprima"), false);
        restore = MakeButton(Locale.Text("&Ripristina"), false);
        buttons.Controls.AddRange(new Control[] { apply, preview, restore });
        layout.Controls.Add(buttons, 0, 5);

        output = new TextBox
        {
            AccessibleName = Locale.Text("Impostazioni ed esito"),
            Dock = DockStyle.Fill,
            Margin = new Padding(0),
            ReadOnly = true,
            Multiline = true,
            ScrollBars = ScrollBars.Both,
            Font = new Font("Consolas", 10F),
            WordWrap = false,
            BackColor = CleanerTheme.Paper,
            ForeColor = CleanerTheme.PaperText,
            BorderStyle = BorderStyle.FixedSingle
        };
        layout.Controls.Add(output, 0, 6);

        status = new Label
        {
            AutoSize = true,
            Margin = new Padding(0, 10, 0, 0)
        };
        layout.Controls.Add(status, 0, 7);
        activity = new OperationProgressBar();
        layout.Controls.Add(activity, 0, 8);
        layout.Controls.Add(InfoAziBrand.Credits(), 0, 9);

        Shown += async (sender, args) => await ExecuteAsync(PowerPlanAction.Anteprima);
        profile.SelectedIndexChanged += async (sender, args) =>
        {
            UpdateProfileDescription();
            await ExecuteAsync(PowerPlanAction.Anteprima);
        };
        preview.Click += async (sender, args) => await ExecuteAsync(PowerPlanAction.Anteprima);
        apply.Click += async (sender, args) => await ExecuteAsync(PowerPlanAction.Applica);
        restore.Click += async (sender, args) => await ExecuteAsync(PowerPlanAction.Ripristina);
    }

    private void UpdateProfileDescription()
    {
        int index = profile.SelectedIndex;
        if (index >= AdditionalProfiles.Length + 2)
        {
            profileDescription.Text = Locale.Text("Regola il processore in base a corrente, batteria e carico. Service Desk gestisce la priorità Ethernet con ogni profilo.");
            return;
        }
        string description = index >= 2 ? AdditionalProfiles[index - 2].Item3 : index == 1
            ? "Priorità alle prestazioni quando il PC è collegato alla corrente."
            : "Riduce i consumi di CPU e grafica. Mantiene il Wi-Fi alle massime prestazioni anche a batteria, se supportato da Windows.";
        profileDescription.Text = Locale.Text(description);
        if (index > 0) profileDescription.Text += " " + Locale.Text("Il Wi-Fi mantiene le prestazioni massime dove supportato.");
    }

    private Button MakeButton(string label, bool primary)
    {
        return new CleanerButton(label, primary)
        {
            MinimumSize = new Size(120, 34),
            Margin = new Padding(0, 0, 7, 0)
        };
    }

    private async Task ExecuteAsync(PowerPlanAction action)
    {
        if (busy)
            return;

        SetBusy(true);
        status.Text = action == PowerPlanAction.Anteprima ? Locale.Text("Lettura delle impostazioni…") : Locale.Text("Aggiornamento del profilo…");
        output.Clear();
        try
        {
            int index = profile.SelectedIndex;
            bool adaptive = index >= AdditionalProfiles.Length + 2;
            PowerPlanResult result = await PowerPlanCommand.RunAsync(action, desktop,
                maximumPerformance: index == 1,
                preset: adaptive ? PowerPlanPreset.Adattivo : index >= 2 ? AdditionalProfiles[index - 2].Item1 : PowerPlanPreset.Predefinito);
            output.Text = Locale.Report(result.Output);
            bool accessDenied = result.Output.IndexOf("autorizzazioni", StringComparison.OrdinalIgnoreCase) >= 0 ||
                result.Output.IndexOf("accesso negato", StringComparison.OrdinalIgnoreCase) >= 0 ||
                result.Output.IndexOf("access is denied", StringComparison.OrdinalIgnoreCase) >= 0;
            if (result.ExitCode == 0 && !accessDenied)
            {
                status.Text = action == PowerPlanAction.Anteprima ? Locale.Text("Valori letti dal piano attivo di questo PC.") : Locale.Text("Operazione completata.");
#if INFOAZI_SUITE
                await UpdateAdaptiveMode(action, adaptive);
#endif
            }
            else
            {
                status.Text = result.ExitCode == 0 ? Locale.Text("Operazione completata con limitazioni.") :
                    Locale.Text("Operazione non riuscita. Controlla il messaggio qui sopra.");
                if (accessDenied)
                {
                    output.AppendText(Environment.NewLine + Environment.NewLine +
                        Locale.Text("Se Windows richiede permessi aggiuntivi, riapri l’eseguibile con “Esegui come amministratore”."));
                }
            }
        }
        catch (Exception error)
        {
            status.Text = Locale.Text("Impossibile eseguire l’operazione.");
            output.Text = error.Message;
        }
        finally
        {
            SetBusy(false);
        }
    }

#if INFOAZI_SUITE
    private async Task UpdateAdaptiveMode(PowerPlanAction action, bool adaptive)
    {
        if (action == PowerPlanAction.Anteprima && !adaptive) return;
        if (action == PowerPlanAction.Applica && !adaptive && !AdaptivePower.Configured) return;
        if (action != PowerPlanAction.Anteprima)
        {
            bool enable = action == PowerPlanAction.Applica && adaptive;
            AdaptivePower.Remember(enable);
            if (enable)
            {
                string worker = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, BackupEngine.Worker);
                if (System.IO.File.Exists(worker))
                    using (var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(worker, ServiceDeskTray.WorkerArgument)
                        { UseShellExecute = false, CreateNoWindow = true })) { }
            }
        }
        var result = await PowerPlanCommand.RunEmbeddedAsync("Priorita-Rete-ServiceDesk.ps1", "-Azione Stato" + (Locale.English ? " -English" : ""));
        if (!IsDisposed && result.Output.Length > 0) output.AppendText(Environment.NewLine + Environment.NewLine + result.Output);
        if (!IsDisposed && result.ExitCode != 0) status.Text = Locale.Text("Operazione completata con limitazioni.");
    }
#endif

    private void SetBusy(bool value)
    {
        busy = value;
        activity.SetActive(value);
        UseWaitCursor = value;
        preview.Enabled = !value;
        profile.Enabled = !value;
        UpdateBatteryStatus();
        apply.Enabled = !value;
        restore.Enabled = !value;
    }

    private void UpdateBatteryStatus()
    {
        PowerStatus power = SystemInformation.PowerStatus;
        if (desktop)
        {
            battery.Text = Locale.Text("PC desktop · alimentazione di rete");
            return;
        }

        float charge = power.BatteryLifePercent;
        string percentage = charge >= 0 && charge <= 1 ? Math.Round(charge * 100) + "%" : Locale.Text("carica non disponibile");
        string source = power.PowerLineStatus == PowerLineStatus.Online ? Locale.Text("alimentatore collegato") :
            power.PowerLineStatus == PowerLineStatus.Offline ? Locale.Text("alimentazione a batteria") : Locale.Text("alimentazione non rilevata");
        battery.Text = Locale.Text("Batteria ") + percentage + " · " + source;
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (busy && e.CloseReason == CloseReason.UserClosing)
            e.Cancel = true;

        base.OnFormClosing(e);
    }
}
