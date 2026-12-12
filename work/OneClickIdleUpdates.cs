// SPDX-License-Identifier: MPL-2.0

using System;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Net.NetworkInformation;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

internal static class OneClickIdleUpdates
{
    internal const string Argument = "--one-click-idle";
    internal const string DriversArgument = "--driver-idle";
    internal const string DriverSetting = "Aggiorna automaticamente i driver quando il PC è inattivo";
    internal const string DriverWaiting = "Driver automatici attivi. Il controllo parte con il PC inattivo, collegato alla corrente e alla rete.";
    internal const string ReportTitle = "Stato aggiornamenti";
    internal const string UpdateNowLabel = "Aggiorna ora";
    internal const string UpdateNowDescription = "Avvia subito gli aggiornamenti di app, Windows e driver compatibili.";
    internal const string Waiting = "Aggiornamenti in coda. Partiranno dopo almeno 5 minuti di inattività, con corrente e rete disponibili.";
    private const string Key = @"Software\InfoAzi\Cleaner\OneClickIdle";
    private const int FileNotFound = unchecked((int)0x80070002);
    private const int IdleThreshold = 5 * 60 * 1000;
    private const int ReadyForApps = 1, ReadyForMaintenance = 2, Finished = 0;
    internal static Task<string> ManualOperation { get; private set; }

    [StructLayout(LayoutKind.Sequential)]
    private struct LastInput
    {
        internal uint Size, Tick;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetLastInputInfo(ref LastInput input);

    internal static bool Eligible(uint idleMilliseconds, PowerLineStatus power, bool connected)
    {
        return idleMilliseconds >= IdleThreshold && power == PowerLineStatus.Online && connected;
    }

    private static bool IsIdle()
    {
        var input = new LastInput { Size = (uint)Marshal.SizeOf(typeof(LastInput)) };
        return GetLastInputInfo(ref input) && Eligible(unchecked((uint)Environment.TickCount - input.Tick),
            SystemInformation.PowerStatus.PowerLineStatus, NetworkInterface.GetIsNetworkAvailable());
    }

    private static string InstalledPath()
    {
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            "InfoAzi", "Cleaner", "InfoAzi Cleaner.exe");
    }

    private static bool IsInstalled(string executable)
    {
        return string.Equals(Assembly.GetExecutingAssembly().Location, executable, StringComparison.OrdinalIgnoreCase);
    }

    private static string TaskName(string sid) { return "InfoAzi One Click Idle " + sid; }
    private static string DriverTaskName(string sid) { return "InfoAzi Driver Idle " + sid; }

    private static dynamic ConnectScheduler()
    {
        dynamic scheduler = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service", true));
        scheduler.Connect();
        return scheduler;
    }

    private static dynamic FindTask(dynamic folder, string name)
    {
        try { return folder.GetTask(name); }
        catch (FileNotFoundException) { return null; }
        catch (COMException error) { if (error.ErrorCode != FileNotFound) throw; return null; }
    }

    private static void RegisterTask(dynamic scheduler, dynamic folder, string name, string sid, bool drivers)
    {
        string executable = InstalledPath();
        dynamic definition = scheduler.NewTask(0);
        definition.RegistrationInfo.Author = "InfoAzi";
        definition.RegistrationInfo.Description = Locale.Text(drivers ? DriverSetting :
            "Completa gli aggiornamenti richiesti da Service Desk quando il PC è inattivo.");
        definition.Principal.UserId = sid;
        definition.Principal.LogonType = 3; // Interactive token.
        definition.Principal.RunLevel = 1; // Highest available.
        definition.Settings.AllowDemandStart = false;
        definition.Settings.StartWhenAvailable = true;
        definition.Settings.DisallowStartIfOnBatteries = true;
        definition.Settings.StopIfGoingOnBatteries = false;
        definition.Settings.WakeToRun = false;
        definition.Settings.MultipleInstances = 2; // Ignore a new run while one is already running.
        dynamic trigger = definition.Triggers.Create(1); // Time trigger.
        trigger.StartBoundary = DateTime.Now.AddMinutes(1).ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture);
        trigger.Repetition.Interval = drivers ? "PT15M" : "PT2M";
        dynamic action = definition.Actions.Create(0); // Executable.
        action.Path = executable;
        action.Arguments = drivers ? DriversArgument : Argument;
        action.WorkingDirectory = Path.GetDirectoryName(executable);
        folder.RegisterTaskDefinition(name, definition, 6, sid, null, 3, null); // Create or update.
    }

    internal static bool AutomaticDriversEnabled()
    {
        using (var key = Registry.CurrentUser.OpenSubKey(Key))
            return key != null && Equals(key.GetValue("AutomaticDrivers"), 1);
    }

    internal static void SetAutomaticDrivers(bool enabled)
    {
        if (!IsInstalled(InstalledPath()))
            throw new InvalidOperationException(Locale.Text("Installa Service Desk per pianificare gli aggiornamenti."));
        string sid = BackupEngine.AccountId();
        string name = DriverTaskName(sid);
        dynamic scheduler = ConnectScheduler();
        dynamic folder = scheduler.GetFolder("\\");
        using (var key = Registry.CurrentUser.CreateSubKey(Key))
        {
            if (enabled)
            {
                RegisterTask(scheduler, folder, name, sid, true);
                try { key.SetValue("AutomaticDrivers", 1, RegistryValueKind.DWord); }
                catch { folder.DeleteTask(name, 0); throw; }
            }
            else
            {
                key.DeleteValue("AutomaticDrivers", false);
                dynamic task = FindTask(folder, name);
                if (task != null) task.Enabled = false;
            }
        }
    }

    internal static string ReadDriverReport()
    {
        using (var key = Registry.CurrentUser.OpenSubKey(Key))
            return key == null ? "" : key.GetValue("AutomaticDriverReport", "").ToString();
    }

    internal static string Queue()
    {
        string executable = InstalledPath();
        if (!IsInstalled(executable))
            throw new InvalidOperationException(Locale.Text("Installa Service Desk per pianificare gli aggiornamenti."));

        string sid = BackupEngine.AccountId();
        using (var gate = new Mutex(false, @"Global\InfoAziOneClick-" + sid))
        {
            if (!BackupEngine.TryEnter(gate)) return Locale.Text("Aggiornamenti già in coda o in corso.");
            try
            {
                string name = TaskName(sid);
                dynamic scheduler = ConnectScheduler();
                dynamic folder = scheduler.GetFolder("\\");
                dynamic existing = FindTask(folder, name);
                if (existing != null && (bool)existing.Enabled && ReadStep() != Finished)
                    return Locale.Text("Aggiornamenti già in coda o in corso.");

                RegisterTask(scheduler, folder, name, sid, false);
                try
                {
                    WriteReport(Locale.Text(Waiting), "");
                    SetStep(ReadyForApps);
                }
                catch
                {
                    folder.DeleteTask(name, 0);
                    throw;
                }
                return Locale.Text(Waiting);
            }
            finally { gate.ReleaseMutex(); }
        }
    }

    internal static void Run(bool drivers = false)
    {
        if (!IsInstalled(InstalledPath()) || !Environment.UserInteractive || !AdminStartup.CanRun(false)) return;
        try
        {
            if (!IsIdle()) return;
            string sid = BackupEngine.AccountId();
            using (var gate = new Mutex(false, @"Global\InfoAziOneClick-" + sid))
            {
                if (!BackupEngine.TryEnter(gate)) return;
                try
                {
                    if (drivers) RunAutomaticDrivers();
                    else RunPending(TaskName(sid));
                }
                finally { gate.ReleaseMutex(); }
            }
        }
        catch (Exception error) { Trace.TraceWarning("InfoAzi idle updates: {0}", error.Message); }
    }

    private static void RunAutomaticDrivers()
    {
        if (!AutomaticDriversEnabled() || !IsIdle()) return;
        using (var key = Registry.CurrentUser.CreateSubKey(Key))
        {
            DateTime now = DateTime.UtcNow;
            long last = (long)key.GetValue("LastAutomaticDriverCheck", 0L);
            long fileTime = now.ToFileTimeUtc();
            if (last > fileTime - TimeSpan.TicksPerDay && last <= fileTime) return;
            key.SetValue("LastAutomaticDriverCheck", fileTime, RegistryValueKind.QWord);
            string report = WindowsMaintenance.Start(MaintenanceMode.DriverAutomatici).GetAwaiter().GetResult();
            if (report.Length > 60000) report = report.Substring(report.Length - 60000);
            key.SetValue("AutomaticDriverReport", DateTime.Now.ToString("g", CultureInfo.CurrentCulture) +
                Environment.NewLine + report);
        }
    }

    internal static Task<string> StartNow()
    {
        if (ManualOperation == null || ManualOperation.IsCompleted)
            ManualOperation = Task.Run(() =>
            {
                try { return RunNow(); }
                catch (Exception error) { return error.GetBaseException().Message; }
            });
        return ManualOperation;
    }

    private static string RunNow()
    {
        if (!NetworkInterface.GetIsNetworkAvailable())
            return Locale.Text("Collegati a Internet per avviare gli aggiornamenti.");
        string sid = BackupEngine.AccountId();
        using (var gate = new Mutex(false, @"Global\InfoAziOneClick-" + sid))
        {
            if (!BackupEngine.TryEnter(gate)) return Locale.Text("Aggiornamenti già in coda o in corso.");
            try
            {
                RunSteps(ReadStep() == ReadyForMaintenance ? ReadyForMaintenance : ReadyForApps, () => true);
                try
                {
                    dynamic folder = ConnectScheduler().GetFolder("\\");
                    string name = TaskName(sid);
                    if (FindTask(folder, name) != null) folder.DeleteTask(name, 0);
                }
                catch (Exception error) { Trace.TraceWarning("InfoAzi idle update task cleanup: {0}", error.Message); }
                return null;
            }
            finally { gate.ReleaseMutex(); }
        }
    }

    private static void RunPending(string name)
    {
        int step = ReadStep();
        if (step != ReadyForApps && step != ReadyForMaintenance) return;
        dynamic folder = ConnectScheduler().GetFolder("\\");
        dynamic task = FindTask(folder, name);
        if (task == null || !(bool)task.Enabled || !IsIdle()) return;
        if (RunSteps(step, IsIdle)) folder.DeleteTask(name, 0);
    }

    private static bool RunSteps(int step, Func<bool> canContinue)
    {
        string apps = step == ReadyForMaintenance ? ReadReport()[1] : "";
        try
        {
            if (step == ReadyForApps)
            {
                string stage = Locale.Text("Aggiornamenti app con WinGet");
                WriteReport(stage, "");
                var session = WinGetUpdates.Start();
                while (!session.Completion.Wait(TimeSpan.FromSeconds(3)))
                    WriteReport(stage + " · " + session.Elapsed.ToString(@"hh\:mm\:ss"), session.Snapshot());
                apps = stage + Environment.NewLine + session.Snapshot() + Environment.NewLine + session.Completion.Result;
                WriteReport(Locale.Text(Waiting), apps);
                SetStep(ReadyForMaintenance);
            }
            if (!canContinue()) return false;
            string title = Locale.Text("Protezione sistema, manutenzione e driver");
            string prefix = apps + Environment.NewLine + Environment.NewLine + title;
            var clock = Stopwatch.StartNew();
            WriteReport(title, prefix);
            var maintenance = WindowsMaintenance.Start(MaintenanceMode.AggiornamentiOneClick);
            while (!maintenance.Wait(TimeSpan.FromSeconds(3)))
                WriteReport(WindowsMaintenance.DescribeProgress(clock.Elapsed), prefix);
            WriteReport(Locale.Text("Aggiornamenti terminati. Consulta il resoconto per gli esiti."),
                prefix + Environment.NewLine + maintenance.Result);
        }
        catch (Exception error)
        {
            WriteReport(Locale.Text("Aggiornamenti interrotti. Consulta il resoconto per i dettagli."),
                apps + Environment.NewLine + error.GetBaseException().Message);
        }
        SetStep(Finished);
        return true;
    }

    private static int ReadStep()
    {
        using (var key = Registry.CurrentUser.OpenSubKey(Key))
            return key == null ? Finished : (int)key.GetValue("Step", Finished);
    }

    private static void SetStep(int step)
    {
        using (var key = Registry.CurrentUser.CreateSubKey(Key))
            key.SetValue("Step", step, RegistryValueKind.DWord);
    }

    private static void WriteReport(string status, string report)
    {
        const int reportLimit = 64000;
        if (report.Length > reportLimit) report = report.Substring(report.Length - reportLimit);
        // A single value lets the viewer read a consistent stage and report.
        using (var key = Registry.CurrentUser.CreateSubKey(Key))
            key.SetValue("Report", status + "\n" + DateTime.Now.ToString("g", CultureInfo.CurrentCulture) +
                Environment.NewLine + report,
                RegistryValueKind.String);
    }

    internal static string[] ReadReport()
    {
        string value;
        using (var key = Registry.CurrentUser.OpenSubKey(Key))
            value = key == null ? "" : key.GetValue("Report", "").ToString();
        int separator = value.IndexOf('\n');
        return separator >= 0 ? new[] { value.Substring(0, separator), value.Substring(separator + 1) } :
            new[] { Locale.Text("Nessuna operazione di aggiornamento pianificata."), "" };
    }
}

internal sealed class IdleUpdateReportWindow : WindowsToolWindow
{
    private readonly TextBox report;
    private readonly System.Windows.Forms.Timer refresh;
    private readonly Button updateNow;
    private string manualMessage;

    internal IdleUpdateReportWindow(bool startImmediately = false) : base(OneClickIdleUpdates.ReportTitle,
        Locale.Text("Segui le fasi e gli esiti degli aggiornamenti. WinGet e la manutenzione di Windows possono richiedere alcuni minuti."))
    {
        report = new TextBox
        {
            Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical,
            BackColor = Color.White, AccessibleName = Locale.Text("Resoconto delle operazioni")
        };
        LayoutPanel.Controls.Add(report, 0, 3);
        updateNow = AddButton(OneClickIdleUpdates.UpdateNowLabel, async (sender, args) => await RunNowAsync(), primary: true);
        AddFooterButton(Locale.Text("Chiudi"), (sender, args) => Close());
        refresh = new System.Windows.Forms.Timer { Interval = 2000 };
        refresh.Tick += (sender, args) => RefreshReport();
        if (startImmediately) Shown += async (sender, args) => await RunNowAsync();
        RefreshReport();
        refresh.Start();
    }

    private async Task RunNowAsync()
    {
        manualMessage = null;
        Task<string> operation = OneClickIdleUpdates.StartNow();
        RefreshReport();
        manualMessage = await operation;
        if (!IsDisposed) RefreshReport();
    }

    private void RefreshReport()
    {
        try
        {
            string[] snapshot = OneClickIdleUpdates.ReadReport();
            Task<string> operation = OneClickIdleUpdates.ManualOperation;
            bool running = operation != null && !operation.IsCompleted;
            updateNow.Enabled = !running;
            Activity.SetActive(running);
            Status.Text = manualMessage ?? snapshot[0];
            if (report.Text != snapshot[1]) report.Text = snapshot[1];
        }
        catch (Exception error) { Status.Text = error.Message; }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && refresh != null) refresh.Dispose();
        base.Dispose(disposing);
    }
}
