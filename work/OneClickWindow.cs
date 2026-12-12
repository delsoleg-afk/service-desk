// SPDX-License-Identifier: MPL-2.0

using System;
using System.Drawing;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

internal enum OneClickMode { Pulizia, Completo, WinGet }

internal sealed class OneClickWindow : WindowsToolWindow
{
    internal const string CleanLabel = "Pulisci il PC";
    internal const string ButtonLabel = "Sistema e aggiorna il PC";
    internal const string CleanDescription = "Pulisce temporanei, cache e residui Windows. Per Download scegli tu.";
    internal const string CompleteDescription = "Pulisce subito. Quando il PC è inattivo, aggiorna app e driver, verifica Windows e ottimizza la rete.";
    internal const string WinGetLabel = "Aggiorna app con WinGet";
    private static CleanupRun backgroundCleanup;
    internal static Task<string> BackgroundCleanup { get { return backgroundCleanup == null ? null : backgroundCleanup.Completion; } }
    private readonly TextBox report;
    private readonly Button close;
    private bool running;

    private sealed class CleanupRun
    {
        internal volatile string Phase = Locale.Text("Preparazione della pulizia…");
        internal volatile int Percentage = -1;
        internal Task<string> Completion;
        internal readonly BrowserCleanup.CacheOption[] Caches = BrowserCleanup.CacheOptions();

        internal void Report(string phase) { Phase = phase; }
        internal void Count(int completed, int total) { Percentage = total > 0 ? (int)(100L * completed / total) : -1; }
    }

    internal OneClickWindow(Task<string> browserStartup, bool startOnShown = true, OneClickMode mode = OneClickMode.Completo)
        : base(mode == OneClickMode.Pulizia ? CleanLabel : mode == OneClickMode.WinGet ? WinGetLabel : ButtonLabel,
            mode == OneClickMode.Pulizia ? Locale.Text(CleanDescription)
            : mode == OneClickMode.WinGet ? Locale.Text("Segui ricerca, download e installazione delle app. WinGet può richiedere diversi minuti.")
            : Locale.Text(CompleteDescription))
    {
        report = new TextBox
        {
            Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical,
            BackColor = Color.White, AccessibleName = Locale.Text("Resoconto delle operazioni")
        };
        LayoutPanel.Controls.Add(report, 0, 3);
        if (mode == OneClickMode.Completo)
            AddFooterButton(OneClickIdleUpdates.ReportTitle, (sender, args) =>
            {
                using (var updates = new IdleUpdateReportWindow()) updates.ShowDialog(this);
            });
        close = AddFooterButton(Locale.Text("Chiudi"), (sender, args) => Close());
        if (startOnShown) Shown += async (sender, args) => await OptimizeAsync(browserStartup, mode);
    }

    private Task OptimizeAsync(Task<string> browserStartup, OneClickMode mode)
    {
        return mode == OneClickMode.WinGet ? RunOperationAsync(() => ShowWinGetAsync(WinGetUpdates.Start())) :
            RunCleanupWorkflowAsync(() => PrepareAndCleanAsync(browserStartup), mode == OneClickMode.Completo ? (Func<Task>)QueueUpdatesAsync : null);
    }

    private Task RunCleanupWorkflowAsync(Func<Task<bool>> cleanup, Func<Task> queue)
    {
        return RunOperationAsync(async () =>
        {
            if (await cleanup() && !IsDisposed && queue != null) await queue();
        });
    }

    private async Task QueueUpdatesAsync()
    {
        report.AppendText(Locale.Text(OneClickIdleUpdates.ReportTitle) + Environment.NewLine);
        string scheduled = await Task.Run((Func<string>)OneClickIdleUpdates.Queue);
        if (!IsDisposed) report.AppendText(scheduled + Environment.NewLine);
    }

    private async Task RunOperationAsync(Func<Task> work)
    {
        running = true;
        close.Enabled = false;
        try
        {
            await work();
        }
        catch (Exception ex)
        {
            if (!IsDisposed) report.AppendText(ex.Message + Environment.NewLine);
        }
        finally
        {
            if (!IsDisposed)
            {
                running = false;
                close.Enabled = true;
                close.Text = Locale.Text("Chiudi");
                Status.Text = Locale.Text("Operazione terminata. Consulta il resoconto per gli esiti.");
            }
        }
    }

    private async Task<bool> PrepareAndCleanAsync(Task<string> browserStartup)
    {
        var active = backgroundCleanup;
        if (active != null && !active.Completion.IsCompleted)
        {
            await ShowCleanupAsync(active);
            return !IsDisposed;
        }
        var cleanup = new CleanupRun();
        OneClickPreparationWindow.Choices choices;
        Status.Text = Locale.Text("Preparazione della pulizia…");
        using (Activity.Begin()) choices = await Task.Run(() => OneClickPreparationWindow.FindChoices(cleanup.Caches));
        if (IsDisposed) return false;
        MemoryWindow.OpenApp[] selected;
        string downloads;
        if (!OneClickPreparationWindow.TryChoose(this, cleanup.Caches, choices, out selected, out downloads))
        {
            report.AppendText(Locale.Text("Pulizia annullata.") + Environment.NewLine);
            return false;
        }
        if (selected.Length > 0 || choices.Browsers.Length > 0 || choices.BrowserProcesses.Length > 0)
            await RunStep(Locale.Text("Chiusura delle app e dei browser"), () => Task.Run(() =>
                OneClickPreparationWindow.CloseAndReport(selected.Concat(choices.BrowserProcesses), cleanup.Caches)));
        if (IsDisposed) return false;
        cleanup.Completion = CleanAsync(browserStartup, downloads, cleanup);
        backgroundCleanup = cleanup;
        await ShowCleanupAsync(cleanup);
        return !IsDisposed;
    }

    private static async Task<string> CleanAsync(Task<string> browserStartup, string downloads, CleanupRun cleanup)
    {
        var report = new StringBuilder(Locale.Text("File temporanei") + Environment.NewLine);
        try
        {
            cleanup.Report(Locale.Text("Attesa della pulizia automatica dei temporanei…"));
            await AutomaticTempCleanup.StartOnOpen().ConfigureAwait(false);
            report.AppendLine(await Task.Run(() => JunkCleanup.Run(downloads, cleanup.Report, cleanup.Count)).ConfigureAwait(false));
        }
        catch (Exception ex) { report.AppendLine(ex.Message); }
        report.AppendLine().AppendLine(Locale.Text("Cache dei browser"));
        cleanup.Count(0, 0);
        try
        {
            if (browserStartup != null && !browserStartup.IsCompleted)
            {
                cleanup.Report(Locale.Text("Attesa della pulizia automatica delle cache…"));
                await browserStartup.ConfigureAwait(false);
            }
            report.AppendLine(await Task.Run(() => BrowserCleanup.Run(DateTime.MaxValue, true,
                thorough: true, progress: cleanup.Report, options: cleanup.Caches, count: cleanup.Count)).ConfigureAwait(false));
        }
        catch (Exception ex) { report.AppendLine(ex.Message); }
        return report.ToString();
    }

    private async Task ShowCleanupAsync(CleanupRun cleanup)
    {
        if (IsDisposed) return;
        using (var timer = new Timer { Interval = 250 })
        {
            EventHandler tick = (sender, args) =>
            {
                if (IsDisposed) return;
                Status.Text = cleanup.Phase;
                Activity.ReportPercentage(cleanup.Percentage);
            };
            timer.Tick += tick;
            Task step = RunStep(Locale.Text("File temporanei e cache dei browser"), () => cleanup.Completion);
            tick(null, EventArgs.Empty);
            timer.Start();
            await step;
        }
    }

    private async Task ShowWinGetAsync(WinGetUpdates.Session session)
    {
        string header = Locale.Text("Aggiornamenti app con WinGet");
        string prefix = report.Text;
        using (Activity.Begin())
        using (var timer = new Timer { Interval = 250 })
        {
            EventHandler tick = (sender, args) =>
            {
                if (IsDisposed) return;
                int percentage = session.ProgressPercentage;
                Activity.ReportPercentage(percentage);
                Status.Text = Locale.Text("WinGet in corso · ") + session.Elapsed.ToString(@"hh\:mm\:ss") +
                    (percentage >= 0 ? string.Format(Locale.Text(" · Fase corrente {0}%"), percentage) : "") +
                    Locale.Text(" · Attendi qualche minuto per il controllo e l’installazione delle app.");
                string output = prefix + header + Environment.NewLine + session.Snapshot();
                if (report.Text != output)
                {
                    report.Text = output;
                    report.SelectionStart = report.TextLength;
                    report.ScrollToCaret();
                }
            };
            timer.Tick += tick;
            tick(null, EventArgs.Empty);
            timer.Start();
            string outcome = await session.Completion;
            tick(null, EventArgs.Empty);
            if (!IsDisposed)
                report.AppendText(Environment.NewLine + outcome + Environment.NewLine + Environment.NewLine);
        }
    }

    private async Task RunStep(string title, Func<Task<string>> action)
    {
        if (IsDisposed) return;
        Status.Text = title + Locale.Text(" in corso.");
        report.AppendText(title + Environment.NewLine);
        string detail;
        try { using (Activity.Begin()) detail = await action(); }
        catch (Exception ex) { detail = ex.Message; }
        if (!IsDisposed)
            report.AppendText(detail.Replace("\r\n", "\n").Replace("\n", Environment.NewLine) +
                Environment.NewLine + Environment.NewLine);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (running && e.CloseReason == CloseReason.UserClosing) e.Cancel = true;
        base.OnFormClosing(e);
    }
}
