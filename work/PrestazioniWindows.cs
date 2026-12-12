// SPDX-License-Identifier: MPL-2.0

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.VisualBasic.Devices;

#if !INFOAZI_SUITE
[assembly: AssemblyTitle("Prestazioni Windows | InfoAzi")]
[assembly: AssemblyProduct("Strumenti Windows InfoAzi")]
[assembly: AssemblyVersion("1.0.3.0")]
[assembly: AssemblyFileVersion("1.0.3.0")]

internal static class PrestazioniWindows
{
    [STAThread]
    private static void Main()
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        if (!AdminStartup.CanRun()) return;
        using (var form = new PrestazioniWindow())
            Application.Run(form);
    }
}
#endif

internal sealed class PrestazioniWindow : WindowsToolWindow
{
    private readonly TextBox results;
    private readonly Button refresh;

    internal PrestazioniWindow() : base(Locale.Text("Prestazioni Windows"),
        Locale.Text("Controlla la memoria e lo spazio libero. Usa gli strumenti di Windows\nper gestire le app all’avvio e ottimizzare le unità."))
    {
        refresh = AddButton(Locale.Text("&Aggiorna"), async (sender, args) => await RefreshAsync());
        AddButton(Locale.Text("&Libera RAM"), async (sender, args) =>
        {
            using (var dialog = new MemoryWindow()) dialog.ShowDialog(this);
            await RefreshAsync();
        });
        AddButton(Locale.Text("App all’&avvio"), (sender, args) => OpenWindowsTool("ms-settings:startupapps"));
        AddButton(Locale.Text("App installate"), (sender, args) => OpenWindowsTool("ms-settings:appsfeatures"));
        AddButton(Locale.Text("&Gestione attività"), (sender, args) => OpenSystemProgram("Taskmgr.exe"));
        AddButton(Locale.Text("&Ottimizza unità"), (sender, args) => OpenSystemProgram("dfrgui.exe"));
        var update = AddButton(Locale.Text("Aggiorna app con &WinGet"), (sender, args) =>
        {
            using (var tool = new OneClickWindow(null, mode: OneClickMode.WinGet))
            {
                tool.StartPosition = FormStartPosition.CenterParent;
                tool.ShowInTaskbar = false;
                tool.ShowDialog(this);
            }
        });
        WinGetUpdates.Describe(update);

        results = new TextBox
        {
            AccessibleName = Locale.Text("Memoria, archiviazione e processi"),
            ReadOnly = true, Multiline = true, WordWrap = false, ScrollBars = ScrollBars.Both,
            Dock = DockStyle.Fill, Font = new Font("Consolas", 10F), BackColor = Color.White
        };
        LayoutPanel.Controls.Add(results, 0, 3);
        Shown += async (sender, args) => await RefreshAsync();
    }

    private async Task RefreshAsync()
    {
        refresh.Enabled = false;
        Status.Text = Locale.Text("Lettura delle risorse di sistema…");
        using (Activity.Begin())
        try
        {
            results.Text = await Task.Run(() => ReadSnapshot());
            Status.Text = Locale.Text("Aggiornato alle ") + DateTime.Now.ToShortTimeString();
        }
        catch (Exception error) { Status.Text = error.Message; }
        finally { refresh.Enabled = true; }
    }

    private static string ReadSnapshot()
    {
        var text = new StringBuilder();
        var memory = new ComputerInfo();
        text.AppendLine(string.Format(Locale.Text("Memoria disponibile: {0} su {1}"),
            FormatBytes((long)memory.AvailablePhysicalMemory), FormatBytes((long)memory.TotalPhysicalMemory)));
        var drive = new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory));
        if (drive.IsReady)
            text.AppendLine(string.Format(Locale.Text("Spazio disponibile su {0}: {1} su {2}"),
                drive.Name, FormatBytes(drive.AvailableFreeSpace), FormatBytes(drive.TotalSize)));
        text.AppendLine().AppendLine(Locale.Text("Processi con più memoria in uso al momento"));

        var usage = new List<KeyValuePair<string, long>>();
        foreach (Process process in Process.GetProcesses())
        {
            using (process)
            {
                try { usage.Add(new KeyValuePair<string, long>(process.ProcessName, process.WorkingSet64)); }
                catch (InvalidOperationException) { }
                catch (Win32Exception) { }
            }
        }
        foreach (var process in usage.OrderByDescending(item => item.Value).Take(10))
            text.AppendLine(string.Format("{0,-36} {1,13}", process.Key, FormatBytes(process.Value)));
        return text.ToString();
    }

    private void OpenSystemProgram(string filename)
    {
        OpenWindowsTool(Path.Combine(Environment.SystemDirectory, filename));
    }

    private void OpenWindowsTool(string destination)
    {
        try
        {
            using (Process.Start(new ProcessStartInfo(destination) { UseShellExecute = true }))
            {
                Status.Text = Locale.Text("Strumento Windows aperto.");
            }
        }
        catch (Win32Exception error) { Status.Text = error.Message; }
        catch (InvalidOperationException error) { Status.Text = error.Message; }
    }
}
