// SPDX-License-Identifier: MPL-2.0

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

internal static class TailscaleClient
{
    internal const string DownloadPage = "https://tailscale.com/download";
    internal const string DevicesPage = "https://login.tailscale.com/admin/machines";
    internal const string InstallArguments = "install --id Tailscale.Tailscale --exact --source winget --silent --disable-interactivity --accept-package-agreements --accept-source-agreements";

    internal sealed class Snapshot
    {
        public Snapshot() { }
        public string BackendState { get; set; }
        public string AuthURL { get; set; }
        public string[] TailscaleIPs { get; set; }
        public Dictionary<string, Device> Peer { get; set; }
    }

    internal sealed class Device
    {
        public Device() { }
        public string HostName { get; set; }
        public string[] TailscaleIPs { get; set; }
        public bool Online { get; set; }
    }

    internal sealed class ConnectionChange
    {
        internal int ExitCode;
        internal Uri SignIn;
    }

    private static string FindExecutable()
    {
        return new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 }
            .Select(folder => Environment.GetFolderPath(folder))
            .Where(folder => !string.IsNullOrEmpty(folder))
            .Select(folder => Path.Combine(folder, "Tailscale", "tailscale.exe"))
            .FirstOrDefault(File.Exists);
    }

    internal static async Task InstallAsync()
    {
        string winget = WinGetUpdates.FindExecutable();
        if (winget == null)
            throw new InvalidOperationException(Locale.Text("WinGet non è disponibile. Apri il download ufficiale di Tailscale."));
        await WinGetUpdates.ReadProcessAsync(StartInfo(winget, InstallArguments), new WinGetUpdates.Session())
            .ConfigureAwait(false);
        if (FindExecutable() == null)
            throw new InvalidOperationException(Locale.Text("Installazione non completata. Apri il download ufficiale di Tailscale."));
    }

    internal static Task<Snapshot> ReadAsync()
    {
        return Task.Run(() =>
        {
            string cli = FindExecutable();
            if (cli == null) return new Snapshot { BackendState = "NotInstalled" };
            try
            {
                string output;
                string error;
                // Tailscale can return JSON even when the device is stopped or signed out.
                Execute(cli, "status --json", 6000, out output, out error);
                return DecodeStatus(output);
            }
            catch (Exception error)
            {
                if (!IsCommandError(error)) throw;
                return new Snapshot { BackendState = "Unavailable" };
            }
        });
    }

    internal static Snapshot DecodeStatus(string json)
    {
        try
        {
            var snapshot = new JavaScriptSerializer { MaxJsonLength = 8 * 1024 * 1024 }.Deserialize<Snapshot>(json);
            if (snapshot != null && !string.IsNullOrWhiteSpace(snapshot.BackendState)) return snapshot;
        }
        catch (ArgumentException) { }
        catch (InvalidOperationException) { }
        return new Snapshot { BackendState = "Unavailable" };
    }

    internal static Task<ConnectionChange> SetConnectionAsync(bool connect)
    {
        return Task.Run(() =>
        {
            string cli = FindExecutable();
            if (cli == null)
                throw new InvalidOperationException(Locale.Text("Tailscale non è installato."));
            string output;
            string error;
            int code = Execute(cli, connect ? "up --timeout=8s" : "down", 15000, out output, out error);
            return new ConnectionChange { ExitCode = code, SignIn = connect ? FindSignIn(output + "\n" + error) : null };
        });
    }

    internal static Uri FindSignIn(string text)
    {
        foreach (Match match in Regex.Matches(text ?? "", @"https://[^\s]+", RegexOptions.IgnoreCase))
        {
            Uri url;
            if (Uri.TryCreate(match.Value, UriKind.Absolute, out url) && url.IsWellFormedOriginalString() &&
                url.Scheme == Uri.UriSchemeHttps &&
                url.Host.Equals("login.tailscale.com", StringComparison.OrdinalIgnoreCase) && url.IsDefaultPort &&
                url.UserInfo.Length == 0 && url.Query.Length == 0 && url.Fragment.Length == 0 &&
                Regex.IsMatch(url.AbsolutePath, @"^/a/[A-Za-z0-9_-]+$"))
                return url;
        }
        return null;
    }

    internal static bool IsCommandError(Exception error)
    {
        return error is IOException || error is TimeoutException || error is Win32Exception || error is InvalidOperationException;
    }

    private static ProcessStartInfo StartInfo(string executable, string arguments)
    {
        return new ProcessStartInfo(executable, arguments)
        {
            WorkingDirectory = Path.GetDirectoryName(executable), UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
        };
    }

    private static int Execute(string cli, string arguments, int timeout, out string output, out string error)
    {
        var start = StartInfo(cli, arguments);
        start.RedirectStandardInput = true;
        using (var process = Process.Start(start))
        {
            if (process == null) throw new IOException();
            process.StandardInput.Close();
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(timeout))
            {
                try { process.Kill(); } catch (InvalidOperationException) { }
                throw new TimeoutException();
            }
            if (!Task.WaitAll(new Task[] { stdout, stderr }, 2000)) throw new TimeoutException();
            output = stdout.Result;
            error = stderr.Result;
            return process.ExitCode;
        }
    }
}

internal sealed class TailscaleWindow : WindowsToolWindow
{
    internal const string Title = "VPN Tailscale";
    private readonly Label connectionState;
    private readonly TextBox addresses;
    private readonly Label devicesHint;
    private readonly ListView devices;
    private readonly Button connect;
    private readonly Button refresh;
    private readonly Timer timer = new Timer { Interval = 5000 };
    private TailscaleClient.Snapshot snapshot;
    private bool busy;
    private bool changingConnection;
    private bool waitingForBrowser;

    internal TailscaleWindow() : base(Title,
        Locale.Text("Collega questo PC a Tailscale per raggiungere i tuoi dispositivi anche da fuori casa o ufficio."))
    {
        ClientSize = new Size(915, 570);
        MinimumSize = new Size(685, 475);
        connect = AddButton(Locale.Text("Collega questo PC"), async (sender, args) => await RunAsync(true), true);
        refresh = AddButton(Locale.Text("Aggiorna stato"), async (sender, args) => await RunAsync(false));
        AddFooterButton(Locale.Text("Chiudi"), (sender, args) => Close());
        AddFooterButton(Locale.Text("Gestisci rete"), (sender, args) => OpenPage(TailscaleClient.DevicesPage));
        AddFooterButton(Locale.Text("Download Tailscale"), (sender, args) => OpenPage(TailscaleClient.DownloadPage));

        var body = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Margin = Padding.Empty };
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (int i = 0; i < 3; i++) body.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        body.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        connectionState = new Label { AutoSize = true, Font = CleanerTheme.Semibold, Margin = new Padding(0, 6, 0, 4) };
        addresses = new TextBox { ReadOnly = true, Dock = DockStyle.Top, Visible = false,
            AccessibleName = Locale.Text("Indirizzo VPN di questo PC") };
        devicesHint = new Label { AutoSize = true, ForeColor = CleanerTheme.Muted, Margin = new Padding(0, 10, 0, 6) };
        body.Controls.Add(connectionState, 0, 0);
        body.Controls.Add(addresses, 0, 1);
        body.Controls.Add(devicesHint, 0, 2);
        devices = new ListView { View = View.Details, FullRowSelect = true, Dock = DockStyle.Fill,
            AccessibleName = Locale.Text("Dispositivi della rete privata") };
        devices.Columns.Add(Locale.Text("Dispositivo"));
        devices.Columns.Add(Locale.Text("Indirizzo VPN"));
        devices.Columns.Add(Locale.Text("Stato"));
        devices.SizeChanged += (sender, args) =>
        {
            int width = Math.Max(0, devices.ClientSize.Width - SystemInformation.VerticalScrollBarWidth - 4);
            devices.Columns[0].Width = width * 36 / 100;
            devices.Columns[1].Width = width * 43 / 100;
            devices.Columns[2].Width = width - devices.Columns[0].Width - devices.Columns[1].Width;
        };
        body.Controls.Add(devices, 0, 3);
        body.SizeChanged += (sender, args) => devicesHint.MaximumSize = new Size(Math.Max(100, body.ClientSize.Width), 0);
        LayoutPanel.Controls.Add(body, 0, 3);
        connect.Enabled = refresh.Enabled = false;
        Shown += async (sender, args) => { timer.Start(); await RunAsync(false); };
        timer.Tick += async (sender, args) => await RunAsync(false, false);
        FormClosing += (sender, args) =>
        {
            if (changingConnection && args.CloseReason == CloseReason.UserClosing) args.Cancel = true;
        };
        Disposed += (sender, args) => timer.Dispose();
    }

    private async Task RunAsync(bool change, bool showProgress = true)
    {
        if (busy) return;
        busy = true;
        changingConnection = change;
        if (showProgress)
        {
            connect.Enabled = refresh.Enabled = false;
            Status.Text = Locale.Text("Verifica dello stato di Tailscale…");
        }
        try
        {
            using (showProgress ? Activity.Begin() : null)
            {
                if (change) await ChangeConnectionAsync();
                else snapshot = await TailscaleClient.ReadAsync();
                if (!IsDisposed) Render();
                if (showProgress && !change && !IsDisposed) Status.Text = "";
            }
        }
        catch (Exception error)
        {
            if (!TailscaleClient.IsCommandError(error)) throw;
            if (!IsDisposed)
                Status.Text = error is InvalidOperationException ? error.Message :
                    Locale.Text("Operazione Tailscale non completata. Aggiorna lo stato e riprova.");
        }
        finally
        {
            busy = false;
            changingConnection = false;
            if (!IsDisposed) SetActions();
        }
    }

    private async Task ChangeConnectionAsync()
    {
        if (snapshot.BackendState == "NotInstalled")
        {
            Status.Text = Locale.Text("Download e installazione di Tailscale in corso…");
            await TailscaleClient.InstallAsync();
            snapshot = await TailscaleClient.ReadAsync();
            if (!IsDisposed) Status.Text = Locale.Text("Tailscale installato. Ora collega questo PC.");
            return;
        }
        bool connectDevice = snapshot.BackendState != "Running";
        if (!connectDevice && MessageBox.Show(this, Locale.Text("Vuoi scollegare questo PC dalla VPN Tailscale?"),
            Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
        {
            Status.Text = "";
            return;
        }
        Uri signIn = connectDevice ? TailscaleClient.FindSignIn(snapshot.AuthURL) : null;
        if (signIn == null)
        {
            Status.Text = Locale.Text(connectDevice ? "Collegamento alla VPN in corso…" : "Disconnessione dalla VPN in corso…");
            TailscaleClient.ConnectionChange result = await TailscaleClient.SetConnectionAsync(connectDevice);
            if (IsDisposed) return;
            snapshot = await TailscaleClient.ReadAsync();
            if (IsDisposed) return;
            if (snapshot.BackendState != "Running" && connectDevice)
                signIn = TailscaleClient.FindSignIn(snapshot.AuthURL) ?? result.SignIn;
            bool confirmed = connectDevice ? snapshot.BackendState == "Running" : snapshot.BackendState == "Stopped";
            Status.Text = confirmed || result.ExitCode == 0 ? "" : Locale.Text(connectDevice ?
                "Completa il collegamento dall’app Tailscale vicino all’orologio o aggiorna lo stato." :
                "Disconnessione non completata. Controlla l’app Tailscale o le regole della rete.");
        }
        if (signIn != null && OpenPage(signIn.AbsoluteUri))
        {
            waitingForBrowser = true;
            Status.Text = Locale.Text("Completa l’accesso nel browser. Questa finestra si aggiorna automaticamente.");
        }
    }

    private void SetActions()
    {
        string state = snapshot == null ? "" : snapshot.BackendState;
        string button = state == "NotInstalled" ? "Installa Tailscale" : state == "Running" ? "Disconnetti VPN" :
            TailscaleClient.FindSignIn(snapshot == null ? null : snapshot.AuthURL) != null ? "Accedi nel browser" : "Collega questo PC";
        connect.Text = Locale.Text(button);
        connect.Enabled = state == "NotInstalled" || state == "Stopped" || state == "NeedsLogin" || state == "Running";
        refresh.Enabled = true;
    }

    private void Render()
    {
        bool running = snapshot.BackendState == "Running";
        var peers = running && snapshot.Peer != null ? snapshot.Peer.Values.Where(peer => peer != null)
            .OrderByDescending(peer => peer.Online).ThenBy(peer => peer.HostName).ToArray() : new TailscaleClient.Device[0];
        switch (snapshot.BackendState)
        {
            case "NotInstalled": connectionState.Text = Locale.Text("Tailscale non è installato."); break;
            case "Running": connectionState.Text = Locale.Text("VPN collegata"); break;
            case "Stopped": connectionState.Text = Locale.Text("VPN disconnessa"); break;
            case "NeedsLogin": connectionState.Text = Locale.Text("Accedi a Tailscale per creare o usare la tua rete privata."); break;
            case "NeedsMachineAuth": connectionState.Text = Locale.Text("Il dispositivo attende l’approvazione dell’amministratore della rete."); break;
            case "Starting": connectionState.Text = Locale.Text("Tailscale si sta collegando…"); break;
            default: connectionState.Text = Locale.Text("Stato non disponibile. Controlla l’app Tailscale vicino all’orologio."); break;
        }
        if (running && waitingForBrowser)
        {
            waitingForBrowser = false;
            Status.Text = "";
        }
        addresses.Text = running ? Addresses(snapshot.TailscaleIPs) : "";
        addresses.Visible = addresses.Text.Length > 0;
        devicesHint.Text = peers.Length == 0 ?
            Locale.Text("Sul secondo dispositivo installa Tailscale e usa lo stesso account o accetta un invito alla rete.") :
            Locale.Text("Dispositivi della rete privata");
        devices.BeginUpdate();
        try
        {
            devices.Items.Clear();
            foreach (var peer in peers)
                devices.Items.Add(new ListViewItem(new[] { peer.HostName ?? "", Addresses(peer.TailscaleIPs),
                    Locale.Text(peer.Online ? "Online" : "Offline") }));
        }
        finally { devices.EndUpdate(); }
    }

    private static string Addresses(IEnumerable<string> values)
    {
        return string.Join(" · ", (values ?? Enumerable.Empty<string>()).Where(value =>
        {
            IPAddress address;
            return IPAddress.TryParse(value, out address);
        }));
    }

    private bool OpenPage(string address)
    {
        try
        {
            using (Process.Start(new ProcessStartInfo(address) { UseShellExecute = true })) { }
            return true;
        }
        catch (Win32Exception)
        {
            Status.Text = Locale.Text("Impossibile aprire il browser predefinito.");
            return false;
        }
    }
}
