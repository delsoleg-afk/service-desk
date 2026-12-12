// SPDX-License-Identifier: MPL-2.0

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.Principal;
using System.Windows.Forms;
using Microsoft.Win32.SafeHandles;

internal sealed class OneClickPreparationWindow : WindowsToolWindow
{
    private const uint TokenQuery = 0x0008;
    private static readonly string WindowsFolder =
        Environment.GetFolderPath(Environment.SpecialFolder.Windows).TrimEnd(Path.DirectorySeparatorChar) +
        Path.DirectorySeparatorChar;
    private readonly ListView apps;
    private readonly CheckBox emptyDownloads;
    private readonly string downloadsFolder;

    internal sealed class Choices
    {
        internal readonly MemoryWindow.OpenApp[] Apps, BrowserProcesses;
        internal readonly string Downloads;
        internal readonly string[] Browsers;

        internal Choices(MemoryWindow.OpenApp[] apps, string downloads, string[] browsers, MemoryWindow.OpenApp[] browserProcesses)
        {
            Apps = apps;
            Downloads = downloads;
            Browsers = browsers;
            BrowserProcesses = browserProcesses;
        }
    }

    internal OneClickPreparationWindow(MemoryWindow.OpenApp[] available, string downloads,
        string[] browsers, Func<string[]> findOpen) : base(Locale.Text("Prima di iniziare"), "")
    {
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(920, available.Length == 0 ? 440 : 640);
        MinimumSize = new Size(700, available.Length == 0 ? 385 : 505);
        downloadsFolder = downloads;
        bool force = available.Length != 0 || browsers.Length != 0;
        var proceed = AddFooterButton(Locale.Text(force ? "Forza chiusura e pulisci" : "Continua la pulizia"),
            (sender, args) => DialogResult = DialogResult.OK, true);
        var cancel = AddFooterButton(Locale.Text("Annulla"), (sender, args) => DialogResult = DialogResult.Cancel);
        CancelButton = cancel;

        var body = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4 };
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        body.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        body.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        body.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        body.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var browserOptions = new FlowLayoutPanel
        {
            Dock = DockStyle.Top, AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false
        };
        if (browsers.Length > 0)
        {
            var browserLabel = new Label
            {
                Font = CleanerTheme.Semibold, AutoSize = true,
                AccessibleName = Locale.Text("Browser aperti")
            };
            Action<string[]> showBrowsers = open => browserLabel.Text = open.Length == 0
                ? Locale.Text("Tutti i browser selezionati sono chiusi.")
                : Locale.Text("Browser aperti: ") + string.Join(", ", open);
            showBrowsers(browsers);
            var browserRow = new FlowLayoutPanel
            { AutoSize = true, WrapContents = true, MaximumSize = new Size(610, 0) };
            browserLabel.Margin = new Padding(0, 8, 10, 4);
            browserRow.Controls.Add(browserLabel);
            var retry = new CleanerButton(Locale.Text("Ricontrolla"));
            retry.Click += (sender, args) => showBrowsers(findOpen());
            browserRow.Controls.Add(retry);
            browserOptions.Controls.Add(browserRow);
            browserOptions.Controls.Add(new Label
            {
                Text = Locale.Text("I browser elencati possono essere chiusi anche se sono in background. Le cache ancora in uso saranno saltate."),
                AutoSize = true, MaximumSize = new Size(600, 0)
            });
            body.Controls.Add(browserOptions, 0, 0);
        }

        emptyDownloads = new CheckBox
        {
            Text = Locale.Text("Svuota Download definitivamente, inclusi i file personali"),
            AutoSize = true, Margin = new Padding(3, 8, 3, 8), AccessibleDescription = downloads
        };
        if (downloads != null)
        {
            var downloadsOptions = new TableLayoutPanel
                { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 1, RowCount = 2 };
            downloadsOptions.Controls.Add(emptyDownloads, 0, 0);
            var path = new TextBox
            {
                Text = downloads, Dock = DockStyle.Fill, ReadOnly = true,
                AccessibleName = Locale.Text("Percorso"), Margin = new Padding(21, 0, 3, 10)
            };
            CleanerTheme.StyleData(path);
            WrapPath(path);
            downloadsOptions.Controls.Add(path, 0, 1);
            body.Controls.Add(downloadsOptions, 0, 1);
        }

        apps = new ListView
        {
            Dock = DockStyle.Fill, View = View.Details, CheckBoxes = true, FullRowSelect = true,
            AccessibleName = Locale.Text("Applicazioni aperte che puoi scegliere di chiudere")
        };
        apps.Columns.Add(Locale.Text("Applicazione"), 175);
        apps.Columns.Add(Locale.Text("Finestra"), 425);
        apps.Resize += (sender, args) =>
        {
            apps.Columns[0].Width = Math.Max(90, apps.ClientSize.Width / 4);
            apps.Columns[1].Width = Math.Max(130, apps.ClientSize.Width -
                apps.Columns[0].Width - SystemInformation.VerticalScrollBarWidth - 6);
        };
        foreach (var app in available.OrderBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            var row = new ListViewItem(app.Name) { Tag = app };
            row.SubItems.Add(app.Title);
            apps.Items.Add(row);
            row.Checked = true;
        }
        if (force)
            body.Controls.Add(new Label
            {
                Text = Locale.Text("Salva il lavoro prima di proseguire. La chiusura forzata può perdere le modifiche non salvate. Puoi deselezionare le app da lasciare aperte."),
                AutoSize = true, MaximumSize = new Size(640, 0), Margin = new Padding(3, 7, 3, 6)
            }, 0, 2);
        if (available.Length > 0)
        {
            CleanerTheme.StyleData(apps);
            body.Controls.Add(apps, 0, 3);
        }
        LayoutPanel.Controls.Add(body, 0, 3);
        FitBodyToContent(() => body.GetRowHeights().Take(3).Sum() +
            (available.Length == 0 ? CleanerTheme.Scale(12) :
                CleanerTheme.Scale(30) + Math.Min(9, Math.Max(3, available.Length)) * CleanerTheme.Body.Height));
        Shown += (sender, args) => (force ? cancel : proceed).Focus();
    }

    internal static Choices FindChoices(BrowserCleanup.CacheOption[] caches)
    {
        var browserProcesses = FindBrowserProcesses(caches);
        return new Choices(MemoryWindow.ReadOpenApps(process =>
                !BrowserCleanup.IsSupportedProcess(process.ProcessName) && IsEligible(process)).ToArray(),
            JunkCleanup.AvailableDownloadsFolder(), BrowserNames(caches, browserProcesses), browserProcesses);
    }

    internal static string[] BrowserNames(BrowserCleanup.CacheOption[] caches, MemoryWindow.OpenApp[] browserProcesses)
    {
        string[] open = BrowserCleanup.OpenBrowsers(caches);
        return open.Length > 0 ? open : browserProcesses.Select(process => process.Name).Distinct().ToArray();
    }

    internal static MemoryWindow.OpenApp[] FindBrowserProcesses(BrowserCleanup.CacheOption[] caches)
    {
        var found = new List<MemoryWindow.OpenApp>();
        if (caches.Length == 0) return found.ToArray();
        foreach (Process process in Process.GetProcesses())
        {
            using (process)
            try
            {
                if (BrowserCleanup.IsSelectedProcess(caches, process) && IsEligible(process))
                    found.Add(new MemoryWindow.OpenApp(process.Id, process.StartTime, process.ProcessName,
                        "", 0, IntPtr.Zero, process.SessionId));
            }
            catch (InvalidOperationException) { }
            catch (Win32Exception) { }
        }
        // Close parent browser processes first so they cannot relaunch their workers.
        return found.OrderBy(app => app.Started).ThenBy(app => app.Pid).ToArray();
    }

    internal static bool TryChoose(IWin32Window owner, BrowserCleanup.CacheOption[] caches,
        Choices choices, out MemoryWindow.OpenApp[] selected, out string downloadsToEmpty)
    {
        selected = new MemoryWindow.OpenApp[0];
        downloadsToEmpty = null;
        if (choices.Apps.Length == 0 && choices.Browsers.Length == 0 && choices.BrowserProcesses.Length == 0 && choices.Downloads == null) return true;
        using (var dialog = new OneClickPreparationWindow(choices.Apps, choices.Downloads, choices.Browsers,
            () => BrowserCleanup.OpenBrowsers(caches)))
        {
            if (dialog.ShowDialog(owner) != DialogResult.OK) return false;
            selected = dialog.Selection();
            downloadsToEmpty = dialog.DownloadsToEmpty;
            return true;
        }
    }

    internal string DownloadsToEmpty { get { return emptyDownloads.Checked ? downloadsFolder : null; } }

    internal MemoryWindow.OpenApp[] Selection()
    {
        return apps.CheckedItems.Cast<ListViewItem>().Select(item => (MemoryWindow.OpenApp)item.Tag).ToArray();
    }

    internal static bool IsEligible(Process process)
    {
        using (Process current = Process.GetCurrentProcess())
            if (process.Id == current.Id || process.SessionId == 0 || process.SessionId != current.SessionId) return false;
        string name = process.ProcessName;
        if (name.Equals("explorer", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith("InfoAzi", StringComparison.OrdinalIgnoreCase)) return false;
        IntPtr handle = process.Handle;
        bool critical;
        if (!IsProcessCritical(handle, out critical) || critical ||
            process.MainModule.FileName.StartsWith(WindowsFolder, StringComparison.OrdinalIgnoreCase))
            return false;
        SafeAccessTokenHandle token;
        if (!OpenProcessToken(handle, TokenQuery, out token)) return false;
        try
        {
            using (token)
            using (var target = new WindowsIdentity(token.DangerousGetHandle()))
            using (var current = WindowsIdentity.GetCurrent())
                return current.User.Equals(target.User);
        }
        catch (SecurityException) { return false; }
    }

    internal static string CloseSelected(IEnumerable<MemoryWindow.OpenApp> selection)
    {
        var deadline = Stopwatch.StartNew();
        return string.Join(Environment.NewLine, selection.Select(app => CloseApp(app, deadline)).Distinct());
    }

    internal static string CloseAndReport(IEnumerable<MemoryWindow.OpenApp> selected, BrowserCleanup.CacheOption[] caches)
    {
        string closed = CloseSelected(selected);
        string[] remaining = BrowserCleanup.OpenBrowsers(caches);
        if (remaining.Length == 0) return closed.Length > 0 ? closed : Locale.Text("Nessuna app da chiudere.");
        string skipped = string.Format(Locale.Text("Cache saltate, browser ancora in esecuzione: {0}."), string.Join(", ", remaining));
        return closed.Length > 0 ? closed + Environment.NewLine + skipped : skipped;
    }

    private static string CloseApp(MemoryWindow.OpenApp app, Stopwatch deadline)
    {
        try
        {
            using (Process process = Process.GetProcessById(app.Pid))
            {
                bool browser = app.Window == IntPtr.Zero;
                if (process.SessionId != app.Session || process.StartTime != app.Started ||
                    !process.ProcessName.Equals(app.Name, StringComparison.OrdinalIgnoreCase) || !IsEligible(process) ||
                    (browser ? !BrowserCleanup.IsSupportedProcess(app.Name) : process.MainWindowHandle != app.Window))
                    return app.Name + Locale.Text(" — app cambiata o non più disponibile.");
                if (!TerminateProcess(process.Handle, 1)) throw new Win32Exception();
                int remaining = Math.Max(0, 3500 - (int)deadline.ElapsedMilliseconds);
                return app.Name + (process.WaitForExit(remaining) ? Locale.Text(" — app chiusa.") : Locale.Text(" — chiusura in attesa."));
            }
        }
        catch (ArgumentException) { return app.Name + Locale.Text(" — app già chiusa."); }
        catch (InvalidOperationException) { return app.Name + Locale.Text(" — app non più disponibile."); }
        catch (Win32Exception ex) { return app.Name + Locale.Text(" — chiusura non riuscita. ") + ex.Message; }
    }

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern bool IsProcessCritical(IntPtr processHandle, out bool critical);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern bool TerminateProcess(IntPtr processHandle, uint exitCode);

    [DllImport("advapi32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern bool OpenProcessToken(IntPtr processHandle, uint desiredAccess, out SafeAccessTokenHandle token);
}
