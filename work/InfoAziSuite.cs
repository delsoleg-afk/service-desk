// SPDX-License-Identifier: MPL-2.0

using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;

[assembly: AssemblyTitle(InfoAziBrand.ProductName)]
[assembly: AssemblyDescription("Windows Cleanup, Maintenance & Backup")]

internal static class InfoAziSuite
{
    internal const string ShellAppId = "InfoAzi.Cleaner";

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    internal static extern int SetCurrentProcessExplicitAppUserModelID(string appId);

    [STAThread]
    private static void Main(string[] args)
    {
        if (IsAutomaticRelaunch(args)) return;
        if (args.Length == 1 && (args[0] == OneClickIdleUpdates.Argument || args[0] == OneClickIdleUpdates.DriversArgument))
        {
            OneClickIdleUpdates.Run(args[0] == OneClickIdleUpdates.DriversArgument);
            return;
        }
        if (args.Length != 0 && args[0] == "--apply-infoazi-update")
        {
            InfoAziUpdater.ApplyFromHelper(args);
            return;
        }
        SetCurrentProcessExplicitAppUserModelID(ShellAppId);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        if (!AdminStartup.CanRun()) return;
        if (InfoAziUpdater.TryUpgrade()) return;
        Task.Run(() => BackupWindow.UpgradeLegacySchedule());
        Task<string> startup = AutomaticTempCleanup.StartOnOpen();
        Task<string> browser = BrowserCleanup.StartOnOpen();
        Task<string> registry = RegistryStartupCleanup.StartOnOpen();
        bool languageChanged;
        do
        {
            using (var form = new SuiteWindow(browser, registry, startup))
            {
                if (ServiceDeskWelcomeWindow.ShouldShowOnOpen())
                    form.Shown += (sender, eventArgs) => form.ShowWelcomeWizard();
                Application.Run(form);
                languageChanged = form.LanguageChanged;
            }
        } while (languageChanged);
        Task<string> updates = OneClickIdleUpdates.ManualOperation;
        if (updates != null) updates.GetAwaiter().GetResult();
        startup.GetAwaiter().GetResult();
        browser.GetAwaiter().GetResult();
        registry.GetAwaiter().GetResult();
        Task<string> maintenance = WindowsMaintenance.Current;
        if (maintenance != null) maintenance.GetAwaiter().GetResult();
        Task cleanup = OneClickWindow.BackgroundCleanup;
        if (cleanup != null) cleanup.GetAwaiter().GetResult();
    }

    internal static bool IsAutomaticRelaunch(string[] args)
    {
        return args.Length == 1 && (args[0] == "--after-setup" || args[0] == "--after-update" ||
            args[0] == "--skip-update-once");
    }
}

internal sealed class SuiteWindow : Form
{
    internal const string Subtitle = "Pulizia, manutenzione e backup per Windows";
    internal bool LanguageChanged { get; private set; }
    private readonly List<ServiceDeskAssistantWindow.Tool> assistantTools = new List<ServiceDeskAssistantWindow.Tool>();
    private Label diskSpace;

    internal SuiteWindow(Task<string> browserStartup = null, Task<string> registryStartup = null,
        Task<string> tempStartup = null)
    {
        Text = InfoAziBrand.ProductName;
        CleanerTheme.Apply(this);
        BackColor = CleanerTheme.Workspace;
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(1240, 735);
        MinimumSize = new Size(730, 640);
        ShowInTaskbar = true;

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, Padding = new Padding(25, 18, 25, 14),
            ColumnCount = 1, RowCount = 4
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        Controls.Add(layout);

        layout.Controls.Add(InfoAziBrand.Heading(InfoAziBrand.ProductName, Locale.Text(Subtitle), showPublisher: true), 0, 0);
        var feature = new CleanerFeaturePanel
        {
            Dock = DockStyle.Fill, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Margin = new Padding(0, 8, 0, 12), Padding = new Padding(18, 8, 17, 8)
        };
        var quick = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 1, RowCount = 4,
            Margin = new Padding(0), BackColor = Color.Transparent
        };
        quick.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        var quickHeader = new FlowLayoutPanel
        {
            AutoSize = true, Dock = DockStyle.Fill, BackColor = Color.Transparent, Margin = new Padding(0, 0, 0, 8)
        };
        quickHeader.Controls.Add(new Label
        {
            Text = Locale.Text("Cosa vuoi fare?"), Font = CleanerTheme.Heading,
            AutoSize = true, Margin = new Padding(0, 0, 18, 0)
        });
        diskSpace = new Label
        {
            Name = "WindowsDiskSpace", AutoSize = true, Anchor = AnchorStyles.Left,
            Font = CleanerTheme.Small, ForeColor = CleanerTheme.Muted, Margin = new Padding(0)
        };
        quickHeader.Controls.Add(diskSpace);
        var updateReport = new LinkLabel
        {
            Text = Locale.Text(OneClickIdleUpdates.ReportTitle), Anchor = AnchorStyles.Left,
            AutoSize = true, Margin = new Padding(18, 0, 0, 0), LinkColor = CleanerTheme.Accent
        };
        updateReport.LinkClicked += (sender, args) => ShowTool(() => new IdleUpdateReportWindow());
        quickHeader.Controls.Add(updateReport);
        quick.Controls.Add(quickHeader, 0, 0);
        RefreshDiskSpace();
        var quickActions = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2, RowCount = 2,
            Margin = new Padding(0), BackColor = Color.Transparent
        };
        quickActions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        quickActions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        quickActions.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        quickActions.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var clean = new CleanerButton(OneClickWindow.CleanLabel, icon: CleanerIcon.Folder, singleLineLabel: true)
        {
            AutoSize = false, Dock = DockStyle.Fill, MinimumSize = new Size(0, 68), Margin = new Padding(0, 0, 6, 0),
            AccessibleDescription = Locale.Text(OneClickWindow.CleanDescription)
        };
        clean.Click += (sender, args) => ShowTool(() => new OneClickWindow(browserStartup, mode: OneClickMode.Pulizia));
        var optimize = new CleanerButton(OneClickWindow.ButtonLabel, true, CleanerIcon.Spark, singleLineLabel: true)
        {
            AutoSize = false, Dock = DockStyle.Fill, MinimumSize = new Size(0, 68), Margin = new Padding(6, 0, 0, 0)
        };
        CleanerTheme.StyleHomeAction(clean, main: true);
        CleanerTheme.StyleHomeAction(optimize, main: true, primary: true);
        optimize.AccessibleDescription = Locale.Text(OneClickWindow.CompleteDescription);
        optimize.Click += (sender, args) => ShowTool(() => new OneClickWindow(browserStartup));
        quickActions.Controls.Add(clean, 0, 0);
        quickActions.Controls.Add(optimize, 1, 0);
        var cleanCaption = new Label
        {
            AutoSize = true, Text = Locale.Text("Libera spazio eliminando i file temporanei."),
            ForeColor = CleanerTheme.Text, Margin = new Padding(4, 5, 6, 0)
        };
        var updateCaption = new Label
        {
            AutoSize = true, Text = Locale.Text("Pulisce subito. Aggiorna mentre il PC è inattivo."),
            ForeColor = CleanerTheme.Text, Margin = new Padding(10, 5, 0, 0)
        };
        quickActions.Controls.Add(cleanCaption, 0, 1);
        quickActions.Controls.Add(updateCaption, 1, 1);
        quickActions.SizeChanged += (sender, args) =>
        {
            int width = quickActions.Width;
            if (width < 2) return;
            int wanted = optimize.GetPreferredSize(Size.Empty).Width + optimize.Margin.Horizontal + CleanerTheme.Scale(18);
            float right = Math.Min(66f, Math.Max(50f, 100f * wanted / width));
            quickActions.ColumnStyles[0].Width = 100f - right;
            quickActions.ColumnStyles[1].Width = right;
            int gap = CleanerTheme.Scale(12);
            int left = (int)(width * (100f - right) / 100f);
            cleanCaption.MaximumSize = new Size(Math.Max(100, left - gap), 0);
            updateCaption.MaximumSize = new Size(Math.Max(100, width - left - gap), 0);
        };
        quick.Controls.Add(quickActions, 0, 1);
        AddStartupProgress(quick, tempStartup, browserStartup, registryStartup);
        feature.Controls.Add(quick, 0, 0);
        layout.Controls.Add(feature, 0, 1);

        var navigation = new TabControl
        {
            Dock = DockStyle.Fill, Margin = new Padding(0),
            Multiline = true, Padding = new Point(11, 3), AccessibleName = Locale.Text("Categorie degli strumenti")
        };
        CleanerTheme.StyleToolNavigation(navigation);
        var overview = new TabPage(Locale.Text("Situazione attuale")) { BackColor = CleanerTheme.Workspace };
        overview.Controls.Add(new SystemOverview(() => ShowTool(() => new BackupWindow()),
            () => ShowTool(() => new PowerPlanWindow()), () => ShowTool(() => new PrestazioniWindow())));
        navigation.TabPages.Add(overview);
        var cleanTools = AddToolGroup(navigation, Locale.Text("Pulizia e spazio"), 3);
        var systemTools = AddToolGroup(navigation, Locale.Text("Sistema e prestazioni"), 2);
        var networkTools = AddToolGroup(navigation, Locale.Text("Rete e VPN"), 2);
        var backupTools = AddToolGroup(navigation, Locale.Text("Backup e file"), 1);

        AddTool(cleanTools, 0, 0, DiskCleanupWindow.ToolTitle,
            Locale.Text("Stima lo spazio recuperabile e scegli cosa pulire."), CleanerIcon.Disk, () => new DiskCleanupWindow(),
            keywords: "liberare spazio disco memoria piena disk cleanup storage full free space");
        AddTool(cleanTools, 1, 0, Locale.Text("Pulizia temporanei"), Locale.Text("Rimuovi i file temporanei lasciati da Windows e dai programmi."), CleanerIcon.Folder,
            () => new PuliziaWindow(), keywords: "temp temporanei provvisori temporary cache");
        AddTool(cleanTools, 0, 1, Locale.Text("Pulizia dei browser"), Locale.Text("Scegli cache, cookie e cronologia per i browser compatibili."), CleanerIcon.Browser,
            () => new BrowserCleanupWindow(browserStartup), keywords: "browser chrome edge firefox brave cronologia history cookies navigazione");
        AddTool(cleanTools, 1, 1, RegistryCleanupWindow.ToolTitle,
            Locale.Text("Rimuovi voci di avvio orfane con ripristino."), CleanerIcon.Registry, () => new RegistryCleanupWindow(registryStartup),
            keywords: "registro registry regedit");
        AddTool(cleanTools, 0, 2, AppUninstallWindow.ToolTitle,
            Locale.Text("Rimuovi più app e verifica quelle poco usate."), CleanerIcon.Uninstall, () => new AppUninstallWindow(),
            keywords: "disinstallare disinstallazione uninstall programmi applicazioni dormienti dormant");
        AddTool(cleanTools, 1, 2, DeepCleanupWindow.ToolTitle,
            Locale.Text("Residui obsoleti e scansione completa Microsoft Defender."), CleanerIcon.Shield, () => new DeepCleanupWindow(),
            keywords: "codex claude antivirus virus scansione malware residui");
        AddTool(systemTools, 0, 1, Locale.Text("Risparmio energetico"), Locale.Text("Profili per autonomia, prestazioni e Wi-Fi."), CleanerIcon.Energy,
            () => new PowerPlanWindow(), keywords: "batteria battery autonomia energia consumo gaming ufficio lettura power");
        AddTool(systemTools, 1, 1, Locale.Text("Memoria e avvio di Windows"), Locale.Text("Scopri quali programmi usano la memoria (RAM) e quali partono con Windows."), CleanerIcon.Performance,
            () => new PrestazioniWindow(), keywords: "computer lento blocchi ram memoria startup running slow blocca performance");
        AddTool(systemTools, 0, 0, Locale.Text("Manutenzione Windows e driver"), Locale.Text("Ripara Windows, ottimizza la rete e aggiorna i driver."), CleanerIcon.Shield,
            () => new MaintenanceWindow(), keywords: "driver periferiche chipset wifi ethernet audio riparare dism aggiornare windows drivers repair");
        AddTool(systemTools, 1, 0, OneClickWindow.WinGetLabel, Locale.Text("Aggiorna le app compatibili."),
            CleanerIcon.Download, () => new OneClickWindow(null, mode: OneClickMode.WinGet), WinGetUpdates.Describe,
            "winget aggiornare applicazioni programmi apps update");
        AddTool(networkTools, 0, 0, Locale.Text(TailscaleWindow.Title),
            Locale.Text("Crea una rete privata e collega i tuoi dispositivi."), CleanerIcon.Lock, () => new TailscaleWindow(),
            keywords: "tailscale vpn tailnet rete privata accesso remoto collega dispositivi private network remote access");
        AddTool(networkTools, 1, 0, Locale.Text(NetworkPrivacyWindow.Title),
            Locale.Text("Configura Quad9 e la rotazione MAC Wi-Fi."), CleanerIcon.Shield, () => new NetworkPrivacyWindow(),
            keywords: "privacy dns mac quad9 proteggere internet");
        AddTool(networkTools, 0, 1, Locale.Text(NetworkPerformanceWindow.Title),
            Locale.Text("Verifica le prestazioni di Ethernet e Wi-Fi."), CleanerIcon.Network, () => new NetworkPerformanceWindow(),
            keywords: "rete velocita ethernet wifi internet connessione ottimizzare priority priorita network speed faster tcp rss cavo");
        AddTool(backupTools, 1, 0, Locale.Text("File e cartelle"), Locale.Text("Spazio, duplicati e cartelle vuote."), CleanerIcon.Folder,
            () => new FileToolsWindow(), keywords: "duplicati duplicates file uguali cartelle folders");
        AddTool(backupTools, 0, 0, BackupWindow.ToolTitle, Locale.Text("Backup in rete o su disco USB con espulsione sicura."), CleanerIcon.Download,
            () => new BackupWindow(), keywords: "backup salvare salvataggio copia proteggere copiare documenti rete nas drive pianificare schedule");
        assistantTools.Add(new ServiceDeskAssistantWindow.Tool(Locale.Text("Cronologia e ripristino"),
            Locale.Text("Apri Backup e scegli Cronologia e ripristino. Seleziona una data, poi il file o la cartella da recuperare."),
            () => new BackupWindow(), "backup recuperare ripristinare file vecchi versioni restore recover version history", CleanerIcon.Clock));
        assistantTools.Add(new ServiceDeskAssistantWindow.Tool(clean.Text, Locale.Text(OneClickWindow.CleanDescription),
            () => new OneClickWindow(browserStartup, mode: OneClickMode.Pulizia), "pulizia veloce rapida quick clean", CleanerIcon.Spark));
        assistantTools.Add(new ServiceDeskAssistantWindow.Tool(optimize.Text, Locale.Text(OneClickWindow.CompleteDescription),
            () => new OneClickWindow(browserStartup), "one click aggiorna pulisci tutto automatico optimize", CleanerIcon.Performance));
        assistantTools.Add(new ServiceDeskAssistantWindow.Tool(Locale.Text(OneClickIdleUpdates.ReportTitle),
            Locale.Text("Consulta l’esito degli aggiornamenti automatici."),
            () => new IdleUpdateReportWindow(), "report esito log automatici update status history", CleanerIcon.Clock));
        assistantTools.Add(new ServiceDeskAssistantWindow.Tool(Locale.Text(OneClickIdleUpdates.UpdateNowLabel),
            Locale.Text(OneClickIdleUpdates.UpdateNowDescription), () => new IdleUpdateReportWindow(startImmediately: true),
            "aggiorna ora aggiorna subito avvia update now immediately senza attendere winget windows driver", CleanerIcon.Download));
        assistantTools.Add(new ServiceDeskAssistantWindow.Tool("Service Smartphone · QR", Locale.Text("Scarica Service Smartphone per Android"),
            () => new InfoAziBrand.SmartphoneWindow(), "android smartphone qr telefono cellulare", CleanerIcon.Phone));
        layout.Controls.Add(ToolsWithAssistant(navigation), 0, 2);
        var groups = new[] { cleanTools, systemTools, networkTools, backupTools };
        navigation.SelectedIndexChanged += (sender, args) =>
        {
            if (navigation.SelectedIndex > 0) MeasureToolRows(groups[navigation.SelectedIndex - 1]);
        };
        Load += (sender, args) =>
        {
            foreach (var tools in groups) MeasureToolRows(tools);
            if (StartPosition == FormStartPosition.Manual) return;
            var area = Screen.FromControl(this).WorkingArea;
            var available = new Size(Math.Max(1, area.Width - 22), Math.Max(1, area.Height - 22));
            MinimumSize = WindowsToolWindow.FitSize(MinimumSize, available);
            Size = WindowsToolWindow.FitSize(Size, available);
            PerformLayout();
            int shortage = Math.Max(0, cleanTools.Height - cleanTools.Parent.ClientSize.Height);
            Height = Math.Min(Height + shortage, available.Height);
            Location = new Point(area.Left + (area.Width - Width) / 2,
                area.Top + (area.Height - Height) / 2);
        };
        var footer = new TableLayoutPanel { ColumnCount = 2, RowCount = 2, AutoSize = true, Dock = DockStyle.Fill };
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        footer.Controls.Add(InfoAziBrand.Credits(), 0, 0);
        var smartphone = new LinkLabel { Text = "Service Smartphone · QR", AccessibleName = Locale.Text("Scarica Service Smartphone per Android"),
            AutoSize = true, LinkColor = CleanerTheme.Accent, ActiveLinkColor = CleanerTheme.Text, Font = CleanerTheme.Semibold,
            Margin = new Padding(0, 5, 0, 1), TabStop = true };
        smartphone.LinkClicked += (sender, args) => ShowTool(() => new InfoAziBrand.SmartphoneWindow());
        var footerLinks = new FlowLayoutPanel { AutoSize = true, Margin = Padding.Empty,
            Dock = DockStyle.Fill, BackColor = Color.Transparent };
        footerLinks.Controls.Add(smartphone);
        var updateNow = new LinkLabel
        {
            Name = "UpdateNow", Text = Locale.Text(OneClickIdleUpdates.UpdateNowLabel),
            AccessibleDescription = Locale.Text(OneClickIdleUpdates.UpdateNowDescription),
            AutoSize = true, Margin = new Padding(15, 5, 0, 1), LinkColor = CleanerTheme.Accent,
            ActiveLinkColor = CleanerTheme.Text, Font = CleanerTheme.Semibold, TabStop = true
        };
        updateNow.LinkClicked += (sender, args) => ShowTool(() => new IdleUpdateReportWindow(startImmediately: true));
        footerLinks.Controls.Add(updateNow);
        footer.Controls.Add(footerLinks, 0, 1);
        var language = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList, Width = 140,
            AccessibleName = "Lingua / Language", Anchor = AnchorStyles.Right
        };
        CleanerTheme.StyleData(language);
        language.Items.AddRange(new object[] { "Italiano", "English" });
        language.SelectedIndex = Locale.English ? 1 : 0;
        language.SelectedIndexChanged += (sender, args) =>
        {
            if (language.SelectedIndex < 0 || Locale.English == (language.SelectedIndex == 1)) return;
            Locale.SetEnglish(language.SelectedIndex == 1);
            LanguageChanged = true;
            Close();
        };
        footer.Controls.Add(language, 1, 0);
        var welcome = new LinkLabel
        {
            Text = Locale.Text("Configurazione guidata"), AutoSize = true, Anchor = AnchorStyles.Right,
            LinkColor = CleanerTheme.Accent, ActiveLinkColor = CleanerTheme.Text,
            Margin = new Padding(0, 5, 0, 1), TabStop = true
        };
        welcome.LinkClicked += (sender, args) => ShowWelcomeWizard();
        footer.Controls.Add(welcome, 1, 1);
        layout.Controls.Add(footer, 0, 3);
    }

    private Control ToolsWithAssistant(TabControl navigation)
    {
        var workspace = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Margin = new Padding(0) };
        workspace.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        workspace.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        workspace.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        Image icon = InfoAziBrand.AssistantIcon();
        var explore = new Button
        {
            Name = "OpenInfoAziAssistant", Text = Locale.Text("Esplora funzioni"), UseMnemonic = false,
            AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Anchor = AnchorStyles.Left,
            Margin = new Padding(0, 0, 0, 9), Padding = new Padding(9, 0, 11, 0),
            MinimumSize = new Size(0, 36), TextImageRelation = TextImageRelation.ImageBeforeText,
            Image = icon, AccessibleDescription = Locale.Text("Apri l’assistente per scegliere cosa fare.")
        };
        CleanerTheme.StyleHomeAction(explore);
        if (!SystemInformation.HighContrast) explore.BackColor = CleanerTheme.QuietSurface;
        explore.Cursor = Cursors.Hand;
        explore.Disposed += (sender, args) => icon.Dispose();
        explore.Click += (sender, args) => ShowTool(CreateAssistant);
        workspace.Controls.Add(explore, 0, 0);
        workspace.Controls.Add(navigation, 0, 1);
        return workspace;
    }

    internal ServiceDeskAssistantWindow CreateAssistant()
    {
        return new ServiceDeskAssistantWindow(assistantTools);
    }

    protected override bool ProcessCmdKey(ref Message message, Keys keyData)
    {
        if (keyData == (Keys.Control | Keys.F))
        {
            ShowTool(CreateAssistant);
            return true;
        }
        return base.ProcessCmdKey(ref message, keyData);
    }

    private void RefreshDiskSpace()
    {
        diskSpace.Visible = false;
        try
        {
            var drive = new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory));
            diskSpace.Text = string.Format(Locale.Text("Disco Windows ({0}) · {1} disponibili"),
                drive.Name.TrimEnd('\\'), WindowsToolWindow.FormatBytes(drive.AvailableFreeSpace));
            diskSpace.Visible = true;
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private void AddStartupProgress(TableLayoutPanel panel, Task<string> temp, Task<string> browser, Task<string> registry)
    {
        var tasks = new[] {
            Tuple.Create(temp, Locale.Text("Temporanei")), Tuple.Create(browser, Locale.Text("Cache dei browser")),
            Tuple.Create(registry, Locale.Text("Registro"))
        }.Where(entry => entry.Item1 != null).ToArray();
        if (tasks.Length == 0) return;
        var status = new Label { Visible = false, AutoSize = true, ForeColor = CleanerTheme.Muted, Margin = new Padding(0, 8, 0, 0) };
        var report = new LinkLabel { Visible = false, AutoSize = true, Text = Locale.Text("Vedi resoconto di avvio"),
            Margin = new Padding(0, 8, 0, 0), LinkColor = CleanerTheme.Accent, ActiveLinkColor = CleanerTheme.Text };
        report.LinkClicked += (sender, args) => ShowTool(() => new StartupReportWindow(string.Join(Environment.NewLine + Environment.NewLine,
            tasks.Select(entry => entry.Item2 + Environment.NewLine + (entry.Item1.Status == TaskStatus.RanToCompletion
                ? entry.Item1.Result : Locale.Text("Operazione interrotta o non riuscita."))))));
        var activity = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0),
            BackColor = Color.Transparent };
        var progress = new OperationProgressBar();
        activity.Controls.Add(status);
        activity.Controls.Add(report);
        panel.Controls.Add(activity, 0, 2);
        panel.Controls.Add(progress, 0, 3);
        panel.SizeChanged += (sender, args) => status.MaximumSize = new Size(Math.Max(100, panel.ClientSize.Width), 0);
        var timer = new Timer { Interval = 350 };
        EventHandler update = (sender, args) =>
        {
            var active = tasks.Where(entry => !entry.Item1.IsCompleted).ToArray();
            status.Visible = active.Length > 0;
            progress.SetActive(active.Length > 0);
            if (active.Length == 0) { report.Visible = true; timer.Stop(); return; }
            status.Text = Locale.Text("Operazioni all’avvio · ") + string.Join(" · ", active.Select(entry => entry.Item2));
        };
        timer.Tick += update;
        Shown += (sender, args) => { timer.Start(); update(sender, args); };
        Disposed += (sender, args) => timer.Dispose();
    }

    private sealed class StartupReportWindow : WindowsToolWindow
    {
        internal StartupReportWindow(string report) : base("Resoconto di avvio", Locale.Text("Risultato delle operazioni automatiche eseguite all’apertura."))
        {
            LayoutPanel.Controls.Add(new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true,
                ScrollBars = ScrollBars.Vertical, Text = report, AccessibleName = Locale.Text("Resoconto di avvio") }, 0, 3);
            AddFooterButton("Chiudi", (sender, args) => Close(), true);
        }
    }

    private static TableLayoutPanel AddToolGroup(TabControl navigation, string title, int rows)
    {
        var group = new TableLayoutPanel { Dock = DockStyle.Top, ColumnCount = 2, RowCount = rows, Margin = new Padding(0) };
        group.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        group.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        for (int row = 0; row < rows; row++) group.RowStyles.Add(new RowStyle(SizeType.Absolute, 75));
        group.SizeChanged += (sender, args) => MeasureToolRows(group);
        var panel = new Panel { Dock = DockStyle.Fill, Margin = new Padding(0) };
        panel.Controls.Add(group);
        var page = new TabPage(title) { BackColor = CleanerTheme.Workspace, Padding = new Padding(10, 12, 10, 0) };
        page.Controls.Add(panel);
        navigation.TabPages.Add(page);
        return group;
    }

    private static void MeasureToolRows(TableLayoutPanel tools)
    {
        if (tools.ClientSize.Width < 2) return;
        var rows = new int[tools.RowCount];
        int columnWidth = tools.ClientSize.Width / 2;
        foreach (CleanerButton tile in tools.Controls)
        {
            int row = tools.GetRow(tile);
            int needed = tile.TileHeightForWidth(columnWidth - tile.Margin.Horizontal) + tile.Margin.Vertical;
            rows[row] = Math.Max(rows[row], needed);
        }
        int total = 0;
        for (int row = 0; row < rows.Length; row++)
        {
            if (tools.RowStyles[row].Height != rows[row]) tools.RowStyles[row].Height = rows[row];
            total += rows[row];
        }
        if (tools.Height != total) tools.Height = total;
    }

    private static CleanerButton Tile(string title, string description, CleanerIcon icon, int column)
    {
        return new CleanerButton(title, icon: icon, description: description)
        {
            Dock = DockStyle.Fill, Margin = new Padding(column == 0 ? 0 : 7, 0, column == 0 ? 7 : 0, 12)
        };
    }

    private void AddTool(TableLayoutPanel tools, int column, int row, string title,
        string description, CleanerIcon icon, Func<Form> create, Action<CleanerButton> configure = null, string keywords = "")
    {
        var tile = Tile(title, description, icon, column);
        if (configure != null) configure(tile);
        tile.Click += (sender, args) => ShowTool(create);
        tools.Controls.Add(tile, column, row);
        assistantTools.Add(new ServiceDeskAssistantWindow.Tool(tile.Text, description, create, keywords, icon));
    }

    private void ShowTool(Func<Form> create)
    {
        using (Form tool = create())
        {
            tool.StartPosition = FormStartPosition.CenterParent;
            tool.ShowInTaskbar = false;
            tool.ShowDialog(this);
        }
        RefreshDiskSpace();
    }

    internal void ShowWelcomeWizard()
    {
        ShowTool(() => new ServiceDeskWelcomeWindow());
        ServiceDeskWelcomeWindow.RememberShown();
    }
}
