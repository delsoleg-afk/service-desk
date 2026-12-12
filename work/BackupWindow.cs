// SPDX-License-Identifier: MPL-2.0

using System;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

internal sealed class BackupWindow : WindowsToolWindow
{
    internal const string ToolTitle = "Backup";
    private readonly ListBox sources;
    private readonly TextBox destination, results;
    private readonly ComboBox frequency, weekday;
    private readonly DateTimePicker time;
    private readonly CheckBox onSignIn, ejectAfterCopy, managedUsb;
    private readonly Timer watch;
    private readonly TabControl tabs;
    private readonly TabPage planPage, schedulePage, reportPage;
    private BackupEngine.Destination loadedDestination;
    private string loadedDestinationText;
    private bool busy, refreshing, backupRunning;
    private static string NameForTask(bool manual)
    {
        return "InfoAzi Backup " + (manual ? "manuale " : "") + BackupEngine.AccountId();
    }

    internal BackupWindow(bool loadOnShown = true) : base(ToolTitle,
        Locale.Text("Scegli cosa salvare e dove. Avvia il backup ora oppure imposta quando ripeterlo."))
    {
        ClientSize = new Size(1020, 690);
        MinimumSize = new Size(735, 565);
        tabs = new TabControl { Dock = DockStyle.Fill, Margin = new Padding(0) };
        planPage = new TabPage(Locale.Text("Piano di backup")) { BackColor = CleanerTheme.Window, ForeColor = CleanerTheme.Text };
        schedulePage = new TabPage(Locale.Text("Pianificazione")) { BackColor = CleanerTheme.Window, ForeColor = CleanerTheme.Text };
        reportPage = new TabPage(Locale.Text("Ultimo esito")) { BackColor = CleanerTheme.Window, ForeColor = CleanerTheme.Text };
        var plan = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5, Padding = new Padding(12, 7, 12, 7) };
        plan.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        plan.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        plan.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        for (int row = 2; row < 5; row++) plan.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var sourceActions = ActionRow();
        var targetActions = ActionRow();
        targetActions.Margin = new Padding(0, 6, 0, 2);
        var schedule = ActionRow();
        sources = new ListBox
        {
            AccessibleName = Locale.Text("File e cartelle di origine"), Dock = DockStyle.Fill, HorizontalScrollbar = true,
            IntegralHeight = false, SelectionMode = SelectionMode.MultiExtended
        };
        AddSource(new BackupEngine.Origin(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory)));
        AddSource(new BackupEngine.Origin(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)));
        sourceActions.Controls.Add(FieldLabel(Locale.Text("File e cartelle di origine")));
        AddAction(sourceActions, Locale.Text("Sfoglia origine"), (sender, args) => BrowseSource(-1));
        var edit = AddAction(sourceActions, Locale.Text("Modifica origine"), (sender, args) => BrowseSource(sources.SelectedIndex));
        var remove = AddAction(sourceActions, Locale.Text("Rimuovi dalla lista"), (sender, args) =>
        {
            foreach (int index in sources.SelectedIndices.Cast<int>().OrderByDescending(i => i).ToArray())
                sources.Items.RemoveAt(index);
        });
        edit.Enabled = remove.Enabled = false;
        sources.SelectedIndexChanged += (sender, args) =>
        {
            edit.Enabled = sources.SelectedItems.Count == 1;
            remove.Enabled = sources.SelectedItems.Count > 0;
        };
        sources.DoubleClick += (sender, args) =>
        {
            if (!busy && sources.SelectedItems.Count == 1) BrowseSource(sources.SelectedIndex);
        };
        destination = new TextBox
        {
            Dock = DockStyle.Fill, AccessibleName = Locale.Text("Cartella di destinazione"), Margin = new Padding(3, 0, 3, 8)
        };
        CleanerTheme.StyleData(destination);
        targetActions.Controls.Add(FieldLabel(Locale.Text("Destinazione")));
        AddAction(targetActions, Locale.Text("Sfoglia destinazione"), (sender, args) =>
        {
            using (var choice = new BackupFolderBrowser(destination.Text.Trim(), true))
                if (choice.ShowDialog(this) == DialogResult.OK)
                {
                    loadedDestination = null;
                    destination.Text = choice.SelectedPath;
                }
        });
        AddAction(targetActions, Locale.Text("Rileva disco esterno"), async (sender, args) => await DetectDestination());
        AddAction(targetActions, Locale.Text("Espelli USB"), async (sender, args) => await EjectNow());
        ejectAfterCopy = new CheckBox
        {
            Text = Locale.Text("Espelli il disco USB dopo un backup riuscito"),
            AutoSize = true, Margin = new Padding(3, 2, 0, 6)
        };
        schedule.Controls.Add(FieldLabel(Locale.Text("Frequenza")));
        frequency = Pick(Locale.Text("Frequenza del backup"), 145, Locale.Text("Ogni giorno"), Locale.Text("Ogni settimana"));
        weekday = Pick(Locale.Text("Giorno della settimana"), 122,
            Locale.Text("Domenica"), Locale.Text("Lunedì"), Locale.Text("Martedì"), Locale.Text("Mercoledì"), Locale.Text("Giovedì"), Locale.Text("Venerdì"), Locale.Text("Sabato"));
        frequency.SelectedIndexChanged += (sender, args) => weekday.Enabled = frequency.SelectedIndex == 1;
        frequency.SelectedIndex = 0;
        weekday.SelectedIndex = 1;
        weekday.Enabled = false;
        schedule.Controls.Add(frequency);
        schedule.Controls.Add(weekday);
        schedule.Controls.Add(FieldLabel(Locale.Text("Ora")));
        time = new DateTimePicker
        {
            Format = DateTimePickerFormat.Custom, CustomFormat = "HH:mm", Value = DateTime.Today.AddHours(19),
            ShowUpDown = true, Width = 85, AccessibleName = Locale.Text("Ora del backup"), Margin = new Padding(0, 7, 7, 4)
        };
        schedule.Controls.Add(time);
        onSignIn = new CheckBox
        {
            Text = Locale.Text("Esegui anche all’accesso a Windows"), Checked = true, AutoSize = true, Margin = new Padding(0, 6, 0, 8)
        };
        managedUsb = new CheckBox
        {
            Text = Locale.Text("Disco USB online a inizio backup, offline alla fine"),
            AutoSize = true, Margin = new Padding(0, 6, 0, 8)
        };
        managedUsb.CheckedChanged += (sender, args) => ejectAfterCopy.Enabled = !managedUsb.Checked;
        AddFooterButton(Locale.Text("Avvia ora"), async (sender, args) => await SaveOrRun(true), true);
        AddFooterButton(Locale.Text("Salva pianificazione"), async (sender, args) => await SaveOrRun(false));
        AddFooterButton(Locale.Text("Sospendi"), async (sender, args) => await SuspendAsync());
        AddFooterButton(Locale.Text("Aggiorna esito"), async (sender, args) =>
        {
            tabs.SelectedTab = reportPage;
            await RefreshAsync();
        });
        AddFooterButton(Locale.Text("Cronologia e ripristino"), (sender, args) =>
        {
            string path = destination.Text.Trim();
            var saved = path == loadedDestinationText ? loadedDestination : null;
            using (var history = new BackupHistoryWindow(path, saved)) history.ShowDialog(this);
        });
        results = new TextBox
        {
            Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, AccessibleName = Locale.Text("Ultimo esito del backup"),
            ScrollBars = ScrollBars.Vertical, Text = Locale.Text("In attesa della prima esecuzione.")
        };
        plan.Controls.Add(sourceActions, 0, 0);
        plan.Controls.Add(sources, 0, 1);
        plan.Controls.Add(targetActions, 0, 2);
        plan.Controls.Add(destination, 0, 3);
        plan.Controls.Add(ejectAfterCopy, 0, 4);
        CleanerTheme.StyleData(sources);
        CleanerTheme.StyleData(results);
        planPage.Controls.Add(plan);
        var scheduleDetails = new TableLayoutPanel { Dock = DockStyle.Top, ColumnCount = 1,
            AutoSize = true, Padding = new Padding(12, 10, 12, 8) };
        scheduleDetails.Controls.Add(FieldLabel(Locale.Text("Scegli quando eseguire il backup automatico, poi salva la pianificazione.")));
        scheduleDetails.Controls.Add(schedule);
        scheduleDetails.Controls.Add(onSignIn);
        scheduleDetails.Controls.Add(managedUsb);
        scheduleDetails.Controls.Add(FieldLabel(Locale.Text("Lascia collegato un disco USB dedicato al backup.")));
        scheduleDetails.Controls.Add(FieldLabel(Locale.Text("Shadow Copy è automatica per le origini locali NTFS compatibili.")));
        schedulePage.Controls.Add(scheduleDetails);
        reportPage.Padding = new Padding(12);
        reportPage.Controls.Add(results);
        tabs.TabPages.Add(planPage);
        tabs.TabPages.Add(schedulePage);
        tabs.TabPages.Add(reportPage);
        LayoutPanel.Controls.Add(tabs, 0, 3);
        watch = new Timer { Interval = 1300 };
        watch.Tick += async (sender, args) => await RefreshAsync(showActivity: false);
        Disposed += (sender, args) => watch.Dispose();
        if (loadOnShown) Shown += async (sender, args) =>
        {
            Activity.SetActive(true);
            Status.Text = Locale.Text("Lettura del piano di backup…");
            try { await LoadPlanAsync(); }
            catch (Exception ex) { if (!IsDisposed) Status.Text = ex.Message; }
            finally { if (!IsDisposed) Activity.SetActive(busy || backupRunning); }
        };
    }

    private async Task EjectNow()
    {
        if (busy) return;
        string target = destination.Text.Trim();
        var existing = target == loadedDestinationText ? loadedDestination : null;
        if (MessageBox.Show(this, Locale.Text("Vuoi espellere l’intero disco USB di destinazione?"),
            Locale.Text("Espelli USB"), MessageBoxButtons.YesNo, MessageBoxIcon.Question,
            MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        SetBusy(true, Locale.Text("Richiesta di espulsione a Windows…"));
        try
        {
            string status = await Task.Run(() =>
            {
                var selected = existing ?? BackupEngine.Destination.Select(target);
                return BackupDriveEject.EjectIdle(selected.Resolve(), selected.Volume);
            });
            if (!IsDisposed) Status.Text = status;
        }
        catch (Exception ex) { if (!IsDisposed) Status.Text = ex.Message; }
        finally { if (!IsDisposed) SetBusy(false, null); }
    }

    private async Task DetectDestination()
    {
        if (busy) return;
        string typed = destination.Text.Trim();
        var previous = typed == loadedDestinationText ? loadedDestination : null;
        SetBusy(true, Locale.Text("Ricerca dei dischi esterni collegati…"));
        try
        {
            var scan = Task.Run(() =>
            {
                try { return Tuple.Create(ExternalBackupDisk.Scan(), (string)null); }
                catch (Exception ex) { return Tuple.Create((ExternalBackupDisk[])null, ex.Message); }
            });
            if (await Task.WhenAny(scan, Task.Delay(TimeSpan.FromSeconds(8))) != scan)
            {
                if (!IsDisposed) Status.Text = Locale.Text("Il rilevamento tarda a rispondere. Riprova.");
                return;
            }
            var scanResult = await scan;
            if (IsDisposed) return;
            if (scanResult.Item2 != null) throw new IOException(scanResult.Item2);
            var disks = scanResult.Item1;
            if (disks.Length == 0)
            {
                Status.Text = Locale.Text("Nessun disco esterno rilevato. Collega un’unità e riprova.");
                return;
            }
            var disk = disks[0];
            if (disks.Length > 1)
                using (var chooser = new ExternalBackupDiskWindow(disks))
                {
                    if (chooser.ShowDialog(this) != DialogResult.OK)
                    {
                        Status.Text = Locale.Text("Selezione del disco annullata.");
                        return;
                    }
                    disk = chooser.SelectedDisk;
                }
            loadedDestination = disk.SelectFolder(previous, typed);
            loadedDestinationText = destination.Text = loadedDestination.Path;
            Status.Text = Locale.Text("Disco esterno selezionato. Puoi scegliere una sottocartella con Sfoglia destinazione.");
        }
        catch (Exception ex) { if (!IsDisposed) Status.Text = ex.Message; }
        finally { if (!IsDisposed) SetBusy(false, null); }
    }

    private void BrowseSource(int index)
    {
        string existing = index < 0 ? null : ((BackupEngine.Origin)sources.Items[index]).Path;
        using (var choice = new BackupFolderBrowser(existing, false, index >= 0))
        {
            if (choice.ShowDialog(this) != DialogResult.OK) return;
            if (index >= 0)
            {
                var item = choice.SelectedOrigins.Single();
                if (sources.Items.Cast<BackupEngine.Origin>().Where((origin, n) => n != index).Any(item.SamePath))
                {
                    Status.Text = Locale.Text("Il percorso è già presente nelle origini.");
                    return;
                }
                sources.Items[index] = item;
                sources.SelectedIndex = index;
            }
            else
            {
                int added = choice.SelectedOrigins.Count(AddSource);
                Status.Text = added == 0 ? Locale.Text("I percorsi sono già presenti nelle origini.") :
                    Locale.Text("Elementi aggiunti: ") + added + ".";
            }
        }
    }

    private bool AddSource(BackupEngine.Origin origin)
    {
        if (string.IsNullOrWhiteSpace(origin.Path) || sources.Items.Cast<BackupEngine.Origin>().Any(origin.SamePath))
            return false;
        sources.Items.Add(origin);
        return true;
    }

    private static FlowLayoutPanel ActionRow()
    {
        return new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Margin = new Padding(0, 0, 0, 4) };
    }

    private static Label FieldLabel(string text)
    {
        return new Label { Text = text, AutoSize = true, Font = CleanerTheme.Semibold, Margin = new Padding(3, 9, 10, 7) };
    }

    private static ComboBox Pick(string label, int width, params object[] choices)
    {
        var box = new ComboBox { AccessibleName = label, Width = width, DropDownStyle = ComboBoxStyle.DropDownList,
            Margin = new Padding(0, 7, 8, 4) };
        box.Items.AddRange(choices);
        CleanerTheme.StyleData(box);
        return box;
    }

    private async Task LoadPlanAsync()
    {
        var plan = BackupEngine.ReadPlan();
        if (plan != null && plan.Length >= 5)
        {
            sources.Items.Clear();
            foreach (string path in BackupEngine.PlanSources(plan)) AddSource(BackupEngine.Origin.Decode(path));
            int day;
            if (int.TryParse(plan[3], out day) && day >= 0 && day < 7) weekday.SelectedIndex = day;
            frequency.SelectedIndex = plan[2] == "daily" ? 0 : 1;
            TimeSpan hour;
            if (TimeSpan.TryParseExact(plan[4].TrimEnd('!'), @"hh\:mm", CultureInfo.InvariantCulture, out hour))
                time.Value = DateTime.Today.Add(hour);
            onSignIn.Checked = !plan[4].EndsWith("!", StringComparison.Ordinal);
            var old = BackupEngine.Destination.Decode(plan[1]);
            ejectAfterCopy.Checked = old.EjectAfterCopy;
            managedUsb.Checked = old.ManagedUsb;
            loadedDestination = old;
            loadedDestinationText = destination.Text = old.Path ?? "";
            if (!string.IsNullOrEmpty(old.Volume))
            {
                string resolved = await Task.Run(() => old.Resolve());
                if (IsDisposed) return;
                if (loadedDestination == old && destination.Text == loadedDestinationText)
                    loadedDestinationText = destination.Text = resolved ?? old.Path ?? "";
            }
        }
        await RefreshAsync();
    }

    private async Task RefreshAsync(bool showActivity = true)
    {
        if (refreshing || busy || IsDisposed) return;
        refreshing = true;
        if (showActivity) Activity.SetActive(true);
        try
        {
            var state = await Task.Run(() => GetStatus());
            if (IsDisposed || busy) return;
            results.Text = state.Item1.Length == 0 ? Locale.Text("In attesa della prima esecuzione.") : state.Item1;
            Status.Text = state.Item2;
            watch.Start();
            backupRunning = state.Item3;
        }
        catch (Exception ex)
        {
            if (!IsDisposed && !busy) { watch.Stop(); backupRunning = false; Status.Text = ex.Message; }
        }
        finally
        {
            refreshing = false;
            if (!IsDisposed) Activity.SetActive(busy || backupRunning);
        }
    }

    private static Tuple<string, string, bool> GetStatus()
    {
        dynamic folder = GetFolder();
        dynamic manual = FindTask(folder, true);
        dynamic automatic = FindTask(folder, false);
        bool active = IsRunning(manual) || IsRunning(automatic);
        string summary = BackupEngine.LastResult();
        if (active)
        {
            string progress = BackupEngine.LastProgress();
            return Tuple.Create(progress.Length == 0 ? Locale.Text("Backup in corso…") : progress,
                Locale.Text("Backup in corso…"), true);
        }
        if (manual != null && ((DateTime)manual.LastRunTime).Year >= 2000)
        {
            uint exit = unchecked((uint)(int)manual.LastTaskResult);
            if (exit > 3)
                return Tuple.Create(summary, Locale.Text("Windows non ha completato l’avvio manuale (codice 0x") +
                    exit.ToString("X8") + ").", false);
        }
        if (automatic == null) return Tuple.Create(summary,
            summary.Length == 0 ? Locale.Text("Pianificazione da configurare.") : Locale.Text("Consulta l’esito dell’ultimo backup."), false);
        var next = (DateTime)automatic.NextRunTime;
        return Tuple.Create(summary, !(bool)automatic.Enabled ? Locale.Text("Pianificazione sospesa.") :
            next.Year < 2000 ? Locale.Text("Pianificazione attiva.") : Locale.Text("Prossima esecuzione ") + next.ToString("g") + ".", false);
    }

    private static bool IsRunning(dynamic task)
    {
        return task != null && ((int)task.State == 4 || (int)task.State == 2);
    }

    private static dynamic FindTask(dynamic folder, bool manual)
    {
        try { return folder.GetTask(NameForTask(manual)); }
        catch (Exception ex)
        {
            uint error = unchecked((uint)ex.HResult);
            if (error != 0x80070002 && error != 0x8004130F) throw;
            return null;
        }
    }

    private static dynamic Scheduler()
    {
        dynamic scheduler = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service", true));
        scheduler.Connect();
        return scheduler;
    }

    private static dynamic GetFolder() { return Scheduler().GetFolder("\\"); }

    internal static void UpgradeLegacySchedule()
    {
        try
        {
            string worker = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                "InfoAzi", "Cleaner", BackupEngine.Worker);
            if (!File.Exists(worker) || !worker.Equals(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,
                BackupEngine.Worker), StringComparison.OrdinalIgnoreCase)) return;
            dynamic scheduler = Scheduler();
            dynamic folder = scheduler.GetFolder("\\");
            dynamic old = FindTask(folder, false);
            if (old == null || IsRunning(old)) return;
            dynamic definition = old.Definition;
            if ((int)definition.Actions.Count != 1) return;
            dynamic action = definition.Actions.Item(1);
            if ((int)action.Type != 0 || !worker.Equals((string)action.Path, StringComparison.OrdinalIgnoreCase) ||
                !string.IsNullOrEmpty((string)action.Arguments) || (int)definition.Principal.LogonType != 3 ||
                (int)definition.Principal.RunLevel != 0) return;
            definition.Settings.Enabled = (bool)old.Enabled;
            definition.Settings.ExecutionTimeLimit = "PT74H";
            definition.Principal.RunLevel = 1;
            action.Arguments = "--shadow-scheduled";
            string sid = BackupEngine.AccountId();
            RegisterCopyTask(scheduler, folder, sid, worker, false, false);
            folder.RegisterTaskDefinition(NameForTask(false), definition, 6, sid, null, 3, null);
        }
        catch (Exception ex)
        {
            // Leave the existing schedule operational if the scheduler refuses the upgrade.
            System.Diagnostics.Trace.TraceWarning("InfoAzi backup schedule: {0}", ex.Message);
        }
    }

    private async Task SuspendAsync()
    {
        if (busy) return;
        SetBusy(true, Locale.Text("Aggiornamento della pianificazione…"));
        try
        {
            await Task.Run(() =>
            {
                dynamic task = FindTask(GetFolder(), false);
                if (task == null) throw new IOException(Locale.Text("Non ci sono pianificazioni da sospendere."));
                task.Enabled = false;
            });
            if (!IsDisposed) Status.Text = Locale.Text("Pianificazione sospesa.");
        }
        catch (Exception ex) { if (!IsDisposed) Status.Text = ex.Message; }
        finally { if (!IsDisposed) SetBusy(false, null); }
    }

    private void SetBusy(bool active, string message)
    {
        busy = active;
        Activity.SetActive(active || backupRunning);
        planPage.Enabled = schedulePage.Enabled = FooterActions.Enabled = !active;
        if (message != null) Status.Text = message;
    }

    private async Task SaveOrRun(bool manual)
    {
        if (busy) return;
        var origins = sources.Items.Cast<BackupEngine.Origin>().ToArray();
        string target = destination.Text.Trim();
        var existing = target == loadedDestinationText ? loadedDestination : null;
        bool daily = frequency.SelectedIndex == 0, logon = onSignIn.Checked, eject = ejectAfterCopy.Checked;
        bool manage = managedUsb.Checked;
        int day = weekday.SelectedIndex;
        TimeSpan hour = time.Value.TimeOfDay;
        var startAt = DateTime.Today.AddHours(hour.Hours).AddMinutes(hour.Minutes);
        SetBusy(true, manual ? Locale.Text("Avvio del backup…") : Locale.Text("Salvataggio della pianificazione…"));
        bool started = false;
        try
        {
            await Task.Run(() => ConfigureTask(origins, target, existing, startAt, daily, day, logon, manual, eject, manage));
            if (IsDisposed) return;
            Status.Text = manual ? Locale.Text("Backup avviato. L’esito si aggiorna in questa finestra.") : Locale.Text("Pianificazione salvata.");
            started = manual;
            if (started)
            {
                backupRunning = true;
                tabs.SelectedTab = reportPage;
            }
        }
        catch (Exception ex) { if (!IsDisposed) Status.Text = ex.Message; }
        finally { if (!IsDisposed) SetBusy(false, null); }
        if (started)
        {
            await Task.Delay(900);
            await RefreshAsync();
        }
    }

    private static void ConfigureTask(BackupEngine.Origin[] origins, string target, BackupEngine.Destination existing,
        DateTime start, bool daily, int day, bool logon, bool manual, bool eject, bool manage)
    {
        if (origins.Length == 0) throw new IOException(Locale.Text("Aggiungi un file o una cartella di origine."));
        if (target.Length == 0 && existing == null) throw new IOException(Locale.Text("Scegli la cartella di destinazione."));
        string[] paths = origins.Select(origin => origin.Encode()).ToArray();
        var location = existing ?? BackupEngine.Destination.Select(target);
        string resolved = location.Resolve();
        if (resolved == null && !manage) throw new IOException(Locale.Text("Collega l’unità di backup scelta oppure cambia destinazione."));
        if (resolved != null) resolved = BackupEngine.SafeDirectory(resolved);
        string[] enrollment = manage ? (manual ? ManagedBackupDisk.ReadEnrollment() : ManagedBackupDisk.Enroll(location, resolved)) : null;
        if (manage && manual && (!ManagedBackupDisk.ValidEnrollment(enrollment) ||
            !string.Equals(enrollment[0], location.Volume, StringComparison.OrdinalIgnoreCase)))
        {
            if (resolved == null) throw new IOException(Locale.Text("Collega l’unità di backup scelta oppure cambia destinazione."));
            manage = false;
        }
        if (eject && !manage && !BackupDriveEject.CanEject(resolved, location.Volume))
            throw new IOException(Locale.Text("Espulsione disponibile per un disco USB esterno identificato."));
        location = new BackupEngine.Destination(location.Path, location.Volume, eject, manage);
        if (resolved != null && paths.Select(BackupEngine.Origin.Decode).Any(origin =>
            !origin.IsFile && !BackupFtp.IsAddress(origin.Path) && BackupEngine.IsInside(resolved, origin.Path)))
            throw new IOException(Locale.Text("Scegli una destinazione esterna alle cartelle di origine."));
        string worker = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, BackupEngine.Worker);
        if (!File.Exists(worker)) throw new IOException(Locale.Text("Installa la suite per avviare il backup."));
        dynamic scheduler = Scheduler();
        dynamic folder = scheduler.GetFolder("\\");
        if (IsRunning(FindTask(folder, true)) || IsRunning(FindTask(folder, false)))
            throw new IOException(Locale.Text("Un backup InfoAzi è già in corso."));
        string sid = BackupEngine.AccountId();
        dynamic definition = scheduler.NewTask(0);
        definition.RegistrationInfo.Description = Locale.Text("InfoAzi · Backup incrementale");
        definition.Principal.UserId = sid;
        definition.Principal.LogonType = 3;
        definition.Principal.RunLevel = 1;
        definition.Settings.ExecutionTimeLimit = "PT74H";
        definition.Settings.StartWhenAvailable = !manual;
        definition.Settings.DisallowStartIfOnBatteries = false;
        definition.Settings.StopIfGoingOnBatteries = false;
        definition.Settings.MultipleInstances = 2;
        if (!manual)
        {
            DateTime next = start <= DateTime.Now ? start.AddDays(1) : start;
            dynamic trigger = definition.Triggers.Create(daily ? 2 : 3);
            trigger.StartBoundary = next.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture);
            if (daily) trigger.DaysInterval = (short)1;
            else { trigger.DaysOfWeek = (short)(1 << day); trigger.WeeksInterval = (short)1; }
            if (logon)
            {
                dynamic atLogon = definition.Triggers.Create(9);
                atLogon.UserId = sid;
                atLogon.Delay = "PT30S";
            }
        }
        dynamic action = definition.Actions.Create(0);
        action.Path = worker;
        action.WorkingDirectory = Path.GetDirectoryName(worker);
        action.Arguments = manage ? (manual ? ManagedBackupDisk.OrchestrateManualArgument : ManagedBackupDisk.OrchestrateArgument) :
            manual ? "--shadow-manual" : "--shadow-scheduled";
        string[] before = BackupEngine.ReadPlan(manual);
        string[] oldEnrollment = manual ? null : ManagedBackupDisk.ReadEnrollment();
        BackupEngine.WritePlan(new[] { paths[0], location.Encode(), daily ? "daily" : "weekly",
            day.ToString(CultureInfo.InvariantCulture),
            start.ToString("HH:mm", CultureInfo.InvariantCulture) + (logon ? "" : "!") }
            .Concat(paths.Skip(1)).ToArray(), manual);
        try
        {
            RegisterCopyTask(scheduler, folder, sid, worker, manual, manage);
            if (manage && !manual) ManagedBackupDisk.WriteEnrollment(enrollment);
            else if (!manual && oldEnrollment != null) ManagedBackupDisk.WriteEnrollment(null);
            dynamic task = folder.RegisterTaskDefinition(NameForTask(manual), definition, 6, sid, null, 3, null);
            if (manual) task.Run(null);
        }
        catch
        {
            BackupEngine.WritePlan(before, manual);
            if (!manual && (manage || oldEnrollment != null)) ManagedBackupDisk.WriteEnrollment(oldEnrollment);
            throw;
        }
    }

    private static void RegisterCopyTask(dynamic scheduler, dynamic folder, string sid, string worker, bool manual, bool manage)
    {
        dynamic copy = scheduler.NewTask(0);
        copy.RegistrationInfo.Description = Locale.Text("InfoAzi · Backup con permessi utente");
        copy.Principal.UserId = sid;
        copy.Principal.LogonType = 3;
        copy.Principal.RunLevel = 0;
        copy.Settings.DisallowStartIfOnBatteries = false;
        copy.Settings.StopIfGoingOnBatteries = false;
        copy.Settings.MultipleInstances = 2;
        dynamic action = copy.Actions.Create(0);
        action.Path = worker;
        action.WorkingDirectory = Path.GetDirectoryName(worker);
        action.Arguments = manage ? (manual ? ManagedBackupDisk.CopyManualArgument : ManagedBackupDisk.CopyArgument) :
            manual ? "--shadow-copy-manual" : "--shadow-copy";
        folder.RegisterTaskDefinition(ManagedBackupDisk.CopyTaskName(manual), copy, 6, sid, null, 3, null);
    }
}

internal sealed class ExternalBackupDiskWindow : WindowsToolWindow
{
    internal ExternalBackupDisk SelectedDisk { get; private set; }

    internal ExternalBackupDiskWindow(ExternalBackupDisk[] disks) : base(Locale.Text("Dischi esterni rilevati"),
        Locale.Text("Scegli l’unità da usare come destinazione."))
    {
        ClientSize = new Size(745, 430);
        MinimumSize = new Size(620, 365);
        var list = new ListBox { Dock = DockStyle.Fill, AccessibleName = Locale.Text("Dischi esterni"), IntegralHeight = false };
        list.Items.AddRange(disks);
        LayoutPanel.Controls.Add(list, 0, 3);
        var use = AddFooterButton(Locale.Text("Usa questo disco"), (sender, args) =>
        {
            SelectedDisk = (ExternalBackupDisk)list.SelectedItem;
            if (SelectedDisk != null) DialogResult = DialogResult.OK;
        }, true);
        use.Enabled = false;
        list.SelectedIndexChanged += (sender, args) => use.Enabled = list.SelectedIndex >= 0;
        list.DoubleClick += (sender, args) => use.PerformClick();
        AcceptButton = use;
        var cancel = AddFooterButton(Locale.Text("Annulla"), (sender, args) => Close());
        cancel.DialogResult = DialogResult.Cancel;
        CancelButton = cancel;
        FitBodyToContent(() => (Math.Max(2, Math.Min(8, disks.Length)) + 1) * list.ItemHeight + CleanerTheme.Scale(8));
    }
}
