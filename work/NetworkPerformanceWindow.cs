// SPDX-License-Identifier: MPL-2.0

using System;
using System.Drawing;
using System.Threading.Tasks;
using System.Windows.Forms;

internal enum NetworkPerformanceMode { Stato, Applica, Ripristina }

internal static class NetworkPerformance
{
    internal static async Task<string> RunAsync(NetworkPerformanceMode mode, Action<string> progress = null)
    {
        try
        {
            var result = await PowerPlanCommand.RunEmbeddedAsync("Ottimizza-Rete-ServiceDesk.ps1",
                "-Azione " + mode, progress).ConfigureAwait(false);
            return Locale.Report(result.Output);
        }
        catch (Exception ex) { return Locale.Text("Ottimizzazione di rete non disponibile. ") + ex.Message; }
    }
}

internal sealed class NetworkPerformanceWindow : WindowsToolWindow
{
    internal const string Title = "Ottimizza rete";
    private readonly TextBox report = new TextBox
    {
        ReadOnly = true, Multiline = true, Dock = DockStyle.Fill, ScrollBars = ScrollBars.Vertical
    };
    private readonly Button apply, check, restore;

    internal NetworkPerformanceWindow() : base(Title,
        Locale.Text("Controlla Ethernet, Wi-Fi e la ricezione TCP. Ethernet resta la connessione preferita quando è disponibile."))
    {
        ClientSize = new Size(840, 500);
        MinimumSize = new Size(660, 440);
        LayoutPanel.Controls.Add(report, 0, 3);
        apply = AddFooterButton(Locale.Text("Ottimizza connessione"), async (sender, args) => await Run(NetworkPerformanceMode.Applica), true);
        check = AddFooterButton(Locale.Text("Controlla connessioni"), async (sender, args) => await Run(NetworkPerformanceMode.Stato));
        restore = AddFooterButton(Locale.Text("Ripristina prestazioni di rete"), async (sender, args) => await Run(NetworkPerformanceMode.Ripristina));
        Shown += async (sender, args) => await Run(NetworkPerformanceMode.Stato);
    }

    private async Task Run(NetworkPerformanceMode mode)
    {
        apply.Enabled = check.Enabled = restore.Enabled = false;
        Status.Text = Locale.Text("Verifica delle connessioni in corso…");
        var stage = new Progress<string>(message =>
        {
            if (!IsDisposed) Status.Text = Locale.Text(message);
        });
        try
        {
            using (Activity.Begin())
            {
                string text = await NetworkPerformance.RunAsync(mode, ((IProgress<string>)stage).Report);
                if (!IsDisposed) report.Text = text;
            }
        }
        finally
        {
            if (!IsDisposed)
            {
                Status.Text = "";
                apply.Enabled = check.Enabled = restore.Enabled = true;
            }
        }
    }
}
