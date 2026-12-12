// SPDX-License-Identifier: MPL-2.0

using System;
using System.Drawing;
using System.Windows.Forms;

internal sealed class ServiceDeskTray : ApplicationContext
{
    internal const string WorkerArgument = "--startup-tray";
    internal NotifyIcon TrayIcon { get; private set; }
    private readonly AdaptivePower power;

    internal ServiceDeskTray(Icon icon, Action openSuite)
    {
        power = new AdaptivePower();
        var menu = new ContextMenuStrip();
        menu.Items.Add(Locale.Text("Apri Service Desk"), null, (sender, args) => openSuite());
        menu.Items.Add(Locale.Text("Chiudi icona di Service Desk"), null, (sender, args) => ExitThread());
        TrayIcon = new NotifyIcon
        {
            Text = "InfoAzi Service Desk",
            Icon = icon,
            ContextMenuStrip = menu,
            Visible = true
        };
        TrayIcon.MouseDoubleClick += (sender, args) =>
        {
            if (args.Button == MouseButtons.Left) openSuite();
        };
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && TrayIcon != null)
        {
            power.Dispose();
            var menu = TrayIcon.ContextMenuStrip;
            TrayIcon.Dispose();
            menu.Dispose();
            TrayIcon = null;
        }
        base.Dispose(disposing);
    }
}
