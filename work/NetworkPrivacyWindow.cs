// SPDX-License-Identifier: MPL-2.0

using System;
using System.Drawing;
using System.Threading.Tasks;
using System.Windows.Forms;

internal sealed class NetworkPrivacyWindow : WindowsToolWindow
{
    internal const string Title = "Privacy Internet";
    private readonly ComboBox adapters = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 350 };
    private readonly CheckBox dns = Option("Applica DNS Quad9 (9.9.9.9)");
    private readonly CheckBox wifi = new CheckBox { AutoSize = true, Text = Locale.Text("Ruota ogni giorno il MAC Wi-Fi") };
    private readonly TextBox report = new TextBox { Multiline = true, Dock = DockStyle.Fill, ReadOnly = true, ScrollBars = ScrollBars.Vertical };
    private readonly Button apply, refresh, restore;
    private bool busy;

    internal NetworkPrivacyWindow() : base(Title,
        Locale.Text("Quad9 filtra domini dannosi. La rotazione MAC si applica alla prossima connessione Wi-Fi compatibile."))
    {
        var settings = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false };
        settings.Controls.Add(new Label { AutoSize = true, Text = Locale.Text("Scheda di rete attiva") });
        settings.Controls.Add(adapters);
        settings.Controls.Add(dns);
        settings.Controls.Add(wifi);
        var body = new Panel { Dock = DockStyle.Fill };
        body.Controls.Add(report);
        body.Controls.Add(settings);
        LayoutPanel.Controls.Add(body, 0, 3);
        apply = AddButton(Locale.Text("Applica privacy"), async (sender, args) =>
        {
            var selected = adapters.SelectedItem as NetworkPrivacy.Adapter;
            bool setDns = dns.Checked, setWifi = wifi.Enabled && wifi.Checked;
            if (selected != null) await Run(() => NetworkPrivacy.Apply(selected, setDns, setWifi));
        }, true);
        refresh = AddButton(Locale.Text("Rileva schede"), async (sender, args) => await LoadAdapters());
        restore = AddButton(Locale.Text("Ripristina impostazioni di rete"), async (sender, args) => await Run(() => NetworkPrivacy.Restore()));
        adapters.SelectedIndexChanged += (sender, args) => SetControls();
        dns.CheckedChanged += (sender, args) => SetControls();
        wifi.CheckedChanged += (sender, args) => SetControls();
        SetControls();
        Shown += async (sender, args) => await LoadAdapters();
    }

    private static CheckBox Option(string key) { return new CheckBox { AutoSize = true, Checked = true, Text = Locale.Text(key) }; }

    private void SetControls()
    {
        var network = adapters.SelectedItem as NetworkPrivacy.Adapter;
        adapters.Enabled = !busy && adapters.Items.Count != 0;
        dns.Enabled = !busy && network != null;
        wifi.Enabled = !busy && network != null &&
            network.Interface.NetworkInterfaceType == System.Net.NetworkInformation.NetworkInterfaceType.Wireless80211;
        apply.Enabled = !busy && network != null && (dns.Checked || (wifi.Enabled && wifi.Checked));
        refresh.Enabled = restore.Enabled = !busy;
    }

    private async Task LoadAdapters()
    {
        await RunAsync(async () =>
        {
            var available = await Task.Run(() => NetworkPrivacy.ActiveAdapters());
            if (IsDisposed) return "";
            var previous = adapters.SelectedItem as NetworkPrivacy.Adapter;
            adapters.Items.Clear();
            adapters.Items.AddRange(available);
            if (available.Length == 0) return Locale.Text("Nessuna scheda di rete compatibile attiva.");
            int selection = previous == null ? -1 : Array.FindIndex(available, candidate => candidate.Id == previous.Id);
            adapters.SelectedIndex = selection < 0 ? 0 : selection;
            return Locale.Text("Seleziona la scheda e le impostazioni da applicare.");
        });
    }

    private Task Run(Func<string> operation) { return RunAsync(() => Task.Run(operation)); }

    private async Task RunAsync(Func<Task<string>> operation)
    {
        if (busy) return;
        busy = true;
        SetControls();
        Status.Text = Locale.Text("Operazione di rete in corso…");
        try
        {
            string result;
            using (Activity.Begin()) result = await operation();
            if (!IsDisposed) report.Text = result;
        }
        catch (Exception ex) { if (!IsDisposed) report.Text = ex.Message; }
        finally
        {
            if (!IsDisposed)
            {
                busy = false;
                Status.Text = "";
                SetControls();
            }
        }
    }
}
