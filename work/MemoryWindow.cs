// SPDX-License-Identifier: MPL-2.0

using System;
using System.Diagnostics;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

internal sealed class MemoryWindow : WindowsToolWindow
{
    private readonly ListView apps;
    private readonly Button close;
    private readonly Button refresh;
    private bool busy;

    internal MemoryWindow() : base(Locale.Text("Libera memoria RAM"),
        Locale.Text("Puoi chiedere la chiusura normale di un’app aperta.\nSe ci sono modifiche, l’app può chiederti di salvarle."))
    {
        refresh = AddButton(Locale.Text("&Aggiorna elenco"), async (sender, args) => await Populate());
        close = AddButton(Locale.Text("&Chiudi app selezionata"), async (sender, args) => await CloseSelected());
        apps = new ListView
        {
            Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true,
            MultiSelect = false, HideSelection = false,
            AccessibleName = Locale.Text("Applicazioni con finestra aperta")
        };
        apps.Columns.Add(Locale.Text("Finestra"), 400);
        apps.Columns.Add("App", 130);
        apps.Columns.Add("RAM", 105, HorizontalAlignment.Right);
        apps.SelectedIndexChanged += (sender, args) => close.Enabled = !busy && apps.SelectedItems.Count == 1;
        LayoutPanel.Controls.Add(apps, 0, 3);
        Shown += async (sender, args) => await Populate();
        close.Enabled = false;
    }

    private async Task Populate(string finalMessage = null)
    {
        if (busy) return;
        busy = true;
        close.Enabled = refresh.Enabled = false;
        Status.Text = Locale.Text("Lettura delle risorse di sistema…");
        using (Activity.Begin())
        try
        {
            var running = await Task.Run(() => ReadOpenApps().OrderByDescending(item => item.Memory).ToArray());
            if (IsDisposed) return;
            apps.BeginUpdate();
            try
            {
                apps.Items.Clear();
                foreach (OpenApp app in running)
                {
                    var row = new ListViewItem(app.Title) { Tag = app };
                    row.SubItems.Add(app.Name);
                    row.SubItems.Add(FormatBytes(app.Memory));
                    apps.Items.Add(row);
                }
            }
            finally { apps.EndUpdate(); }
            Status.Text = finalMessage ?? string.Format(Locale.Text("{0} applicazioni con finestra aperta."), apps.Items.Count);
        }
        catch (Exception ex) { if (!IsDisposed) Status.Text = ex.Message; }
        finally
        {
            busy = false;
            if (!IsDisposed) { refresh.Enabled = true; close.Enabled = apps.SelectedItems.Count == 1; }
        }
    }

    internal static List<OpenApp> ReadOpenApps(Func<Process, bool> eligible = null)
    {
        int currentId, currentSession;
        using (Process owner = Process.GetCurrentProcess())
        {
            currentId = owner.Id;
            currentSession = owner.SessionId;
        }
        var windows = new List<OpenApp>();
        foreach (Process process in Process.GetProcesses())
        {
            using (process)
            {
                try
                {
                    if (process.Id == currentId || process.SessionId != currentSession ||
                        process.ProcessName.Equals("explorer", StringComparison.OrdinalIgnoreCase))
                        continue;
                    IntPtr handle = process.MainWindowHandle;
                    if (handle == IntPtr.Zero) continue;
                    string title = process.MainWindowTitle;
                    if (!string.IsNullOrWhiteSpace(title) && (eligible == null || eligible(process)))
                        windows.Add(new OpenApp(process.Id, process.StartTime, process.ProcessName, title,
                            process.WorkingSet64, handle, currentSession));
                }
                catch (InvalidOperationException) { }
                catch (Win32Exception) { }
            }
        }
        return windows;
    }

    private async Task CloseSelected()
    {
        if (busy || apps.SelectedItems.Count != 1) return;
        var app = (OpenApp)apps.SelectedItems[0].Tag;
        if (MessageBox.Show(this, Locale.Text("Chiedere la chiusura di ") + app.Name + "?\n" + app.Title, Text,
            MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            return;
        busy = true;
        close.Enabled = refresh.Enabled = false;
        Status.Text = Locale.Text("Attendo la chiusura. Passa all’app se ti chiede di salvare.");
        string message;
        using (Activity.Begin())
        try
        {
            CloseResult result = await Task.Run(() => RequestClose(app, TimeSpan.FromSeconds(10)));
            message = CloseMessage(result);
        }
        catch (Win32Exception error) { message = Locale.Text("Richiesta di chiusura non riuscita.") + " " + error.Message; }
        finally { busy = false; }
        if (!IsDisposed) await Populate(message);
    }

    internal enum CloseResult { Closed, Open, Gone, Changed, Denied }

    internal static CloseResult RequestClose(OpenApp app, TimeSpan wait)
    {
        using (Process owner = Process.GetCurrentProcess())
        {
            if (app.Pid == owner.Id || app.Session != owner.SessionId || app.Name.Equals("explorer", StringComparison.OrdinalIgnoreCase))
                return CloseResult.Denied;
        }
        try
        {
            using (Process process = Process.GetProcessById(app.Pid))
            {
                if (process.SessionId != app.Session || process.StartTime != app.Started) return CloseResult.Changed;
                if (!OwnsWindow(app)) return CloseResult.Gone;
                const uint closeWindow = 0x0010;
                if (!PostMessageW(app.Window, closeWindow, IntPtr.Zero, IntPtr.Zero))
                    return OwnsWindow(app) ? CloseResult.Denied : CloseResult.Gone;
                var timer = Stopwatch.StartNew();
                while (OwnsWindow(app))
                {
                    if (timer.Elapsed >= wait) return CloseResult.Open;
                    Thread.Sleep(100);
                }
                return CloseResult.Closed;
            }
        }
        catch (ArgumentException) { return CloseResult.Gone; }
        catch (InvalidOperationException) { return CloseResult.Gone; }
    }

    private static string CloseMessage(CloseResult result)
    {
        switch (result)
        {
            case CloseResult.Closed: return Locale.Text("La finestra selezionata è stata chiusa.");
            case CloseResult.Open: return Locale.Text("La finestra è ancora aperta. Controlla se l’app aspetta una conferma o il salvataggio.");
            case CloseResult.Gone: return Locale.Text("La finestra selezionata era già chiusa.");
            case CloseResult.Changed: return Locale.Text("L’app è cambiata. Selezionala di nuovo dall’elenco aggiornato.");
            default: return Locale.Text("Windows non ha accettato la richiesta per questa finestra.");
        }
    }

    private static bool OwnsWindow(OpenApp app)
    {
        uint processId;
        return app.Window != IntPtr.Zero && GetWindowThreadProcessId(app.Window, out processId) != 0 && processId == (uint)app.Pid;
    }

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern bool PostMessageW(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);

    internal sealed class OpenApp
    {
        internal readonly int Pid;
        internal readonly DateTime Started;
        internal readonly string Name, Title;
        internal readonly long Memory;
        internal readonly IntPtr Window;
        internal readonly int Session;

        internal OpenApp(int pid, DateTime started, string name, string title, long memory, IntPtr window, int session)
        {
            Pid = pid;
            Started = started;
            Name = name;
            Title = title;
            Memory = memory;
            Window = window;
            Session = session;
        }
    }
}
