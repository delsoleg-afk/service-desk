// SPDX-License-Identifier: MPL-2.0

using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Management;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

internal enum MaintenanceMode { Manutenzione, Controlla, AggiornaDriver, AggiornamentiOneClick, DriverAutomatici }

internal static class WindowsMaintenance
{
    private const string Key = @"SOFTWARE\InfoAzi\Cleaner\Manutenzione";
    private const string Firmware = "FirmwareAutomatico";
    private static readonly object Gate = new object();
    private static Task<string> current;
    private static MaintenanceMode currentMode;
    private static volatile string stage;

    internal static bool FirmwareEnabled()
    {
        using (var settings = Registry.LocalMachine.OpenSubKey(Key))
            return settings != null && Equals(settings.GetValue(Firmware), 1);
    }

    internal static void SetFirmwareEnabled(bool allowed)
    {
        using (var settings = Registry.LocalMachine.CreateSubKey(Key))
            settings.SetValue(Firmware, allowed ? 1 : 0, RegistryValueKind.DWord);
    }

    internal static Task<string> Current
    {
        get { lock (Gate) return current; }
    }

    internal static string DescribeProgress(TimeSpan elapsed)
    {
        string phase = stage ?? Locale.Text("Avvio manutenzione Windows");
        int detailAt = phase.IndexOf(" · ", StringComparison.Ordinal);
        string title = detailAt < 0 ? phase : phase.Substring(0, detailAt);
        string detail = detailAt < 0 ? "" : phase.Substring(detailAt);
        string status = Locale.Text(title) + detail + " · " + elapsed.ToString(@"hh\:mm\:ss");
        if (phase.StartsWith("DISM", StringComparison.OrdinalIgnoreCase))
            return status + Locale.Text(" · Attendi qualche minuto. DISM verifica e può riparare i componenti di Windows.");
        return status + (elapsed.TotalMinutes >= 2 ? Locale.Text(" · In attesa di Windows") : "");
    }

    internal static int ProgressPercentage
    {
        get
        {
            string phase = stage;
            return phase != null && phase.StartsWith("DISM", StringComparison.OrdinalIgnoreCase)
                ? OperationProgressBar.ReadPercentage(phase) : -1;
        }
    }

    internal static Task<string> Start(MaintenanceMode mode)
    {
        lock (Gate)
        {
            if (current == null || current.IsCompleted)
                current = RunAsync(mode);
            else if (currentMode != mode)
                current = RunAfterAsync(current, mode);
            else
                return current;
            currentMode = mode;
            return current;
        }
    }

    private static async Task<string> RunAfterAsync(Task<string> previous, MaintenanceMode mode)
    {
        string earlier = await previous.ConfigureAwait(false);
        string report = await RunAsync(mode).ConfigureAwait(false);
        return earlier + Environment.NewLine + Environment.NewLine + report;
    }

    private static async Task<string> RunAsync(MaintenanceMode mode)
    {
        stage = Locale.Text("Avvio manutenzione Windows");
        try
        {
            var result = await PowerPlanCommand.RunEmbeddedAsync("Manutenzione-Windows.ps1", "-Modo " + mode,
                value => stage = value)
                .ConfigureAwait(false);
            string report = string.IsNullOrWhiteSpace(result.Output)
                ? Locale.Text("Windows ha concluso il controllo (codice ") + result.ExitCode + ")."
                : Locale.Report(result.Output);
            if (mode == MaintenanceMode.Manutenzione || mode == MaintenanceMode.AggiornamentiOneClick)
            {
                string networkTitle = Locale.Text(NetworkPerformanceWindow.Title);
                stage = networkTitle;
                string network = await NetworkPerformance.RunAsync(NetworkPerformanceMode.Applica, value => stage = value)
                    .ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(network))
                    report += Environment.NewLine + Environment.NewLine + networkTitle + Environment.NewLine + network;
            }
            return report;
        }
        catch (Exception ex)
        {
            return Locale.Text("Manutenzione Windows non disponibile. ") + ex.Message;
        }
    }
}

internal sealed class MaintenanceWindow : WindowsToolWindow
{
    private readonly TextBox output;
    private readonly Button run;
    private readonly Button scan;
    private readonly Button drivers;

    internal MaintenanceWindow() : base(Locale.Text("Manutenzione Windows"),
        Locale.Text("Ripristino, riparazione di Windows, driver, firmware e ottimizzazione della rete. DISM può richiedere diversi minuti."))
    {
        ClientSize = new Size(1010, 675);
        MinimumSize = new Size(735, 510);
        drivers = AddFooterButton(Locale.Text("Aggiorna tutti i driver"), async (sender, args) =>
            await ShowReport(WindowsMaintenance.Start(MaintenanceMode.AggiornaDriver)), true);
        scan = AddFooterButton(Locale.Text("Cerca driver per il PC"), async (sender, args) =>
            await ShowReport(WindowsMaintenance.Start(MaintenanceMode.Controlla)));
        run = AddFooterButton(Locale.Text("Esegui manutenzione"), async (sender, args) =>
            await ShowReport(WindowsMaintenance.Start(MaintenanceMode.Manutenzione)));
        var authorization = new Label
        {
            Text = Locale.Text("Cerca i driver di Wi-Fi, Ethernet, audio e chipset nei cataloghi ufficiali disponibili. Aggiorna tutti i driver scarica e installa i pacchetti compatibili."),
            AutoSize = true, ForeColor = CleanerTheme.Muted, Margin = new Padding(3, 5, 3, 8)
        };
        Commands.Controls.Add(authorization);
        Commands.SetFlowBreak(authorization, true);
        Commands.SizeChanged += (sender, args) => authorization.MaximumSize = new Size(Math.Max(100, Commands.Width - 8), 0);
        AddButton("Windows Update", (sender, args) => Open("ms-settings:windowsupdate"));
        AddButton(Locale.Text("Produttore"), async (sender, args) =>
        {
            var button = (Button)sender;
            button.Enabled = false;
            try
            {
                DriverSupport support;
                using (Activity.Begin()) support = await Task.Run(() => DriverSupport.Current());
                if (IsDisposed) return;
                if (support == null) { Status.Text = Locale.Text("Produttore non riconosciuto."); return; }
                using (var options = new WindowsDriverSupportWindow(support))
                    options.ShowDialog(this);
            }
            catch (Exception ex) { if (!IsDisposed) Status.Text = ex.Message; }
            finally { if (!IsDisposed) button.Enabled = true; }
        });
        AddButton(Locale.Text("Protezione sistema"), (sender, args) => Open(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.System), "SystemPropertiesProtection.exe")));

        Commands.SetFlowBreak(Commands.Controls[Commands.Controls.Count - 1], true);
        var automatic = new CheckBox
        {
            Text = Locale.Text(OneClickIdleUpdates.DriverSetting), AutoSize = true, Margin = new Padding(1, 8, 8, 8),
            Checked = OneClickIdleUpdates.AutomaticDriversEnabled()
        };
        bool updatingPreference = false;
        automatic.CheckedChanged += async (sender, args) =>
        {
            if (updatingPreference) return;
            updatingPreference = true;
            bool enabled = automatic.Checked;
            automatic.Enabled = false;
            try
            {
                await Task.Run(() => OneClickIdleUpdates.SetAutomaticDrivers(enabled));
                if (!IsDisposed) Status.Text = Locale.Text(enabled ? OneClickIdleUpdates.DriverWaiting : "Driver automatici disattivati.");
            }
            catch (Exception error)
            {
                if (IsDisposed) return;
                automatic.Checked = OneClickIdleUpdates.AutomaticDriversEnabled();
                Status.Text = error.GetBaseException().Message;
            }
            finally { updatingPreference = false; if (!IsDisposed) automatic.Enabled = true; }
        };
        Commands.Controls.Add(automatic);
        AddButton("Ultimo controllo automatico dei driver", (sender, args) =>
        {
            string report = OneClickIdleUpdates.ReadDriverReport();
            output.Text = report.Length == 0 ? Locale.Text("Nessun controllo automatico dei driver completato.") : report;
        });

        var firmware = new CheckBox
        {
            Text = Locale.Text("Consenti l’installazione automatica di BIOS e firmware UEFI"),
            AutoSize = true, Margin = new Padding(1, 8, 0, 8),
            Checked = WindowsMaintenance.FirmwareEnabled()
        };
        bool restoring = false;
        firmware.CheckedChanged += (sender, args) =>
        {
            if (restoring) return;
            if (firmware.Checked && MessageBox.Show(this,
                Locale.Text("InfoAzi Cleaner potrà affidare a Windows Update i firmware UEFI compatibili quando il PC è alimentato e la protezione BitLocker risulta disattivata. Windows può completare l’aggiornamento al prossimo riavvio. Durante quell’operazione lascia il PC collegato alla corrente.\n\nVuoi attivare questa funzione?"),
                Locale.Text("Aggiornamento firmware"), MessageBoxButtons.YesNo, MessageBoxIcon.Question,
                MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            {
                restoring = true;
                firmware.Checked = false;
                restoring = false;
                return;
            }
            try { WindowsMaintenance.SetFirmwareEnabled(firmware.Checked); }
            catch (UnauthorizedAccessException)
            {
                Status.Text = Locale.Text("Windows ha negato il salvataggio della preferenza.");
                restoring = true;
                firmware.Checked = !firmware.Checked;
                restoring = false;
            }
        };
        Commands.SetFlowBreak(Commands.Controls[Commands.Controls.Count - 1], true);
        Commands.Controls.Add(firmware);
        output = new TextBox
        {
            Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical,
            BackColor = Color.White, AccessibleName = Locale.Text("Resoconto della manutenzione Windows")
        };
        LayoutPanel.Controls.Add(output, 0, 3);
        Shown += async (sender, args) => await ShowReport(WindowsMaintenance.Current);
    }

    private async Task ShowReport(Task<string> report)
    {
        if (report == null) return;
        run.Enabled = scan.Enabled = drivers.Enabled = false;
        var clock = Stopwatch.StartNew();
        using (Activity.Begin())
        using (var timer = new Timer { Interval = 1000 })
        {
            EventHandler tick = (sender, args) =>
            {
                if (IsDisposed) return;
                Status.Text = WindowsMaintenance.DescribeProgress(clock.Elapsed);
                Activity.ReportPercentage(WindowsMaintenance.ProgressPercentage);
            };
            timer.Tick += tick;
            tick(null, EventArgs.Empty);
            timer.Start();
            await report;
        }
        if (IsDisposed) return;
        output.Text = report.Result.Replace("\r\n", "\n").Replace("\n", Environment.NewLine);
        Status.Text = Locale.Text("Resoconto aggiornato.");
        run.Enabled = scan.Enabled = drivers.Enabled = true;
    }

    private void Open(string location)
    {
        try { using (Process.Start(new ProcessStartInfo(location) { UseShellExecute = true })) { } }
        catch (Win32Exception ex) { Status.Text = ex.Message; }
    }
}

internal sealed class DriverSupport
{
    internal readonly string Model, Drivers, Automatic;
    internal DriverSupport(string model, string drivers, string automatic = null)
    {
        Model = model; Drivers = drivers; Automatic = automatic;
    }

    internal static DriverSupport Current()
    {
        using (var query = new ManagementObjectSearcher(
            new ManagementScope(), new ObjectQuery("SELECT Manufacturer, Model FROM Win32_ComputerSystem"),
            new EnumerationOptions { Timeout = TimeSpan.FromSeconds(7), ReturnImmediately = true }))
        using (var results = query.Get())
            foreach (ManagementObject computer in results)
                using (computer)
                    return ForModel(computer["Manufacturer"] as string, computer["Model"] as string);
        return null;
    }

    internal static DriverSupport ForModel(string vendor, string model)
    {
        if (string.IsNullOrWhiteSpace(vendor)) return null;
        vendor = vendor.Trim();
        string name = (vendor + " " + model).Trim();
        if (vendor.Equals("HP", StringComparison.OrdinalIgnoreCase) || vendor.Equals("Hewlett-Packard", StringComparison.OrdinalIgnoreCase))
        {
            bool omen = model != null && model.IndexOf("OMEN MAX Gaming Laptop 16-ak0", StringComparison.OrdinalIgnoreCase) >= 0;
            return new DriverSupport(name, omen
                ? "https://support.hp.com/us-en/drivers/omen-max-16-inch-gaming-laptop-pc-16-ak0000/2102796843"
                : "https://support.hp.com/it-it/drivers", omen
                ? "https://support.hp.com/it-it/help/hp-support-assistant"
                : "https://support.hp.com/au-en/document/ish_7449949-7450003-16");
        }
        if (vendor.StartsWith("Dell", StringComparison.OrdinalIgnoreCase))
            return new DriverSupport(name, "https://www.dell.com/support/home/it-it?app=drivers",
                "https://www.dell.com/support/kbdoc/en-us/000177325/dell-command-update");
        if (vendor.StartsWith("Lenovo", StringComparison.OrdinalIgnoreCase))
            return new DriverSupport(name, "https://pcsupport.lenovo.com/it/it/",
                "https://docs.lenovocdrt.com/guides/lcv/suhelper/");
        if (vendor.StartsWith("ASUS", StringComparison.OrdinalIgnoreCase))
            return new DriverSupport(name, "https://www.asus.com/it/support/download-center/",
                "https://www.asus.com/us/support/faq/1051439/");
        if (vendor.StartsWith("Acer", StringComparison.OrdinalIgnoreCase))
            return new DriverSupport(name, "https://www.acer.com/it-it/support/drivers-and-manuals");
        return null;
    }
}

internal sealed class WindowsDriverSupportWindow : WindowsToolWindow
{
    internal WindowsDriverSupportWindow(DriverSupport support) : base(Locale.Text("Driver del produttore"), support.Model)
    {
        ClientSize = new Size(760, 330);
        MinimumSize = new Size(630, 285);
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        var description = new Label
        {
            Text = Locale.Text("Apri i driver ufficiali per il PC. Dove disponibile, lo strumento del produttore può cercare e installare gli aggiornamenti via Internet."),
            Dock = DockStyle.Fill, Padding = new Padding(0, 12, 0, 5), ForeColor = CleanerTheme.Muted
        };
        LayoutPanel.Controls.Add(description, 0, 3);
        AddButton(Locale.Text("Driver ufficiali"), (sender, args) => Open(support.Drivers), true);
        if (support.Automatic != null)
            AddButton(Locale.Text("Strumento del produttore"), (sender, args) => Open(support.Automatic));
        AddFooterButton(Locale.Text("Chiudi"), (sender, args) => Close());
        FitBodyToContent(() => description.GetPreferredSize(new Size(LayoutPanel.ClientSize.Width - LayoutPanel.Padding.Horizontal, 0)).Height + CleanerTheme.Scale(20));
    }

    private void Open(string address)
    {
        try { using (Process.Start(new ProcessStartInfo(address) { UseShellExecute = true })) { } }
        catch (Win32Exception ex) { Status.Text = ex.Message; }
    }
}
