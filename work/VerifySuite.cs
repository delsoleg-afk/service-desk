// SPDX-License-Identifier: MPL-2.0

using System;
using System.Drawing;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

internal static class VerifySuite
{
    [DllImport("shell32.dll", ExactSpelling = true)]
    private static extern int GetCurrentProcessExplicitAppUserModelID(
        [MarshalAs(UnmanagedType.LPWStr)] out string appId);

    [STAThread]
    private static int Main(string[] args)
    {
        Locale.SetEnglish(false, remember: false);
        if (args.Length == 2 && args[0] == "--cleanup-closure")
        {
            Application.EnableVisualStyles();
            VerifyBrowserClosurePrompt();
            VerifyForcedClosure();
            VerifyBackgroundBrowserClosure(args[1]);
            return 0;
        }
        if (args.Length == 1 && args[0] == "--fixture-background-browser")
        {
            Thread.Sleep(30000);
            return 0;
        }
        if (args.Length == 2 && args[0] == "--deep-cleanup")
        {
            VerifyDeepCleanup(args[1]);
            VerifyNormalClose();
            return 0;
        }
        if (args.Length == 2 && args[0] == "--service-desk-preview")
        {
            Directory.CreateDirectory(args[1]);
            Application.EnableVisualStyles();
            using (var home = new SuiteWindow())
            using (var mobile = new InfoAziBrand.SmartphoneWindow())
            {
                if (!Flatten(home).OfType<LinkLabel>().Any(link => link.Text == "Service Smartphone · QR"))
                    throw new Exception("Collegamento al QR Android mancante.");
                var code = Flatten(mobile).OfType<PictureBox>().Single();
                if (code.Image == null || code.Image.Width < 200 ||
                    InfoAziBrand.SmartphoneDownload != "https://www.infoazi.net/service-smartphone.html#download")
                    throw new Exception("Codice QR o indirizzo Android errato.");
                ShowHidden(home);
                var dashboard = Flatten(home).OfType<SystemOverview>().Single();
                var chartSamples = Stopwatch.StartNew();
                WaitUntil(() => chartSamples.ElapsedMilliseconds >= 5200 && Flatten(dashboard).OfType<Label>().Any(label =>
                    label.Text.Contains("% · ") || label.Text.EndsWith(" W", StringComparison.Ordinal)),
                    "La home non ha ricevuto i campioni in tempo reale.");
                CaptureDemo(home, args[1], "suite-con-logo");
                CaptureDemo(mobile, args[1], "service-smartphone-qr");
            }
            return 0;
        }
        if (args.Length == 2 && args[0] == "--capture-progress-video")
        {
            CaptureProgressVideo(args[1]);
            return 0;
        }
        if (args.Length == 1 && args[0] == "--progress-winget-fixture")
        {
            Console.OutputEncoding = new System.Text.UTF8Encoding(false);
            Console.WriteLine("Ricerca degli aggiornamenti disponibili…");
            Console.Out.Flush();
            Thread.Sleep(1300);
            Console.WriteLine("Editor Demo · versione installata 4.1 · aggiornamento 4.2");
            for (int percent = 5; percent <= 100; percent += 5)
            {
                Console.Write("\rDownload del pacchetto " + percent + "%");
                Console.Out.Flush();
                Thread.Sleep(240);
            }
            Console.WriteLine();
            Console.WriteLine("Installazione di Editor Demo 4.2 in corso…");
            Console.Out.Flush();
            Thread.Sleep(2800);
            Console.WriteLine("Aggiornamento completato: Editor Demo 4.2.");
            return 0;
        }
        if (args.Length == 1 && args[0] == "--progress")
        {
            VerifyOperationProgress();
            VerifyLiveWinGet();
            return 0;
        }
        if (args.Length == 1 && args[0] == "--idle-updates")
        {
            VerifyIdleUpdates();
            return 0;
        }
        if (args.Length == 2 && args[0] == "--browser-data")
        {
            VerifyBrowserCoverage(args[1], DateTime.UtcNow);
            return 0;
        }
        if (args.Length == 1 && args[0] == "--uninstaller")
        {
            VerifyUninstaller();
            return 0;
        }
        if (args.Length == 1 && args[0] == "--uninstaller-worker")
        {
            int exit = AppUninstallProcess.RunInteractive(AppPackageRemoval.PowerShell,
                "-NoProfile -NonInteractive -WindowStyle Hidden -Command \"exit 37\"", false, () => { });
            if (exit != 37) throw new Exception("Codice di uscita del worker non verificato: " + exit);
            Console.WriteLine("Worker utente, attesa del processo e codice di uscita verificati.");
            return 0;
        }
        if (args.Length == 2 && args[0] == "--privacy-backup")
        {
            VerifyPrivacyBackup(args[1]);
            return 0;
        }
        if (args.Length == 2 && args[0] == "--backup-history")
        {
            VerifyBackupHistory(args[1]);
            return 0;
        }
        if (args.Length == 1 && args[0] == "--connection-recovery")
        {
            VerifyConnectionRecovery();
            return 0;
        }
        if (args.Length == 2 && args[0] == "--energy-profiles")
        {
            VerifyEnergyProfiles(args[1]);
            return 0;
        }
        if (args.Length == 2 && args[0] == "--english-ui")
        {
            VerifyEnglishUi(args[1]);
            return 0;
        }
        if (args.Length == 2 && args[0] == "--dialog-layout")
        {
            VerifyDialogLayout(args[1]);
            return 0;
        }
        if (args.Length == 2 && args[0] == "--responsive-text")
        {
            VerifyResponsiveText(args[1]);
            return 0;
        }
        if (args.Length == 2 && args[0] == "--assistant")
        {
            VerifyAssistant(args[1]);
            return 0;
        }
        if (args.Length == 2 && args[0] == "--network-optimization")
        {
            Application.EnableVisualStyles();
            using (var window = new NetworkPerformanceWindow())
            {
                ShowHidden(window);
                var report = Flatten(window).OfType<TextBox>().Single();
                WaitUntil(() => report.Text.Length > 0, "Lo stato della rete non è stato caricato.");
                if (!report.Text.Contains("Ethernet") || !report.Text.Contains("TCP"))
                    throw new Exception("Il resoconto di rete è incompleto: " + report.Text);
                CaptureDemo(window, args[1], "ottimizza-rete");
            }
            Console.WriteLine("OK: Ottimizza rete mostra i risultati del controllo dal programma compilato.");
            return 0;
        }
        if (args.Length == 2 && args[0] == "--sign-in-notice")
        {
            VerifyStartupTray();
            return 0;
        }
        if (args.Length == 2 && args[0] == "--review-v126")
        {
            VerifyNewTools(args[1]);
            return 0;
        }
        if (args.Length == 2 && args[0] == "--update-ui")
        {
            VerifyUpdateUi(args[1]);
            return 0;
        }
        if (args.Length == 2 && args[0] == "--capture-winget-demo")
        {
            CaptureWinGetDemo(args[1]);
            return 0;
        }
        if (args.Length == 1 && args[0] == "--winget-demo-fixture")
        {
            Console.WriteLine("Ricerca degli aggiornamenti disponibili...");
            Console.Out.Flush();
            Thread.Sleep(700);
            Console.WriteLine("App di esempio: Editor Demo [InfoAzi.EditorDemo]");
            Console.WriteLine("Versione installata 4.1, disponibile la 4.2");
            Console.Write("\rDownload del pacchetto 37%");
            Console.Out.Flush();
            Thread.Sleep(750);
            Console.Write("\rDownload del pacchetto 72%");
            Console.Out.Flush();
            Thread.Sleep(750);
            Console.WriteLine("\rDownload del pacchetto 100%");
            Console.WriteLine("Installazione di Editor Demo 4.2 in corso...");
            Console.Out.Flush();
            Thread.Sleep(850);
            Console.WriteLine("Aggiornamento completato: Editor Demo 4.2");
            return 0;
        }
        if (args.Length == 1 && args[0] == "--winget-output-fixture")
        {
            Console.WriteLine("Ricerca aggiornamenti: App di prova");
            Console.Write("\r\u001b[32mDownload 37%\u001b[0m");
            Console.Out.Flush();
            Thread.Sleep(1600);
            Console.WriteLine("\rDownload 100%");
            Console.Error.WriteLine("Dettaglio simulato del programma di installazione.");
            return 5;
        }
        if (args.Length == 1 && args[0] == "--external-backup-disk")
        {
            var detected = ExternalBackupDisk.Scan();
            var removable = DriveInfo.GetDrives().FirstOrDefault(drive =>
                drive.DriveType == DriveType.Removable && drive.IsReady);
            if (removable == null || !detected.Any(disk => disk.Root == removable.Name &&
                disk.Volume == BackupEngine.VolumeId(removable.Name)))
                throw new Exception("Supporto rimovibile di prova non rilevato.");
            string systemDrive = Path.GetPathRoot(Environment.SystemDirectory);
            if (detected.Any(disk => disk.Root.Equals(systemDrive, StringComparison.OrdinalIgnoreCase) ||
                new DriveInfo(disk.Root).DriveType == DriveType.Network))
                throw new Exception("Destinazione interna o di rete rilevata come disco esterno.");
            var fixture = new ExternalBackupDisk(@"F:\", "fixture", "USB di prova");
            if (fixture.SelectFolder(new BackupEngine.Destination(@"J:\Archivio\Documenti", "fixture"), "").Path !=
                @"F:\Archivio\Documenti")
                throw new Exception("Cartella salvata persa dopo il cambio della lettera del disco.");
            using (var chooser = new ExternalBackupDiskWindow(new[] { fixture, new ExternalBackupDisk(@"G:\", "fixture-2", "") }))
            {
                ShowHidden(chooser);
                var list = Flatten(chooser).OfType<ListBox>().Single();
                list.SelectedIndex = 1;
                Flatten(chooser).OfType<Button>().Single(button => button.Text == "Usa questo disco").PerformClick();
                if (chooser.SelectedDisk == null || chooser.SelectedDisk.Root != @"G:\")
                    throw new Exception("Scelta fra due dischi esterni non riuscita.");
            }
            if (detected.Length == 1)
                using (var backup = new BackupWindow(false))
                using (var monitor = new System.Windows.Forms.Timer { Interval = 80 })
                {
                    var controls = Flatten(backup).ToList();
                    var destination = controls.OfType<TextBox>().Single(box => box.AccessibleName == "Cartella di destinazione");
                    var detect = controls.OfType<Button>().Single(button => button.Text == "Rileva disco esterno");
                    bool selected = false;
                    var elapsed = new Stopwatch();
                    backup.ShowInTaskbar = false;
                    backup.StartPosition = FormStartPosition.Manual;
                    backup.Location = new Point(-10000, -10000);
                    backup.Shown += (sender, eventArgs) =>
                    {
                        elapsed.Start();
                        detect.PerformClick();
                        monitor.Start();
                    };
                    monitor.Tick += (sender, eventArgs) =>
                    {
                        selected = detect.Enabled && destination.Text == detected[0].Root;
                        if (selected || elapsed.Elapsed > TimeSpan.FromSeconds(10)) backup.Close();
                    };
                    Application.Run(backup);
                    if (!selected) throw new Exception("La destinazione non è stata compilata.");
                }
            Console.WriteLine("OK: rilevamento dell’unità rimovibile reale, scelta multipla e recupero della sottocartella.");
            return 0;
        }
        if (args.Length == 3 && args[0] == "--browse")
        {
            using (var dialog = new BackupFolderBrowser(args[1], false))
            {
                ShowHidden(dialog);
                var folders = Flatten(dialog).OfType<ListBox>().Single();
                WaitUntil(() => folders.Items.Cast<object>().Any(item => item.ToString() == args[2]),
                    "La cartella di prova non compare nel navigatore.");
                var select = Flatten(dialog).OfType<Button>().Single(button => button.Text == "Usa cartella aperta");
                if (!select.Enabled) throw new Exception("La cartella non è selezionabile.");
                ClickBackupBrowser(select);
                WaitUntil(() => dialog.DialogResult == DialogResult.OK, "Verifica dell’origine non completata.");
                if (dialog.SelectedOrigins.Length != 1 || dialog.SelectedOrigins[0].IsFile)
                    throw new Exception("Cartella non restituita dalla finestra.");
            }
            Console.WriteLine("OK: navigazione reale e selezione della cartella.");
            return 0;
        }
        if (args.Length == 4 && args[0] == "--browse-mixed")
        {
            using (var dialog = new BackupFolderBrowser(args[1], false))
            {
                ShowHidden(dialog);
                var list = Flatten(dialog).OfType<ListBox>().Single();
                WaitUntil(() => list.Items.Cast<object>().Any(item => item.ToString() == args[3]),
                    "File assente dal navigatore.");
                for (int i = 0; i < list.Items.Count; i++)
                    if (list.Items[i].ToString() == args[2] || list.Items[i].ToString() == args[3])
                        list.SetSelected(i, true);
                ClickBackupBrowser(Flatten(dialog).OfType<Button>().Single(button => button.Text == "Aggiungi selezionati"));
                WaitUntil(() => dialog.DialogResult == DialogResult.OK, "Verifica delle origini non completata.");
                if (dialog.SelectedOrigins == null || dialog.SelectedOrigins.Length != 2 ||
                    !dialog.SelectedOrigins.Any(origin => origin.IsFile) || !dialog.SelectedOrigins.Any(origin => !origin.IsFile))
                    throw new Exception("Selezione mista non riuscita.");
            }
            Console.WriteLine("OK: selezione multipla di file e cartelle.");
            return 0;
        }
        if (args.Length == 3 && args[0] == "--browse-search")
        {
            using (var dialog = new BackupFolderBrowser(args[1], true))
            {
                ShowHidden(dialog);
                var controls = Flatten(dialog).ToArray();
                var list = controls.OfType<ListBox>().Single();
                var filter = controls.OfType<TextBox>().Single(box => box.AccessibleName == "Cerca per nome");
                var search = controls.OfType<Button>().Single(button => button.Text == "Cerca anche nelle sottocartelle");
                WaitUntil(() => filter.Enabled, "Il percorso di ricerca non è disponibile.");
                filter.Text = Path.GetFileName(args[2]);
                if (list.Items.Count != 0 || !search.Enabled)
                    throw new Exception("Il filtro nella cartella aperta non ha ristretto l’elenco.");
                ClickBackupBrowser(search);
                WaitUntil(() => list.Items.Cast<object>().Any(item => item.ToString() == filter.Text),
                    "La cartella fisica non è stata trovata nelle sottocartelle.");
                list.SelectedIndex = Enumerable.Range(0, list.Items.Count).Single(i => list.Items[i].ToString() == filter.Text);
                ClickBackupBrowser(controls.OfType<Button>().Single(button => button.Text == "Usa cartella selezionata"));
                WaitUntil(() => dialog.DialogResult == DialogResult.OK && dialog.SelectedPath == args[2],
                    "La destinazione trovata non è stata restituita.");
            }
            Console.WriteLine("OK: filtro immediato, ricerca reale nelle sottocartelle e scelta diretta della destinazione.");
            return 0;
        }
        if (args.Length == 2 && args[0] == "--browse-share")
        {
            string share = args[1].TrimEnd('\\');
            int separator = share.LastIndexOf('\\');
            string host = share.Substring(0, separator), name = share.Substring(separator + 1);
            using (var dialog = new BackupFolderBrowser(host, false))
            {
                ShowHidden(dialog);
                var list = Flatten(dialog).OfType<ListBox>().Single();
                WaitUntil(() => list.Items.Cast<object>().Any(item => item.ToString() == name),
                    "La condivisione SMB non compare nell’elenco del server.");
                list.SelectedIndex = Enumerable.Range(0, list.Items.Count).Single(i => list.Items[i].ToString() == name);
                ClickBackupBrowser(Flatten(dialog).OfType<Button>().Single(button => button.Text == "Aggiungi selezionati"));
                WaitUntil(() => dialog.DialogResult == DialogResult.OK && dialog.SelectedOrigins[0].Path == share,
                    "La condivisione non è stata accettata come origine.");
            }
            using (var dialog = new BackupFolderBrowser(share, true))
            {
                ShowHidden(dialog);
                var choose = Flatten(dialog).OfType<Button>().Single(button => button.Text == "Usa questa cartella");
                try { WaitUntil(() => choose.Enabled, "La cartella SMB non è navigabile come destinazione."); }
                catch (Exception error)
                {
                    var footer = DialogStatus(dialog);
                    throw new Exception(error.Message + " " + footer.Text);
                }
                ClickBackupBrowser(choose);
                WaitUntil(() => dialog.DialogResult == DialogResult.OK && dialog.SelectedPath == share,
                    "La destinazione SMB non è stata restituita.");
            }
            Console.WriteLine("OK: condivisione SMB reale, scelta diretta come origine e navigazione come destinazione.");
            return 0;
        }
        if (args.Length == 3 && args[0] == "--backup-run")
        {
            using (var backup = new BackupWindow(false))
            {
                ShowHidden(backup);
                var controls = Flatten(backup).ToList();
                var origins = controls.OfType<ListBox>().Single();
                origins.Items.Clear();
                origins.Items.Add(new BackupEngine.Origin(args[1], File.Exists(args[1])));
                controls.OfType<TextBox>().Single(box => box.AccessibleName == "Cartella di destinazione").Text = args[2];
                var run = controls.OfType<Button>().Single(button => button.Text == "Avvia ora");
                var report = controls.OfType<TextBox>().Single(box => box.AccessibleName == "Ultimo esito del backup");
                run.PerformClick();
                try
                {
                    WaitUntil(() => report.Text.Contains("Backup completato.") && report.Text.Contains("1 file copiati"),
                        "Avvia ora non ha completato la copia.");
                }
                catch (Exception ex)
                {
                    throw new Exception(ex.Message + " " + DialogStatus(backup).Text + " " + report.Text);
                }
            }
            Console.WriteLine("OK: copia avviata dal pulsante, completata dal worker e mostrata nel resoconto.");
            return 0;
        }
        if (args.Length == 3 && args[0] == "--ftp")
        {
            var directory = Directory.CreateDirectory(args[2]);
            var uri = BackupFtp.Parse(args[1]);
            var first = BackupFtp.Copy(uri, directory.FullName, () => {});
            var second = BackupFtp.Copy(uri, directory.FullName, () => {});
            if (first.Files != 2 || first.Skipped != 0 || second.Files != 0 || second.Unchanged != 2 ||
                File.ReadAllText(Path.Combine(directory.FullName, "Demo", "file con spazi.txt")) != "InfoAzi")
                throw new Exception("Trasferimento FTP o aggiornamento incrementale FTP non riuscito.");
            var single = Directory.CreateDirectory(Path.Combine(directory.FullName, "singolo"));
            var remoteFile = new Uri(uri, "Demo/file%20con%20spazi.txt");
            var singlePlan = new[] { new BackupEngine.Origin(remoteFile.AbsoluteUri, true).Encode() };
            var initial = BackupEngine.CopySources(singlePlan, single.FullName, "fixture", () => {}, true);
            var repeated = BackupEngine.CopySources(singlePlan, single.FullName, "fixture", () => {}, true);
            if (initial.Files != 1 || repeated.Unchanged != 1 ||
                File.ReadAllText(Path.Combine(single.FullName, BackupEngine.SourceFolderName(remoteFile.AbsoluteUri),
                    "file con spazi.txt")) != "InfoAzi")
                throw new Exception("Il file FTP selezionato non è stato copiato.");
            Console.WriteLine("OK: backup FTP di cartelle e singoli file.");
            return 0;
        }
        if (args.Length == 2 && args[0] == "--update")
        {
            using (var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20)))
            {
                var release = InfoAziUpdater.ReadFeed(limit.Token);
                if (release.Version.ToString(3) != Assembly.GetExecutingAssembly().GetName().Version.ToString(3))
                    throw new Exception("Versione del feed errata.");
                string good = Path.Combine(args[1], "verifica-" + Guid.NewGuid().ToString("N") + ".msi");
                string bad = good + ".bad";
                try
                {
                    InfoAziUpdater.Download(release, good, limit.Token, null);
                    release.Digest = new string('0', 64);
                    bool rejected = false;
                    try { InfoAziUpdater.Download(release, bad, limit.Token, null); }
                    catch (InvalidDataException) { rejected = true; }
                    if (!rejected) throw new Exception("Setup con hash errato accettato.");
                }
                finally { File.Delete(good); File.Delete(bad); }
            }
            Console.WriteLine("OK: firma del feed pubblico, download MSI e rifiuto di un hash errato.");
            return 0;
        }
        if (args.Length == 4 && args[0] == "--legacy-update")
        {
            VerifyLegacyUpdate(args[1], args[2], args[3]);
            return 0;
        }
        if (args.Length == 1 && (args[0] == "--fixture-window" || args[0] == "--fixture-cancel-close"))
        {
            using (var fixture = new Form { Text = "Finestra di prova InfoAzi",
                StartPosition = FormStartPosition.Manual, Location = new Point(-10000, -10000) })
            {
                if (args[0] == "--fixture-cancel-close") fixture.FormClosing += (sender, closing) => closing.Cancel = true;
                Application.Run(fixture);
            }
            return 0;
        }
        string appId;
        if (InfoAziSuite.SetCurrentProcessExplicitAppUserModelID(InfoAziSuite.ShellAppId) != 0 ||
            GetCurrentProcessExplicitAppUserModelID(out appId) != 0 || appId != InfoAziSuite.ShellAppId)
            throw new Exception("Identità della barra delle applicazioni.");
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        using (var suite = new SuiteWindow())
        using (var battery = new PowerPlanWindow())
        using (var cleanup = new PuliziaWindow(startOnShown: false))
        using (var performance = new PrestazioniWindow())
        using (var memory = new MemoryWindow())
        using (var browser = new BrowserCleanupWindow(null))
        using (var maintenance = new MaintenanceWindow())
        using (var oneClick = new OneClickWindow(null, startOnShown: false))
        using (var fileTools = new FileToolsWindow())
        using (var backup = new BackupWindow(loadOnShown: false))
        {
            if (suite.Text != InfoAziBrand.ProductName ||
                !Flatten(suite).OfType<Label>().Any(label => label.Text == SuiteWindow.Subtitle) ||
                !Flatten(suite).OfType<ComboBox>().Any(list => list.Items.Contains("Italiano") && list.Items.Contains("English")))
                throw new Exception("Titolo italiano o selettore lingua della suite assente.");
            if (!Flatten(suite).OfType<Button>().Any(button => button.Text == BackupWindow.ToolTitle))
                throw new Exception("Modulo Backup mancante.");
            if (!suite.ShowInTaskbar || suite.Icon == null || suite.Icon.Handle == IntPtr.Zero)
                throw new Exception("Icona della barra delle applicazioni.");
            if (!Flatten(battery).OfType<ComboBox>().Any(list => list.Items.Contains("Prestazioni massime")))
                throw new Exception("Selettore dei profili energetici.");
            if (!new[] { "Ufficio", "Gaming", "Lettura", "Massimo risparmio" }.All(
                name => Flatten(battery).OfType<ComboBox>().Single().Items.Contains(name)))
                throw new Exception("I nuovi profili energetici non compaiono nel selettore.");
            if (!Flatten(suite).OfType<Button>().Any(button => button.Text == "Aggiorna app con WinGet"))
                throw new Exception("Pulsante WinGet mancante.");
            if (!Flatten(suite).OfType<Button>().Any(button => button.Text == OneClickWindow.ButtonLabel))
                throw new Exception("Pulsante One Click completo mancante.");
            if (!Flatten(suite).OfType<Button>().Any(button => button.Text == OneClickWindow.CleanLabel))
                throw new Exception("Pulsante One Click Pulizia mancante.");
            if (!Flatten(cleanup).OfType<CleanerButton>().Any(button => button.Text == PuliziaWindow.EmptyLabel))
                throw new Exception("Pulsante Pulisci cartella %TEMP% mancante.");
            if (!Flatten(suite).OfType<Button>().Any(button => button.Text == "File e cartelle"))
                throw new Exception("Modulo File e cartelle mancante.");
            foreach (var form in new Form[] { suite, battery, cleanup, performance, memory, browser, maintenance, oneClick, fileTools, backup })
            {
                var controls = Flatten(form).ToArray();
                if (!controls.OfType<PictureBox>().Any(box => box.AccessibleName == InfoAziBrand.MarkLabel && box.Image != null) ||
                    !controls.OfType<LinkLabel>().Any(link => link.Text == "infoazi.net · Sviluppato da Beppe Del Sole · Versione " +
                        Assembly.GetExecutingAssembly().GetName().Version.ToString(3) &&
                        link.TabStop && link.Links.Count == 1 && Equals(link.Links[0].LinkData, InfoAziBrand.Website)))
                    throw new Exception("Marchio o credits mancanti: " + form.Text);
            }
            {
                suite.ShowInTaskbar = false;
                suite.StartPosition = FormStartPosition.Manual;
                suite.Location = new Point(-10000, -10000);
                suite.Show();
                Application.DoEvents();
                using (var preview = new Bitmap(suite.Width, suite.Height))
                {
                    suite.DrawToBitmap(preview, new Rectangle(0, 0, preview.Width, preview.Height));
                    preview.Save(Path.Combine(args[0], "suite-con-logo.png"));
                }
                suite.Size = suite.MinimumSize;
                Application.DoEvents();
                using (var preview = new Bitmap(suite.Width, suite.Height))
                {
                    suite.DrawToBitmap(preview, new Rectangle(0, 0, preview.Width, preview.Height));
                    preview.Save(Path.Combine(args[0], "suite-minimo.png"));
                }
                suite.Hide();
            }
            var profilePicker = Flatten(battery).OfType<ComboBox>().Single();
            battery.ShowInTaskbar = false;
            battery.StartPosition = FormStartPosition.Manual;
            battery.Location = new Point(-10000, -10000);
            battery.Show();
            WaitForPreview(profilePicker);
            profilePicker.SelectedItem = "Prestazioni massime";
            WaitForPreview(profilePicker);
            using (var preview = new Bitmap(battery.Width, battery.Height))
            {
                battery.DrawToBitmap(preview, new Rectangle(0, 0, preview.Width, preview.Height));
                preview.Save(Path.Combine(args[0], "suite-profili-energetici.png"));
            }
            profilePicker.SelectedItem = "Massimo risparmio";
            WaitForPreview(profilePicker);
            string saverPreview = Flatten(battery).OfType<TextBox>().Single().Text;
            bool laptop = profilePicker.Items.Contains("Dinamico portatile");
            if (!saverPreview.Split('\n').Any(line => line.Contains("Limite CPU (%)") &&
                    line.Contains("Corrente") && line.TrimEnd().EndsWith("55", StringComparison.Ordinal)) ||
                (laptop && (!saverPreview.Contains("Soglia risparmio energia (%)") ||
                    !saverPreview.Split('\n').Any(line => line.Contains("Limite CPU (%)") &&
                        line.Contains("Batteria") && line.TrimEnd().EndsWith("40", StringComparison.Ordinal)))))
                throw new Exception("Anteprima del profilo Massimo risparmio incompleta.");
            battery.Hide();

            var tempList = Flatten(cleanup).OfType<ListView>().Single();
            tempList.Items.Add(new ListViewItem(new[] { @"Cache\anteprima.tmp", "18 MB", "02/11/2026 09:15" }));
            tempList.Items.Add(new ListViewItem(new[] { @"Setup\estrazione.tmp", "42 MB", "04/11/2026 11:20" }));
            CaptureDemo(cleanup, args[0], "demo-temp");
            tempList.Items.Clear();
            DemoStatus(cleanup, "2 file rimossi · 60 MB liberati · %TEMP% è vuota.");
            CaptureDemo(cleanup, args[0], "demo-temp-clean");

            Flatten(fileTools).OfType<TextBox>().First().Text = @"C:\Demo\Documenti";
            var fileMode = Flatten(fileTools).OfType<ComboBox>().Single();
            var fileResults = Flatten(fileTools).OfType<ListView>().Single();
            fileMode.SelectedIndex = 0;
            fileResults.Items.Add(new ListViewItem(new[] { "Nel primo livello", "1,8 GB", @"C:\Demo\Documenti\Video" }));
            fileResults.Items.Add(new ListViewItem(new[] { "File più grande", "1,1 GB", @"C:\Demo\Documenti\Video\riprese.mp4" }));
            CaptureDemo(fileTools, args[0], "demo-space");
            fileMode.SelectedIndex = 1;
            fileResults.Items.Clear();
            fileResults.Items.Add(new ListViewItem(new[] { "Gruppo 1 · 2 file", "8 MB", @"C:\Demo\Documenti\Foto\mare.jpg" }));
            fileResults.Items.Add(new ListViewItem(new[] { "Gruppo 1 · 2 file", "8 MB", @"C:\Demo\Documenti\Copie\estate.jpg" }));
            DemoStatus(fileTools, "2 risultati mostrati · 0 elementi saltati");
            CaptureDemo(fileTools, args[0], "demo-duplicates");

            Flatten(browser).OfType<TextBox>().Single().Text =
                "Chrome — 38 file rimossi · 22 MB\r\nEdge — finestra aperta, cache saltata\r\nFirefox — 0 file rimossi";
            CaptureDemo(browser, args[0], "demo-cache");
            Flatten(oneClick).OfType<TextBox>().Single().Text = "File temporanei\r\n6 file rimossi.\r\n\r\n" +
                "Protezione sistema, manutenzione e driver\r\nPunto di ripristino verificato.\r\n\r\n" +
                "Aggiornamenti app con WinGet\r\nControllo completato.";
            CaptureDemo(oneClick, args[0], "demo-oneclick");
            Flatten(maintenance).OfType<TextBox>().Single().Text =
                "Punto di ripristino verificato.\r\n\r\nRicerca driver tramite Windows Update.\r\n" +
                "Aggiornamento del driver completato.\r\n\r\nWinGet è disponibile dalla schermata principale.";
            CaptureDemo(maintenance, args[0], "demo-maintenance");
            var backupControls = Flatten(backup).ToList();
            var demoSources = backupControls.OfType<ListBox>().Single();
            var defaultSources = new[] { Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments) };
            if (!demoSources.Items.Cast<BackupEngine.Origin>().Select(origin => origin.Path)
                .SequenceEqual(defaultSources.Where(path => path.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)))
                throw new Exception("Cartelle iniziali del backup non valide.");
            demoSources.Items.Clear();
            demoSources.Items.AddRange(new[] { new BackupEngine.Origin(@"C:\Demo\Desktop"),
                new BackupEngine.Origin(@"C:\Demo\Documenti"), new BackupEngine.Origin(@"C:\Demo\preventivo.pdf", true) });
            ShowHidden(backup);
            demoSources.SetSelected(0, true);
            demoSources.SetSelected(2, true);
            backupControls.OfType<Button>().Single(button => button.Text == "Rimuovi dalla lista").PerformClick();
            if (demoSources.Items.Count != 1 || ((BackupEngine.Origin)demoSources.Items[0]).Path != @"C:\Demo\Documenti")
                throw new Exception("Rimozione multipla non riuscita.");
            demoSources.Items.Insert(0, new BackupEngine.Origin(@"C:\Demo\Desktop"));
            demoSources.Items.Add(new BackupEngine.Origin(@"C:\Demo\preventivo.pdf", true));
            backupControls.OfType<TextBox>().Single(box => box.AccessibleName == "Cartella di destinazione").Text
                = @"E:\Archivio\InfoAzi";
            CaptureDemo(backup, args[0], "demo-backup");
        }

        VerifyForcedClosure();
        VerifyBrowserClosurePrompt();
        var method = typeof(PrestazioniWindow).GetMethod("ReadSnapshot", BindingFlags.NonPublic | BindingFlags.Static);
        string resources = (string)method.Invoke(null, null);
        if (!resources.Contains("Memoria disponibile") || !resources.Contains("Spazio disponibile"))
            throw new Exception("Diagnostica incompleta.");

        string root = Path.Combine(args[0], "fixture-temp-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        DateTime now = DateTime.UtcNow;
        string old = Create(root, "old.tmp", now.AddDays(-8));
        string recent = Create(root, "recent.tmp", now.AddDays(-2));
        string changed = Create(root, "changed.tmp", now.AddDays(-9));
        string blocked = Create(root, "blocked.tmp", now.AddDays(-10));
        string hidden = Create(root, "hidden.tmp", now.AddDays(-9));
        File.SetAttributes(hidden, FileAttributes.Hidden);
        string folder = Path.Combine(root, "nested");
        Directory.CreateDirectory(folder);
        string nested = Create(folder, "keep.tmp", now.AddDays(-10));
        var candidates = TempCleanup.Find(root, now);
        if (candidates.Count != 4 || !candidates.Any(file => file.Path == nested))
            throw new Exception("Selezione ricorsiva non circoscritta.");
        File.AppendAllText(changed, "modifica");
        foreach (var file in candidates)
        {
            if (file.Path == old && !TempCleanup.Delete(root, file, now))
                throw new Exception("Il temporaneo di prova non è stato eliminato.");
            if (file.Path == changed && TempCleanup.Delete(root, file, now))
                throw new Exception("Un file modificato non è stato preservato.");
            if (file.Path == blocked)
            {
                using (File.OpenRead(blocked))
                    if (TempCleanup.Delete(root, file, now)) throw new Exception("File in uso eliminato.");
            }
        }
        if (!File.Exists(recent) || !File.Exists(changed) || !File.Exists(hidden) || !File.Exists(nested))
            throw new Exception("Il controllo di sicurezza non è riuscito.");
        string nestedRecent = Create(folder, "recent-in-subfolder.tmp", now.AddDays(-2));
        using (File.OpenRead(blocked))
        {
            AutomaticTempCleanup.Purge(root, now);
            if (File.Exists(nested) || !File.Exists(blocked) || !File.Exists(hidden) ||
                !File.Exists(nestedRecent) || !File.Exists(recent) || !File.Exists(changed) || !Directory.Exists(root))
                throw new Exception("Pulizia automatica non selettiva.");
        }
        string secondRun = Create(folder, "stale-found-at-second-open.tmp", now.AddDays(-12));
        string purgeReport = AutomaticTempCleanup.Purge(root, now);
        if (File.Exists(secondRun) || !purgeReport.Contains("2 file rimossi"))
            throw new Exception("Seconda pulizia nello stesso giorno o resoconto non riusciti.");
        string altTemp = Path.Combine(root, "Temp");
        Directory.CreateDirectory(altTemp);
        if (TempCleanup.ResolveUserTemp(altTemp, root) != altTemp) throw new Exception("%TEMP% utente non risolto.");
        bool forbidden = false;
        try { TempCleanup.ResolveUserTemp(altTemp, folder); }
        catch (IOException) { forbidden = true; }
        if (!forbidden) throw new Exception("Cartella fuori profilo accettata.");
        VerifyEmptyTemp(altTemp, recent);
        VerifyJunkFolders(Path.Combine(root, "fixture-junk"));
        VerifyFileTools(altTemp);
        VerifyBackup(Path.Combine(root, "backup-test"));

        string chrome = Directory.CreateDirectory(Path.Combine(root, @"Google\Chrome\User Data\Default")).FullName;
        string cache = Directory.CreateDirectory(Path.Combine(chrome, "Cache", "Cache_Data")).FullName;
        string chromeOld = Create(cache, "older-cache", now.AddDays(-9));
        string chromeNew = Create(cache, "recent-cache", now.AddMinutes(-8));
        string history = Create(chrome, "History", now.AddDays(-40));
        string login = Create(chrome, "Login Data", now.AddDays(-40));
        string cookies = Create(Directory.CreateDirectory(Path.Combine(chrome, "Network")).FullName,
            "Cookies", now.AddDays(-40));
        string firefox = Directory.CreateDirectory(Path.Combine(root,
            @"Mozilla\Firefox\Profiles\fixture.default-release\cache2\entries")).FullName;
        string foxOld = Create(firefox, "older-cache", now.AddDays(-11));
        var cutoff = now.AddDays(-7);
        string previewText = BrowserCleanup.RunAt(root, cutoff, false, process => false);
        if (!previewText.Contains("Chrome — 1 file disponibili") || !File.Exists(chromeOld) || !File.Exists(foxOld))
            throw new Exception("L’analisi cache deve essere di sola lettura.");
        BrowserCleanup.RunAt(root, cutoff, true, process => process == "firefox");
        if (File.Exists(chromeOld) || !File.Exists(chromeNew) || !File.Exists(history) ||
            !File.Exists(login) || !File.Exists(cookies) || !File.Exists(foxOld))
            throw new Exception("La pulizia automatica deve preservare i dati personali e saltare Firefox in uso.");
        string hiddenCache = Create(cache, "hidden-cache", now);
        File.SetAttributes(hiddenCache, FileAttributes.Hidden | FileAttributes.ReadOnly);
        string heldCache = Create(cache, "held-cache", now);
        string scriptCache = Create(Directory.CreateDirectory(Path.Combine(chrome, "Code Cache")).FullName, "script", now);
        var cacheProgress = new System.Collections.Generic.List<string>();
        string manualReport;
        using (File.OpenRead(heldCache))
            manualReport = BrowserCleanup.RunAt(root, DateTime.MaxValue, true, process => false,
                thorough: true, progress: cacheProgress.Add,
                options: BrowserCleanup.CacheOptions(root).Where(option => option.Recommended).ToArray());
        if (File.Exists(chromeNew) || File.Exists(foxOld) || File.Exists(hiddenCache) || !File.Exists(heldCache) ||
            !File.Exists(history) || !File.Exists(login) || !File.Exists(cookies) || !File.Exists(scriptCache) ||
            !manualReport.Contains("Chrome — 2 file rimossi") || !manualReport.Contains("protetti o cambiati: 1") ||
            !cacheProgress.Any(line => line.StartsWith("Chrome · pulizia")))
            throw new Exception("Pulizia manuale delle cache recenti, protezione dei dati o avanzamento non riusciti.");
        VerifyBrowserCoverage(Path.Combine(root, "browser-fixture"), now);

        var embeddedMaintenance = PowerPlanCommand.RunEmbeddedAsync("Manutenzione-Windows.ps1", "-Modo Definizioni")
            .GetAwaiter().GetResult();
        if (embeddedMaintenance.ExitCode != 0 || embeddedMaintenance.Output.Length != 0)
            throw new Exception("Caricamento manutenzione: " + embeddedMaintenance.Output);
        string phase = null;
        var progress = PowerPlanCommand.RunEmbeddedAsync("Manutenzione-Windows.ps1",
            "-Modo Definizioni; [Console]::WriteLine('INFOAZI-FASE DISM di prova'); Write-Output 'fine'",
            value => phase = value).GetAwaiter().GetResult();
        if (phase != "DISM di prova" || progress.Output != "fine" || progress.ExitCode != 0)
            throw new Exception("La fase di manutenzione non arriva separatamente dal resoconto.");
        var batteryPreview = PowerPlanCommand.RunAsync(PowerPlanAction.Anteprima).GetAwaiter().GetResult();
        if (batteryPreview.ExitCode != 0 || !batteryPreview.Output.Contains("Soglia risparmio energia"))
            throw new Exception("Anteprima batteria: " + batteryPreview.Output);
        var desktopPreview = PowerPlanCommand.RunAsync(PowerPlanAction.Anteprima, true).GetAwaiter().GetResult();
        if (desktopPreview.ExitCode != 0 || !desktopPreview.Output.Contains("ValoreProposto") ||
            !desktopPreview.Output.Contains("Spegnimento schermo inattivo") ||
            desktopPreview.Output.Contains("Soglia risparmio energia"))
            throw new Exception("Anteprima consumi desktop: " + desktopPreview.Output);
        var maximumPreview = PowerPlanCommand.RunAsync(PowerPlanAction.Anteprima,
            maximumPerformance: true).GetAwaiter().GetResult();
        if (maximumPreview.ExitCode != 0 || !maximumPreview.Output.Contains("Soglia risparmio energia") ||
            !maximumPreview.Output.Split('\n').Any(line => line.Contains("Limite CPU (%)") &&
                line.Contains("Corrente") && line.TrimEnd().EndsWith("100")))
            throw new Exception("Anteprima prestazioni su corrente: " + maximumPreview.Output);

        VerifyLiveWinGet();
        string winget = WinGetUpdates.FindExecutable();
        if (winget != null)
        {
            var options = new System.Diagnostics.ProcessStartInfo(winget, "--version")
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
            using (var process = System.Diagnostics.Process.Start(options))
            {
                string version = process.StandardOutput.ReadToEnd().Trim();
                process.WaitForExit();
                if (process.ExitCode != 0 || !version.StartsWith("v")) throw new Exception("WinGet non si avvia.");
                Console.WriteLine("WinGet rilevato " + version);
            }
            var helpOptions = new System.Diagnostics.ProcessStartInfo(winget, "upgrade --help")
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
            using (var help = System.Diagnostics.Process.Start(helpOptions))
            {
                string listed = help.StandardOutput.ReadToEnd();
                help.WaitForExit();
                foreach (string flag in WinGetUpdates.UpgradeArguments.Split(' ').Skip(1))
                    if (!listed.Contains(flag)) throw new Exception("WinGet non documenta l’opzione " + flag);
                Console.WriteLine("Opzioni WinGet verificate tramite --help.");
            }
        }

        Console.WriteLine("OK: suite, diagnostica, anteprima batteria e pulizia selettiva su file di prova.");
        return 0;
    }

    private static void VerifyDeepCleanup(string workspace)
    {
        string root = Path.Combine(workspace, "deep-cleanup-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string old = Path.Combine(root, "old.tmp"), changed = Path.Combine(root, "changed.tmp");
            string recent = Path.Combine(root, "recent.tmp"), personal = Path.Combine(root, "document.pdf");
            foreach (string path in new[] { old, changed, recent, personal }) File.WriteAllText(path, "fixture");
            foreach (string path in new[] { old, changed, personal }) File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddDays(-80));
            var target = new JunkCleanup.Target("Fixture", root, DateTime.UtcNow.AddDays(-30),
                includeFile: file => file.Extension == ".tmp");
            var preview = DeepCleanup.Inspect(new[] { target }, null, phase => { });
            if (preview.Total != 2 || !File.Exists(old) || !File.Exists(changed) || !File.Exists(personal) || !File.Exists(recent))
                throw new Exception("L’anteprima ha incluso file non consentiti o ha modificato la cartella.");
            File.AppendAllText(changed, " changed after preview");
            TempPurgeResult result = DeepCleanup.Remove(preview.Files, null, (done, total) => { });
            if (result.Files != 1 || result.Skipped != 1 || File.Exists(old) || !File.Exists(changed) || !File.Exists(personal) || !File.Exists(recent))
                throw new Exception("La pulizia non ha rispettato la selezione e la nuova versione del file.");
            if (DeepCleanup.Inspect(new[] { target }, root, phase => { }).Total != 0)
                throw new Exception("Protezione della cartella Download mancante.");
            using (var window = new DeepCleanupWindow())
            {
                var buttons = Flatten(window).OfType<Button>().ToList();
                if (!buttons.Any(button => button.Text == "Scansione completa Defender") ||
                    buttons.Single(button => button.Text == "Elimina i file selezionati").Enabled)
                    throw new Exception("Le azioni della pulizia approfondita non sono facoltative.");
            }
            string report = DefenderFullScan.Summarize(new[] { "SIGNATURES_UPDATED", "COMPLETED", "DETECTIONS=3" });
            if (!report.Contains("terminata") || !report.Contains("3") ||
                !DefenderFullScan.Summarize(new[] { "INACTIVE" }).Contains("non è l’antivirus attivo") ||
                DefenderFullScan.Summarize(new[] { "SIGNATURES_EXISTING", "REQUESTED" }).Contains("terminata"))
                throw new Exception("I resoconti Defender non distinguono stato e rilevamenti.");
            Console.WriteLine("Pulizia approfondita: anteprima, selezione, file modificati e stato Defender verificati.");
        }
        finally { Directory.Delete(root, true); }
    }

    private static void VerifyOperationProgress()
    {
        using (var form = new Form())
        {
            var bar = new OperationProgressBar();
            form.Controls.Add(bar);
            ShowHidden(form);
            if (bar.Visible) throw new Exception("La barra appare a riposo.");
            Action<int, int> oldCounter;
            using (bar.Begin())
            {
                if (!bar.Visible || bar.Style != ProgressBarStyle.Marquee || bar.MarqueeAnimationSpeed == 0)
                    throw new Exception("Avanzamento animato non attivo.");
                oldCounter = bar.CreateCounter();
                using (bar.Begin())
                {
                    bar.Report(3, 8);
                    if (bar.Style != ProgressBarStyle.Blocks || bar.Value != 37)
                        throw new Exception("Avanzamento misurato errato.");
                }
                if (!bar.Visible) throw new Exception("Un’attività interna ha nascosto la barra.");
                bar.Report(0, 0);
                if (bar.Style != ProgressBarStyle.Marquee)
                    throw new Exception("La nuova fase non misurabile non è animata.");
            }
            if (bar.Visible) throw new Exception("La barra resta visibile dopo la conclusione.");
            using (bar.Begin())
            {
                oldCounter(8, 8);
                Application.DoEvents();
                if (bar.Style != ProgressBarStyle.Marquee)
                    throw new Exception("Aggiornamento della barra ricevuto da un’operazione precedente.");
            }
        }
        var session = new WinGetUpdates.Session();
        session.Update("  Download 37%", true);
        if (session.ProgressPercentage != 37 || OperationProgressBar.ReadPercentage("DISM · 66,2%") != 66)
            throw new Exception("Lettura dell’avanzamento di WinGet o DISM non riuscita.");
        session.Update("Installazione in corso…", false);
        if (session.ProgressPercentage != -1 || OperationProgressBar.ReadPercentage("101%") != -1)
            throw new Exception("Fase senza percentuale dichiarata mostrata come misurabile.");

        var startup = new TaskCompletionSource<string>();
        using (var home = new SuiteWindow(tempStartup: startup.Task))
        {
            ShowHidden(home);
            var activity = Flatten(home).OfType<OperationProgressBar>().Single();
            if (!activity.Visible) throw new Exception("La home non mostra le attività all’avvio.");
            startup.SetResult("4 file rimossi");
            WaitUntil(() => !activity.Visible, "La barra resta visibile dopo le attività all’avvio.");
            if (!Flatten(home).OfType<LinkLabel>().Any(link => link.Visible && link.Text == Locale.Text("Vedi resoconto di avvio")))
                throw new Exception("Il resoconto di avvio non è disponibile al termine.");
        }
        Console.WriteLine("Barra verificata a riposo, durante attese e fasi misurate, dopo la conclusione e all’avvio.");
    }

    private static void VerifyUninstaller()
    {
        const string guid = "{813C8A80-DD9B-4D63-9607-E436FCB83056}";
        var msi = new AppRemoval.App { Name = "MSI fixture", Msi = true, Key = guid };
        string exe, args;
        if (AppRemoval.PlanCommand(msi, out exe, out args) != AppRemoval.Mode.Silent ||
            !args.Equals("/x " + guid + " /quiet /norestart", StringComparison.OrdinalIgnoreCase))
            throw new Exception("Rimozione MSI silenziosa non pianificata.");
        msi.NoRemove = true;
        if (AppRemoval.CanRemove(msi)) throw new Exception("È stata accettata un’app protetta.");
        const string package = "Microsoft.WindowsNotepad_11.2510.5.0_x64__8wekyb3d8bbwe";
        if (!AppPackageRemoval.ValidIdentity(package) || AppPackageRemoval.ValidIdentity(package + "'") ||
            string.IsNullOrEmpty(AppPackageRemoval.RemovalArguments(package)))
            throw new Exception("Identità del pacchetto non convalidata.");
        var now = new DateTime(2026, 11, 28, 0, 0, 0, DateTimeKind.Utc);
        var last = now.AddDays(-96);
        var entry = new byte[72];
        BitConverter.GetBytes(last.ToFileTimeUtc()).CopyTo(entry, 60);
        if (AppUseEvidence.ParseLaunch(entry, now) != last || !AppUseEvidence.IsDormant(last, now.AddYears(-1), now) ||
            AppUseEvidence.IsDormant(last, now.AddDays(-12), now) ||
            AppUseEvidence.IsDormant(default(DateTime), default(DateTime), now) ||
            AppUseEvidence.DecodeName(@"P:\Grfg.rkr") != @"C:\Test.exe")
            throw new Exception("La proposta di app dormienti non rispetta i dati di avvio rilevati.");
        string notice;
        var installed = AppRemoval.Inventory(out notice);
        if (installed.Length == 0) throw new Exception("Inventario applicazioni: " + notice);
        using (var window = new AppUninstallWindow())
        {
            ShowHidden(window);
            var tabs = Flatten(window).OfType<TabControl>().Single();
            var apps = tabs.TabPages[0].Controls.OfType<ListView>().Single();
            var start = Flatten(window).OfType<Button>().Single(button => button.Text == "Disinstalla app selezionate");
            WaitUntil(() => apps.Items.Count > 0 && apps.Enabled, "Inventario non caricato nella finestra.");
            var rows = apps.Items.Cast<ListViewItem>().Where(row => AppRemoval.CanRemove((AppRemoval.App)row.Tag)).Take(2).ToArray();
            if (!apps.CheckBoxes || rows.Length < 2) throw new Exception("Selezione multipla non disponibile.");
            rows[0].Checked = rows[1].Checked = true;
            if (!start.Enabled || start.Text != "Disinstalla selezionate (2)" ||
                !tabs.TabPages.Cast<TabPage>().Any(tab => tab.Text == "Possibili app dormienti"))
                throw new Exception("La coda non contiene entrambe le voci scelte.");
        }
        VerifyMaintenanceCleanup(now);
        VerifyCodexCleanup(now);
        using (var cleanup = new PuliziaWindow(startOnShown: false))
        {
            var button = Flatten(cleanup).OfType<Button>().SingleOrDefault(item => item.Text == PuliziaWindow.DeveloperAppsLabel);
            if (button == null || !button.Enabled || string.IsNullOrWhiteSpace(button.AccessibleDescription))
                throw new Exception("Pulsante per la pulizia mirata delle app non disponibile.");
        }
        Console.WriteLine("Inventario, selezione multipla, app dormienti, manutenzione e pulizia Codex verificati.");
    }

    private static void VerifyCodexCleanup(DateTime now)
    {
        string temp = TempCleanup.SafeRoot(Path.GetTempPath());
        string fixture = Path.Combine(temp, "infoazi-codex-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(fixture);
        try
        {
            string local = Path.Combine(fixture, "Local"), roaming = Path.Combine(fixture, "Roaming");
            string storage = Path.Combine(local, "Packages", CodexCacheCleanup.Family, "LocalCache");
            string browser = Path.Combine(storage, @"Roaming\Codex\web\Codex");
            var cacheFiles = new[] {
                @"Default\Cache\http.bin", @"codex-browser-app\Code Cache\compiled.bin",
                @"Profile 2\GPUCache\gpu.bin", @"GPUPersistentCache\index.db"
            }.Select(path => Path.Combine(browser, path)).ToArray();
            var protectedFiles = new[] {
                @"Default\Network\Cookies", @"Default\Session Storage\state", @"Default\Local Storage\store",
                @"Default\Service Worker\CacheStorage\offline", @"artifact-sessions\record.json"
            }.Select(path => Path.Combine(browser, path)).ToArray();
            string log = Path.Combine(storage, @"Local\Codex\Logs\old.log");
            string freshLog = Path.Combine(storage, @"Local\Codex\Logs\current.log");
            string logData = Path.Combine(storage, @"Local\Codex\Logs\diagnostic.json");
            string runtime = Path.Combine(storage, @"Local\pip\cache\wheels\cached.whl");
            foreach (string path in cacheFiles.Concat(protectedFiles).Concat(new[] { log, freshLog, logData, runtime }))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllText(path, "Codex cleanup fixture");
                if (path != freshLog && !cacheFiles.Contains(path)) File.SetLastWriteTimeUtc(path, now.AddDays(-35));
            }

            bool closed = true;
            var targets = CodexCacheCleanup.Targets(local, roaming, now, () => closed, () => closed).ToArray();
            if (targets.Length != 6 || CodexCacheCleanup.EstimateBrowserBytes(local, roaming, now, message => { }) !=
                cacheFiles.Sum(file => new FileInfo(file).Length))
                throw new Exception("Profili o stima delle cache Codex incompleti.");

            closed = false;
            var whileOpen = CodexCacheCleanup.Targets(local, roaming, now, () => closed, () => closed).ToArray();
            if (whileOpen.Length != 1 || whileOpen[0].Folder != Path.GetDirectoryName(log))
                throw new Exception("Una cache Codex attiva è stata autorizzata.");
            var interrupted = TempCleanup.PurgeFolder(Path.GetDirectoryName(cacheFiles[0]), DateTime.MaxValue,
                true, true, null, canContinue: () => false);
            if (!interrupted.Interrupted || !File.Exists(cacheFiles[0]))
                throw new Exception("La pulizia non si è interrotta alla riapertura di Codex.");

            closed = true;
            var report = JunkCleanup.CleanTargets(targets, message => { }, summarize: true);
            if (!report.StartsWith("6 file rimossi in totale", StringComparison.Ordinal) ||
                cacheFiles.Any(File.Exists) || File.Exists(log) || File.Exists(runtime) ||
                protectedFiles.Any(path => !File.Exists(path)) || !File.Exists(freshLog) || !File.Exists(logData))
                throw new Exception("Selezione dei file rimovibili di Codex errata: " + report);

            const string package = @"C:\Program Files\WindowsApps\OpenAI.Codex_26.1120.6357.0_x64__2p2nqsd0c76g0\app\";
            if (!CodexCacheCleanup.IsDesktopImage("ChatGPT", package + "ChatGPT.exe", local) ||
                CodexCacheCleanup.IsDesktopImage("Codex", package + @"resources\codex.exe", local))
                throw new Exception("Rilevamento del browser Codex non valido.");
        }
        finally
        {
            string safe = TempCleanup.SafeRoot(fixture);
            if (AppRemoval.IsInside(safe, temp)) Directory.Delete(safe, true);
        }
    }

    private static void VerifyMaintenanceCleanup(DateTime now)
    {
        string fixture = Path.Combine(Path.GetTempPath(), "infoazi-maintenance-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(fixture);
        string stale = Path.Combine(fixture, "stale.tmp"), recent = Path.Combine(fixture, "recent.tmp");
        var versions = new[] { "app-1.0.0", "app-2.0.0", "app-3.0.0" };
        try
        {
            foreach (string version in versions)
            {
                string folder = Path.Combine(fixture, version);
                Directory.CreateDirectory(folder);
                File.WriteAllText(Path.Combine(folder, "Demo.exe"), "test");
                Directory.SetLastWriteTimeUtc(folder, now.AddDays(-40));
            }
            string[] candidates = DeveloperAppCleanup.Obsolete(fixture, "Demo", new Version(3, 0, 0), now);
            if (candidates.Length != 1 || Path.GetFileName(candidates[0]) != versions[0] ||
                DeveloperAppCleanup.Obsolete(fixture, "Demo", new Version(2, 0, 0), now).Length != 0)
                throw new Exception("Versione attiva o di ripristino non preservata.");
            File.WriteAllText(stale, "old");
            File.WriteAllText(recent, "new");
            File.SetLastWriteTimeUtc(stale, now.AddDays(-31));
            File.SetLastWriteTimeUtc(recent, now.AddDays(-2));
            var result = InfoAziMaintenanceService.CleanOldSystemFiles(fixture, now, () => false);
            if (result.Files != 1 || File.Exists(stale) || !File.Exists(recent))
                throw new Exception("Pulizia periodica o conservazione dei file recenti non verificata.");
        }
        finally
        {
            File.Delete(stale);
            File.Delete(recent);
            foreach (string version in versions)
            {
                string folder = Path.Combine(fixture, version);
                File.Delete(Path.Combine(folder, "Demo.exe"));
                Directory.Delete(folder);
            }
            Directory.Delete(fixture);
        }
    }

    private static void VerifyEnergyProfiles(string workspace)
    {
        Application.EnableVisualStyles();
        foreach (bool english in new[] { false, true })
        {
            Locale.SetEnglish(english, remember: false);
            using (var window = new PowerPlanWindow())
            {
                ShowHidden(window);
                var selector = Flatten(window).OfType<ComboBox>().Single();
                var readout = Flatten(window).OfType<TextBox>().Single();
                var profiles = new[] { Locale.Text(PowerPlanWindow.EverydayProfileName), Locale.Text("Prestazioni massime"),
                    Locale.Text("Ufficio"), "Gaming", Locale.Text("Lettura"), Locale.Text("Massimo risparmio"),
                    Locale.Text(PowerPlanWindow.AdaptiveProfileName) };
                if (!profiles.SequenceEqual(selector.Items.Cast<string>()) || selector.SelectedIndex != profiles.Length - 1)
                    throw new Exception("Profili mancanti o scelta predefinita errata.");
                WaitForPreview(selector);
                for (int i = 0; i < profiles.Length; i++)
                {
                    selector.SelectedIndex = i;
                    WaitForPreview(selector);
                    if (!readout.Text.Contains(Locale.Text("Wi-Fi (prestazioni massime)")))
                        throw new Exception("Anteprima Wi-Fi mancante: " + profiles[i]);
                    if (i == 0) SaveWindowImage(window, Path.Combine(workspace, english ? "power-profiles-en.png" : "power-profiles-it.png"));
                }
            }
        }
        Locale.SetEnglish(false, remember: false);
        if (AdaptivePower.SelectScenario(false, -1, false) != AdaptivePower.Scenario.MainsLight ||
            AdaptivePower.SelectScenario(false, -1, true) != AdaptivePower.Scenario.MainsDemanding ||
            AdaptivePower.SelectScenario(true, 50, false) != AdaptivePower.Scenario.BatteryLight ||
            AdaptivePower.SelectScenario(true, 50, true) != AdaptivePower.Scenario.BatteryDemanding ||
            AdaptivePower.SelectScenario(true, 49, true, true) != AdaptivePower.Scenario.BatterySaving ||
            AdaptivePower.SelectScenario(false, -1, false, true) != AdaptivePower.Scenario.MainsEthernet)
            throw new Exception("La selezione automatica non rispetta corrente, carico e soglia del 49%.");
        Console.WriteLine("OK: sette profili, scenari adattivi, soglia 49% e anteprime Wi-Fi bilingui.");
    }

    private static void VerifyConnectionRecovery()
    {
        using (var buffer = new MemoryStream())
        {
            int calls = 0;
            InfoAziUpdater.RetryDownload(buffer, () =>
            {
                if (++calls == 1)
                {
                    buffer.WriteByte(9);
                    throw new System.Net.WebException("fixture", System.Net.WebExceptionStatus.ConnectionClosed);
                }
                buffer.Write(new byte[] { 1, 2 }, 0, 2);
            }, CancellationToken.None, null);
            if (calls != 2 || !buffer.ToArray().SequenceEqual(new byte[] { 1, 2 }))
                throw new Exception("Il download non è ripartito con una copia vuota.");
            foreach (int code in new[] { 225, 226 })
            {
                calls = 0;
                var block = new IOException("fixture", unchecked((int)(0x80070000u | (uint)code)));
                bool refused = false;
                try { InfoAziUpdater.RetryDownload(buffer, () => { calls++; throw block; }, CancellationToken.None, null); }
                catch (IOException error) { refused = InfoAziUpdater.IsSecurityBlock(error); }
                if (calls != 1 || !refused) throw new Exception("Un blocco antivirus non va riprovato.");
            }
        }
        int attempts = 0, pauses = 0;
        int value = BackupEngine.RetrySmb(() =>
        {
            if (++attempts < 3) throw new IOException("fixture", unchecked((int)0x80070040));
            return 17;
        }, attempt => pauses++);
        if (value != 17 || attempts != 3 || pauses != 2) throw new Exception("Riconnessione SMB non verificata.");
        bool missing = false;
        try { BackupEngine.RetrySmb<int>(() => { throw new IOException("fixture", unchecked((int)0x80070003)); },
            attempt => { throw new InvalidOperationException("Cartella assente: evitare tentativi di riconnessione."); }); }
        catch (IOException error) { missing = error.HResult == unchecked((int)0x80070003); }
        bool signatureRejected = false;
        try { BackupEngine.RetrySmb<int>(() => { throw new IOException("fixture", unchecked((int)0x80090006)); },
            attempt => { throw new InvalidOperationException("Errore di firma: evitare tentativi di riconnessione."); }); }
        catch (IOException error) { signatureRejected = error.InnerException != null && error.Message.Contains("SMB"); }
        if (!missing || !signatureRejected) throw new Exception("Errori SMB permanenti non distinti.");
        Console.WriteLine("OK: download interrotto, blocco antivirus e rete SMB verificati con errori di prova.");
    }

    private static void VerifyBackupHistory(string workspace)
    {
        string root = Directory.CreateDirectory(Path.Combine(workspace, "h-" + Guid.NewGuid().ToString("N").Substring(0, 8))).FullName;
        string source = Directory.CreateDirectory(Path.Combine(root, "Documenti")).FullName;
        string target = Directory.CreateDirectory(Path.Combine(root, "Archivio")).FullName;
        string restore = Directory.CreateDirectory(Path.Combine(root, "Recupero")).FullName;
        string account = Directory.CreateDirectory(Path.Combine(target, "InfoAzi Backup", BackupEngine.AccountId())).FullName;
        File.WriteAllText(Path.Combine(Directory.CreateDirectory(Path.Combine(account, BackupEngine.DataFolderName(account))).FullName, "legacy.txt"), "da preservare");
        string file = Path.Combine(source, "lettera.txt");
        string repeat = Path.Combine(source, "copia.txt");
        string deleted = Path.Combine(source, "rimosso.txt");
        Directory.CreateDirectory(Path.Combine(source, "Vuota"));
        File.WriteAllText(file, "prima");
        File.WriteAllText(repeat, "prima");
        File.WriteAllText(deleted, "da ricuperare");
        DateTime previousTime = File.GetLastWriteTimeUtc(file);
        var plan = new[] { source, target, "", "", "" };
        var phases = new List<string>();
        var first = BackupEngine.CopyPlan(plan, target, () => { }, progress: phases.Add);
        if (first.Files != 2 || first.Unchanged != 1 || first.Skipped != 0 || first.Version == null)
            throw new Exception("Primo punto di ripristino o deduplicazione non corretti: " + string.Join(" · ", first.Unavailable));
        if (!phases.Any(phase => phase.Contains("lettera.txt")) || !phases.Last().Contains("punto di ripristino"))
            throw new Exception("Il backup non ha comunicato file corrente e salvataggio del punto di ripristino.");
        File.WriteAllText(file, "dopo!");
        File.SetLastWriteTimeUtc(file, previousTime);
        File.Delete(deleted);
        var second = BackupEngine.CopyPlan(plan, target, () => { });
        if (second.Files != 1 || second.Unchanged != 1 || second.Skipped != 0)
            throw new Exception("Il backup non ha riconosciuto una modifica con data e dimensione identiche.");
        int bad;
        var versions = BackupHistory.ReadTimeline(BackupHistory.ResolveAccount(target), out bad);
        if (versions.Count != 2 || bad != 0 || versions[0].Date < versions[1].Date) throw new Exception("Cronologia non ordinata.");
        var old = BackupHistory.Read(versions[1]);
        var current = BackupHistory.Read(versions[0]);
        var oldFile = old.Entries.Values.Single(entry => entry.Name == "lettera.txt");
        var currentFile = current.Entries.Values.Single(entry => entry.Name == "lettera.txt");
        if (oldFile.Digest == currentFile.Digest || current.Entries.Values.Any(entry => entry.Name == "rimosso.txt") ||
            !old.Entries.Values.Any(entry => entry.Name == "rimosso.txt") || BackupHistory.OriginalParent(old, oldFile) != source)
            throw new Exception("Versione vecchia, file cancellato o percorso originale non ricostruiti.");
        Action<int, int, string> noProgress = (number, total, name) => { };
        File.WriteAllText(Path.Combine(restore, "lettera.txt"), "da conservare");
        BackupHistory.Restore(old, oldFile, restore, CancellationToken.None, noProgress);
        if (File.ReadAllText(Path.Combine(restore, "lettera.txt")) != "da conservare" ||
            File.ReadAllText(Path.Combine(restore, "lettera (ripristinato 1).txt")) != "prima")
            throw new Exception("Il ripristino deve conservare i file esistenti.");
        var rootItem = old.Entries.Values.Single(entry => Path.GetDirectoryName(entry.Relative) == "");
        var recovered = BackupHistory.Restore(old, rootItem, restore, CancellationToken.None, noProgress);
        if (recovered.Files != 3 || !Directory.Exists(Path.Combine(restore, "Documenti", "Vuota")) ||
            File.ReadAllText(Path.Combine(restore, "Documenti", "rimosso.txt")) != "da ricuperare")
            throw new Exception("Il ripristino della cartella ha perso file o sottocartelle vuote.");
        string objectPath = Path.Combine(BackupHistory.PathFor(account), "Objects", currentFile.Digest.Substring(0, 2), currentFile.Digest);
        File.WriteAllText(objectPath, "!!!!!");
        bool rejected = false;
        try { BackupHistory.Restore(current, currentFile, restore, CancellationToken.None, noProgress); }
        catch (IOException) { rejected = true; }
        if (!rejected || Directory.EnumerateFiles(restore, ".ripristino-*").Any()) throw new Exception("Oggetto corrotto o file parziale accettato.");
        var repaired = BackupEngine.CopyPlan(plan, target, () => { });
        if (repaired.Files != 1) throw new Exception("Una nuova copia deve riparare il contenuto deteriorato.");
        BackupHistory.Restore(current, currentFile, restore, CancellationToken.None, noProgress);
        if (File.ReadAllText(Path.Combine(restore, "lettera (ripristinato 2).txt")) != "dopo!") throw new Exception("Riparazione non riuscita.");
        File.WriteAllText(Path.Combine(BackupHistory.PathFor(account), "Versions", "rovinato.xml"), "<danneggiato>");
        if (BackupHistory.ReadTimeline(account, out bad).Count != 3 || bad != 1 ||
            File.ReadAllText(Path.Combine(account, BackupEngine.DataFolderName(account), "legacy.txt")) != "da preservare")
            throw new Exception("Illeggibili o backup precedente alterati.");
        Application.EnableVisualStyles();
        using (var window = new BackupHistoryWindow(target))
        {
            ShowHidden(window);
            var items = Flatten(window).OfType<ListView>().Single();
            WaitUntil(() => items.Items.Count > 0, "La cronologia non ha caricato le origini.");
            SaveWindowImage(window, Path.Combine(workspace, "backup-history-it.png"));
        }
        Console.WriteLine("OK: cronologia reale, contenuti identici, file cancellati, cartelle vuote, collisioni e integrità del ripristino.");
    }

    private static void VerifyPrivacyBackup(string workspace)
    {
        string xml = "<WLANProfile><MSM><security><authEncryption><authentication>{0}</authentication>" +
            "</authEncryption></security></MSM><MacRandomization><enableRandomization>true</enableRandomization>" +
            "<randomizeEveryday>{1}</randomizeEveryday></MacRandomization></WLANProfile>";
        if (NetworkPrivacy.ParseWifiProfile("test", string.Format(xml, "WPA2PSK", "true")).Mode != "daily" ||
            NetworkPrivacy.ParseWifiProfile("test", string.Format(xml, "WPA2PSK", "false")).Mode != "yes")
            throw new Exception("Modalità MAC Wi-Fi non interpretata.");
        try
        {
            NetworkPrivacy.ParseWifiProfile("test", string.Format(xml, "WPA2", "true"));
            throw new Exception("Il profilo Wi-Fi aziendale è stato accettato.");
        }
        catch (IOException) { }
        if (NetworkPrivacy.NormalizeDns("9.9.9.9, 149.112.112.112", false) != "9.9.9.9,149.112.112.112" ||
            NetworkPrivacy.NormalizeDns("2620:fe:0:0:0:0:0:9", true) != "2620:fe::9")
            throw new Exception("Normalizzazione DNS non riuscita.");
        string volume = @"\\?\Volume{24fb4d0a-c75b-4236-a8ce-ebe6d47691de}\";
        var destination = BackupEngine.Destination.Decode(new BackupEngine.Destination(@"F:\Backup", volume, true, true).Encode());
        if (!destination.ManagedUsb || destination.EjectAfterCopy || destination.Volume != volume ||
            !ManagedBackupDisk.ValidEnrollment(new[] { volume, "usb-fixture" }) ||
            !ManagedBackupDisk.IsEligible(7, false, false, false, false) ||
            ManagedBackupDisk.IsEligible(7, true, false, false, false) ||
            ManagedBackupDisk.IsEligible(17, false, false, false, false))
            throw new Exception("Validazione del disco USB non riuscita.");
        if (!BackupShadowCopy.IsShadowDevice(@"\\?\GLOBALROOT\Device\HarddiskVolumeShadowCopy42") ||
            BackupShadowCopy.IsShadowDevice(@"\\?\GLOBALROOT\Device\HarddiskVolumeShadowCopy42\Altro") ||
            BackupShadowCopy.LocalRoot(@"C:\Users\Demo") != @"C:\" ||
            BackupShadowCopy.LocalRoot(@"\\server\share") != null)
            throw new Exception("Validazione dei percorsi VSS non riuscita.");
        var fixture = Path.Combine(workspace, "backup-vss-qa-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(fixture);
        string file = Path.Combine(fixture, "origíne.txt");
        try
        {
            File.WriteAllText(file, "Shadow Copy");
            var entry = BackupShadowCopy.Entries(TempCleanup.ExtendedPath(fixture) + "\\*").Single();
            using (var stream = new StreamReader(BackupShadowCopy.OpenFile(TempCleanup.ExtendedPath(file))))
                if (entry.Name != "origíne.txt" || entry.Length != 11 || stream.ReadToEnd() != "Shadow Copy")
                    throw new Exception("Lettura file con l’API nativa del backup non riuscita.");
        }
        finally
        {
            File.Delete(file);
            Directory.Delete(fixture);
        }
        string installedVersion = Assembly.GetExecutingAssembly().GetName().Version.ToString(3);
        using (var credits = InfoAziBrand.Credits())
            if (!credits.Text.EndsWith(" · Versione " + installedVersion, StringComparison.Ordinal))
                throw new Exception("Versione del software mancante dai credits italiani.");
        Locale.SetEnglish(true, remember: false);
        if (Locale.Text("Privacy Internet") != "Internet privacy")
            throw new Exception("Localizzazione non caricata.");
        using (var credits = InfoAziBrand.Credits())
        {
            if (credits.Text != "infoazi.net · Developed by Beppe Del Sole · Version " + installedVersion ||
                !credits.AccessibleName.EndsWith("Version " + installedVersion, StringComparison.Ordinal) ||
                credits.Links.Count != 1 || !Equals(credits.Links[0].LinkData, InfoAziBrand.Website))
                throw new Exception("Versione del software mancante dai credits inglesi.");
        }
        Console.WriteLine("Privacy, formato piano USB e lettura nativa: verifica riuscita.");
    }

    private static System.Collections.Generic.IEnumerable<Control> Flatten(Control control)
    {
        yield return control;
        foreach (Control child in control.Controls)
            foreach (Control descendant in Flatten(child)) yield return descendant;
    }

    private static void ClickBackupBrowser(Button button)
    {
        button.BeginInvoke(new Action(() => button.PerformClick()));
    }

    private static void VerifyLegacyUpdate(string application, string feed, string expectedPackage)
    {
        var legacy = Assembly.LoadFile(Path.GetFullPath(application));
        var updater = legacy.GetType("InfoAziUpdater", true);
        const BindingFlags staticMembers = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        const BindingFlags fields = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        using (var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20)))
        {
            bool online = feed == "-";
            object release = online
                ? updater.GetMethod("ReadFeed", staticMembers).Invoke(null, new object[] { deadline.Token })
                : updater.GetMethod("ParseFeed", staticMembers).Invoke(null, new object[] { File.ReadAllBytes(feed) });
            var version = (Version)release.GetType().GetField("Version", fields).GetValue(release);
            string licenseDigest = (string)release.GetType().GetField("LicenseDigest", fields).GetValue(release);
            string acceptedDigest;
            using (var terms = legacy.GetManifestResourceStream("InfoAzi.Terms.rtf"))
            using (var sha = SHA256.Create())
                acceptedDigest = BitConverter.ToString(sha.ComputeHash(terms)).Replace("-", "").ToLowerInvariant();
            if (version.ToString(3) != Assembly.GetExecutingAssembly().GetName().Version.ToString(3) ||
                version <= legacy.GetName().Version || acceptedDigest != licenseDigest)
                throw new Exception("La versione precedente non può installare il nuovo MSI con le condizioni accettate.");
            if (online)
            {
                string target = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(expectedPackage)),
                    "verifica-legacy-" + Guid.NewGuid().ToString("N") + ".msi");
                try
                {
                    updater.GetMethod("Download", staticMembers).Invoke(null, new object[] { release, target, deadline.Token, null });
                    if (!File.ReadAllBytes(expectedPackage).SequenceEqual(File.ReadAllBytes(target)))
                        throw new Exception("Il client precedente ha ricevuto un MSI diverso.");
                }
                finally { File.Delete(target); }
            }
            Console.WriteLine("OK: client " + legacy.GetName().Version.ToString(3) + " → " + version.ToString(3) +
                (online ? ", firma, licenza e download HTTPS." : ", firma e licenza sul manifesto locale."));
        }
    }

    private static void ShowHidden(Form form)
    {
        if (!(SynchronizationContext.Current is WindowsFormsSynchronizationContext))
            SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
        form.ShowInTaskbar = false;
        form.StartPosition = FormStartPosition.Manual;
        form.Location = new Point(-10000, -10000);
        form.Show();
        Application.DoEvents();
    }

    private static void VerifyLiveWinGet()
    {
        var start = new ProcessStartInfo(Application.ExecutablePath, "--winget-output-fixture")
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true
        };
        var session = new WinGetUpdates.Session();
        using (var window = new OneClickWindow(null, startOnShown: false, mode: OneClickMode.WinGet))
        using (var monitor = new System.Windows.Forms.Timer { Interval = 80 })
        {
            window.ShowInTaskbar = false;
            window.StartPosition = FormStartPosition.Manual;
            window.Location = new Point(-10000, -10000);
            var report = Flatten(window).OfType<TextBox>().Single();
            var status = DialogStatus(window);
            var activity = Flatten(window).OfType<OperationProgressBar>().Single();
            var deadline = new Stopwatch();
            bool live = false, completed = false;
            Task windowTask = null;
            window.Shown += (sender, args) =>
            {
                deadline.Start();
                session.Completion = WinGetUpdates.ReadProcessAsync(start, session);
                windowTask = (Task)typeof(OneClickWindow).GetMethod("ShowWinGetAsync",
                    BindingFlags.Instance | BindingFlags.NonPublic).Invoke(window, new object[] { session });
                monitor.Start();
            };
            monitor.Tick += (sender, args) =>
            {
                if (!session.Completion.IsCompleted && report.Text.Contains("Download 37%") &&
                    !report.Text.Contains("\u001b[") && status.Text.StartsWith("WinGet in corso") &&
                    activity.Visible && activity.Style == ProgressBarStyle.Blocks && activity.Value == 37)
                    live = true;
                completed = windowTask.IsCompleted && report.Text.Contains("0x00000005") &&
                    report.Text.Contains("Download 100%") && report.Text.Contains("Dettaglio simulato") && !activity.Visible;
                if (completed || deadline.Elapsed > TimeSpan.FromSeconds(6)) window.Close();
            };
            Application.Run(window);
            if (!live || !completed) throw new Exception("Avanzamento o esito WinGet non visibile nella finestra.");
        }
        Console.WriteLine("OK: resoconto WinGet in diretta, aggiornamenti di riga e codice di uscita.");
    }

    private static void CaptureProgressVideo(string directory)
    {
        Directory.CreateDirectory(directory);
        var start = new ProcessStartInfo(Application.ExecutablePath, "--progress-winget-fixture")
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = System.Text.Encoding.UTF8
        };
        var session = new WinGetUpdates.Session();
        using (var window = new OneClickWindow(null, startOnShown: false, mode: OneClickMode.WinGet))
            CaptureProgressFrames(window, directory, "winget", () =>
            {
                session.Completion = WinGetUpdates.ReadProcessAsync(start, session);
                return (Task)typeof(OneClickWindow).GetMethod("ShowWinGetAsync", BindingFlags.Instance | BindingFlags.NonPublic)
                    .Invoke(window, new object[] { session });
            });

        string fixture = Path.Combine(Path.GetFullPath(directory), "fixture-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(fixture);
        for (int i = 0; i < 425; i++) File.WriteAllText(Path.Combine(fixture, i + ".tmp"), "File temporaneo di prova.");
        try
        {
            using (var window = new PuliziaWindow(startOnShown: false))
            {
                Func<Action<string>, Action<int, int>, Task<string>> run = (status, count) => Task.Run(() =>
                {
                    status("Preparazione della cartella temporanea di prova…");
                    Thread.Sleep(850);
                    var result = TempCleanup.EmptyFolder(fixture, status, (completed, total) =>
                    {
                        count(completed, total);
                        if (total > 0) Thread.Sleep(240);
                    });
                    if (result.Files != 425 || !result.IsEmpty) throw new Exception("Pulizia della cartella di prova incompleta.");
                    return string.Format("{0} file rimossi · {1} liberati.{2}Pulizia di prova conclusa.",
                        result.Files, WindowsToolWindow.FormatBytes(result.Bytes), Environment.NewLine);
                });
                CaptureProgressFrames(window, directory, "pulizia", () => (Task)typeof(PuliziaWindow)
                    .GetMethod("RunCleanupAsync", BindingFlags.Instance | BindingFlags.NonPublic)
                    .Invoke(window, new object[] { "Preparazione della pulizia…", run }));
            }
        }
        finally
        {
            if (Directory.Exists(fixture) && !Directory.EnumerateFileSystemEntries(fixture).Any())
                Directory.Delete(fixture);
        }
    }

    private static void CaptureProgressFrames(Form window, string directory, string prefix, Func<Task> run)
    {
        window.ShowInTaskbar = false;
        window.StartPosition = FormStartPosition.Manual;
        window.Location = new Point(-10000, -10000);
        var activity = Flatten(window).OfType<OperationProgressBar>().Single();
        var clock = new Stopwatch();
        var values = new HashSet<int>();
        var trace = new List<string> { "frame,elapsed_ms,bar,y,height" };
        bool animated = false, finished = false;
        int frame = 0;
        long completedAt = -1;
        Task work = null;
        using (var monitor = new System.Windows.Forms.Timer { Interval = 100 })
        {
            window.Shown += (sender, args) =>
            {
                clock.Start();
                work = run();
                monitor.Start();
            };
            monitor.Tick += (sender, args) =>
            {
                string state = "none";
                if (activity.Visible)
                {
                    if (activity.Style == ProgressBarStyle.Marquee) { animated = true; state = "marquee"; }
                    else { values.Add(activity.Value); state = activity.Value.ToString(); }
                }
                int top = activity.Visible ? activity.PointToScreen(Point.Empty).Y - window.Top : 0;
                trace.Add(frame + "," + clock.ElapsedMilliseconds + "," + state + "," + top + "," + activity.Height);
                SaveWindowImage(window, Path.Combine(directory, prefix + "-" + (frame++).ToString("D4") + ".png"));
                if (work.IsCompleted && completedAt < 0) completedAt = clock.ElapsedMilliseconds;
                if (completedAt >= 0 && clock.ElapsedMilliseconds - completedAt >= 900)
                {
                    finished = !activity.Visible;
                    window.Close();
                }
                else if (clock.Elapsed > TimeSpan.FromSeconds(25)) window.Close();
            };
            Application.Run(window);
        }
        if (work != null && work.IsFaulted) throw work.Exception;
        if (!finished || !animated || values.Count < 5) throw new Exception("Registrazione dell’avanzamento incompleta: " + prefix);
        File.WriteAllLines(Path.Combine(directory, prefix + "-frames.csv"), trace);
        Console.WriteLine(prefix + ": " + frame + " fotogrammi, " + values.Count + " valori di avanzamento e attese animate.");
    }

    private static void CaptureWinGetDemo(string directory)
    {
        var start = new ProcessStartInfo(Application.ExecutablePath, "--winget-demo-fixture")
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        var session = new WinGetUpdates.Session();
        using (var window = new OneClickWindow(null, startOnShown: false))
        using (var monitor = new System.Windows.Forms.Timer { Interval = 60 })
        {
            window.ShowInTaskbar = false;
            window.StartPosition = FormStartPosition.Manual;
            window.Location = new Point(-10000, -10000);
            var output = Flatten(window).OfType<TextBox>().Single();
            var close = Flatten(window).OfType<Button>().Single(button => button.Text == "Chiudi");
            close.Enabled = false;
            var cues = new[] { "Ricerca degli aggiornamenti", "37%", "72%", "Installazione di", "WinGet ha concluso" };
            var deadline = new Stopwatch();
            int captured = 0;
            window.Shown += (sender, args) =>
            {
                deadline.Start();
                session.Completion = WinGetUpdates.ReadProcessAsync(start, session);
                typeof(OneClickWindow).GetMethod("ShowWinGetAsync", BindingFlags.Instance | BindingFlags.NonPublic)
                    .Invoke(window, new object[] { session });
                monitor.Start();
            };
            monitor.Tick += (sender, args) =>
            {
                if (captured < cues.Length && output.Text.Contains(cues[captured]))
                {
                    if (captured == cues.Length - 1)
                    {
                        close.Enabled = true;
                        DemoStatus(window, "Aggiornamento di prova completato.");
                    }
                    using (var image = new Bitmap(window.Width, window.Height))
                    {
                        window.DrawToBitmap(image, new Rectangle(0, 0, image.Width, image.Height));
                        image.Save(Path.Combine(directory, "demo-winget-" + captured + ".png"));
                    }
                    captured++;
                }
                if (captured == cues.Length || deadline.Elapsed > TimeSpan.FromSeconds(8)) window.Close();
            };
            Application.Run(window);
            if (captured != cues.Length) throw new Exception("Sequenza WinGet incompleta.");
            Console.WriteLine("Acquisite cinque schermate WinGet dalla finestra InfoAzi.");
        }
    }

    private static void WaitUntil(Func<bool> ready, string failure)
    {
        var limit = Stopwatch.StartNew();
        while (!ready() && limit.Elapsed < TimeSpan.FromSeconds(16))
        {
            Application.DoEvents();
            Thread.Sleep(30);
        }
        Application.DoEvents();
        if (!ready()) throw new Exception(failure);
    }

    private static void VerifyResponsiveText(string directory)
    {
        Application.EnableVisualStyles();
        foreach (bool english in new[] { false, true })
        {
            Locale.SetEnglish(english, remember: false);
            using (var home = new SuiteWindow { ShowInTaskbar = false, Opacity = 0 })
            {
                home.Show();
                Application.DoEvents();
                Rectangle area = Screen.FromControl(home).WorkingArea;
                int expectedWidth = Math.Min(CleanerTheme.Scale(1240), area.Width - 22 - (home.Width - home.ClientSize.Width));
                if (home.ClientSize.Width < expectedWidth || !area.Contains(home.Bounds))
                    throw new Exception("La finestra iniziale non usa la larghezza prevista nell’area disponibile: " + home.Bounds);
                var cards = Flatten(home).OfType<CleanerFeaturePanel>().Single();
                var actions = Flatten(cards).OfType<CleanerButton>().ToArray();
                if (actions.Length != 2 || actions.Any(button => button.Width < button.GetPreferredSize(Size.Empty).Width))
                    throw new Exception("Pulsanti One Click tagliati nella finestra iniziale.");
                if (!home.Font.Equals(SystemFonts.MessageBoxFont) ||
                    actions.Any(button => !button.Font.Bold || button.Font.SizeInPoints <= home.Font.SizeInPoints) ||
                    (!SystemInformation.HighContrast && (actions[0].BackColor == actions[1].BackColor ||
                        actions.Any(button => button.FlatAppearance.BorderSize < 2))))
                    throw new Exception("Le azioni principali richiedono testi più grandi e contrasti distinti.");
                Console.WriteLine("Finestra iniziale: " + home.Width + " × " + home.Height + " (" + (english ? "EN" : "IT") + ").");
            }
            using (var home = new SuiteWindow())
            {
                home.Size = new Size(700, 610);
                ShowHidden(home);
                var navigation = Flatten(home).OfType<TabControl>().Single();
                var network = navigation.TabPages.Cast<TabPage>().Single(page => page.Text == Locale.Text("Rete e VPN"));
                int tileCount = 0;
                foreach (TabPage page in navigation.TabPages)
                {
                    navigation.SelectedTab = page;
                    Application.DoEvents();
                    if (page.Controls.OfType<SystemOverview>().Any()) continue;
                    var tiles = Flatten(page).OfType<CleanerButton>().ToArray();
                    if (tiles.Any(tile => tile.Height < tile.TileHeightForWidth(tile.Width)))
                        throw new Exception("Alcune schede non riservano abbastanza spazio per il testo.");
                    if (page == network && tiles.Any(tile => tile.Bottom > tile.Parent.Parent.ClientSize.Height))
                        throw new Exception("Alcuni strumenti di rete sono fuori dalla finestra.");
                    tileCount += tiles.Length;
                }
                if (tileCount != 15 || !Flatten(network).OfType<CleanerButton>().Any(tile => tile.Text == Locale.Text(TailscaleWindow.Title)))
                    throw new Exception("Mancano strumenti nella schermata iniziale.");
                navigation.SelectedTab = network;
                Application.DoEvents();
                SaveWindowImage(home, Path.Combine(directory, english ? "rete-e-vpn-en.png" : "rete-e-vpn-it.png"));
                navigation.SelectedIndex = 0;
                var feature = Flatten(home).OfType<CleanerFeaturePanel>().Single();
                var actions = Flatten(feature).OfType<CleanerButton>().ToArray();
                foreach (var action in actions)
                {
                    Size preferred = action.GetPreferredSize(Size.Empty);
                    if (action.Width < preferred.Width || action.Height < preferred.Height)
                        throw new Exception("Etichetta One Click con spazio insufficiente: " + action.Text);
                }
                if (actions.Length != 2 || actions[0].Text != Locale.Text(OneClickWindow.CleanLabel) ||
                    actions[1].Text != Locale.Text(OneClickWindow.ButtonLabel) || actions[0].Left >= actions[1].Left ||
                    actions[0].Top != actions[1].Top || actions.Any(action => action.Height < CleanerTheme.Scale(68)))
                    throw new Exception("Pulsanti grandi attesi con pulizia a sinistra e aggiornamenti a destra.");
                var marks = Flatten(home).OfType<PictureBox>().ToArray();
                var logo = marks.Single(picture => picture.AccessibleName == Locale.Text(InfoAziBrand.MarkLabel));
                if (!marks.Any(picture => picture.AccessibleName == Locale.Text("Logo InfoAzi") &&
                    picture.Image != null && picture.Width >= CleanerTheme.Scale(170)))
                    throw new Exception("Marchio del produttore assente o troppo piccolo.");
                if (logo.Width < CleanerTheme.Scale(62) || logo.Height < CleanerTheme.Scale(62))
                    throw new Exception("Logo ancora troppo piccolo.");
                VerifyHomeAssistant(home);
                CaptureDemo(home, directory, english ? "testo-home-en" : "testo-home-it");
                int featureHeight = feature.Height;
                if (featureHeight > CleanerTheme.Scale(150))
                    throw new Exception("La testata One Click occupa più spazio necessario. Altezza: " + featureHeight);
                home.MinimumSize = new Size(520, 580);
                home.Size = new Size(560, 625);
                ShowHidden(home);
                if (actions[1].Top != actions[0].Top || actions.Any(action => action.Width < action.GetPreferredSize(Size.Empty).Width))
                    throw new Exception("A finestra stretta devono restare visibili entrambi i pulsanti affiancati.");
                CaptureDemo(home, directory, english ? "one-click-stretto-en" : "one-click-stretto-it");
            }
            using (var button = new CleanerButton("Sistema e aggiorna il PC dopo la pulizia", true, CleanerIcon.Spark))
            {
                Size natural = button.GetPreferredSize(Size.Empty);
                button.MaximumSize = new Size(160, 0);
                Size narrow = button.GetPreferredSize(Size.Empty);
                if (narrow.Height <= natural.Height)
                    throw new Exception("Il pulsante con un’etichetta lunga non va a capo.");
            }
            using (var button = new CleanerButton(OneClickWindow.ButtonLabel, true, CleanerIcon.Spark, singleLineLabel: true))
            {
                Size natural = button.GetPreferredSize(Size.Empty);
                button.MaximumSize = new Size(160, 0);
                if (button.GetPreferredSize(Size.Empty) != natural)
                    throw new Exception("L’etichetta One Click deve rimanere intera su una riga.");
            }
        }
        Locale.SetEnglish(false, remember: false);
        int shortDialog = DriveDialogHeight(1);
        int longDialog = DriveDialogHeight(8);
        if (longDialog - shortDialog < CleanerTheme.Scale(50))
            throw new Exception("Il selettore disco non si adatta al numero di elementi.");
        Console.WriteLine("OK: logo ingrandito, pulsanti e schede misurati in italiano e inglese.");
    }

    private static void VerifyIdleUpdates()
    {
        if (OneClickIdleUpdates.Eligible(299999, PowerLineStatus.Online, true) ||
            OneClickIdleUpdates.Eligible(300000, PowerLineStatus.Offline, true) ||
            OneClickIdleUpdates.Eligible(300000, PowerLineStatus.Unknown, true) ||
            OneClickIdleUpdates.Eligible(300000, PowerLineStatus.Online, false) ||
            !OneClickIdleUpdates.Eligible(300000, PowerLineStatus.Online, true))
            throw new Exception("Condizioni di avvio in background errate.");

        var workflow = typeof(OneClickWindow).GetMethod("RunCleanupWorkflowAsync", BindingFlags.Instance | BindingFlags.NonPublic);
        foreach (bool cleaned in new[] { false, true })
        using (var window = new OneClickWindow(null, startOnShown: false))
        {
            var cleanup = new TaskCompletionSource<bool>();
            int queued = 0;
            Func<Task> enqueue = () => { queued++; return Task.FromResult(true); };
            var operation = (Task)workflow.Invoke(window, new object[] { (Func<Task<bool>>)(() => cleanup.Task), enqueue });
            if (operation.IsCompleted || queued != 0) throw new Exception("Aggiornamenti avviati prima del termine della pulizia.");
            cleanup.SetResult(cleaned);
            WaitUntil(() => operation.IsCompleted, "Il percorso One Click non è terminato.");
            operation.GetAwaiter().GetResult();
            if (queued != (cleaned ? 1 : 0)) throw new Exception("Accodamento degli aggiornamenti errato.");
        }
        Console.WriteLine("OK: pulizia prima della coda, annullamento e condizioni per l'avvio in background.");
    }

    private static void VerifyStartupTray()
    {
        Application.EnableVisualStyles();
        foreach (bool english in new[] { false, true })
        {
            Locale.SetEnglish(english, remember: false);
            int launches = 0;
            bool closed = false;
            int formsBefore = Application.OpenForms.Count;
            using (var tray = new ServiceDeskTray(SystemIcons.Application, () => launches++))
            {
                tray.ThreadExit += (sender, args) => closed = true;
                var open = (ToolStripMenuItem)tray.TrayIcon.ContextMenuStrip.Items[0];
                var dismiss = (ToolStripMenuItem)tray.TrayIcon.ContextMenuStrip.Items[1];
                if (!tray.TrayIcon.Visible || Application.OpenForms.Count != formsBefore || launches != 0 ||
                    open.Text != (english ? "Open Service Desk" : "Apri Service Desk") ||
                    dismiss.Text != (english ? "Close Service Desk tray icon" : "Chiudi icona di Service Desk"))
                    throw new Exception("L’avvio dovrebbe mostrare soltanto l’icona e il menu localizzato.");
                open.PerformClick();
                if (launches != 1 || closed)
                    throw new Exception("Apri Service Desk dovrebbe avviare l’interfaccia e lasciare l’icona attiva.");
                dismiss.PerformClick();
                if (launches != 1 || !closed)
                    throw new Exception("Chiudi icona dovrebbe terminare solo l’icona.");
            }
        }
        Locale.SetEnglish(false, remember: false);
        Console.WriteLine("OK: avvio senza finestra, apertura manuale e chiusura dell’icona, italiano e inglese.");
    }

    private static void VerifyHomeAssistant(SuiteWindow home)
    {
        if (Flatten(home).OfType<TextBox>().Any(control => control.Name == "ToolSearch"))
            throw new Exception("La ricerca è ancora presente nella schermata principale.");
        if (!Flatten(home).OfType<Label>().Any(control => control.Name == "WindowsDiskSpace" && control.Visible && control.Text.Length > 4))
            throw new Exception("Lo spazio libero sul disco Windows non è visibile.");
        var button = Flatten(home).OfType<Button>().Single(control => control.Name == "OpenInfoAziAssistant");
        if (!button.Visible || button.Image == null || button.Text != Locale.Text("Esplora funzioni"))
            throw new Exception("Esplora funzioni non è visibile sulla home.");
    }

    private static void VerifyAssistant(string directory)
    {
        Application.EnableVisualStyles();
        foreach (bool english in new[] { false, true })
        {
            Locale.SetEnglish(english, remember: false);
            using (var home = new SuiteWindow())
            {
                ShowHidden(home);
                VerifyHomeAssistant(home);
                bool opened = false;
                using (var close = new System.Windows.Forms.Timer { Interval = 180 })
                {
                    close.Tick += (sender, args) =>
                    {
                        close.Stop();
                        var dialog = home.OwnedForms.SingleOrDefault(form => form.Visible);
                        opened = dialog is ServiceDeskAssistantWindow;
                        if (dialog != null) dialog.Close();
                    };
                    close.Start();
                    Flatten(home).OfType<Button>().Single(button => button.Name == "OpenInfoAziAssistant").PerformClick();
                }
                if (!opened) throw new Exception("Esplora funzioni non apre l’assistente.");
                using (var assistant = home.CreateAssistant())
                {
                    assistant.Size = assistant.MinimumSize;
                    ShowHidden(assistant);
                    var request = Flatten(assistant).OfType<TextBox>().Single(control => control.Name == "AssistantRequest");
                    var results = Flatten(assistant).OfType<ListBox>().Single(control => control.Name == "AssistantFunctions");
                    var open = Flatten(assistant).OfType<Button>().Single(control => control.Text == Locale.Text("Apri lo strumento"));
                    if (results.Items.Count < 18) throw new Exception("Alcune funzioni mancano nell’assistente.");
                    if (results.Height < 3 * results.ItemHeight)
                        throw new Exception("La lista delle funzioni non resta visibile alla dimensione minima.");
                    if (!Flatten(assistant).OfType<Button>().Any(control => control.Text == (english ? "Free up space" : "Libera spazio")))
                        throw new Exception("Il suggerimento di pulizia non è tradotto.");
                    var example = Flatten(assistant).OfType<Button>().Single(control => control.Text == Locale.Text(TailscaleWindow.Title));
                    example.PerformClick();
                    Application.DoEvents();
                    if (open.AccessibleDescription != Locale.Text(TailscaleWindow.Title))
                        throw new Exception("Il suggerimento VPN non seleziona Tailscale.");
                    string[,] routes = {
                        { english ? "find DÚPLICATES" : "trova DÚPLICATI", "File e cartelle" },
                        { english ? "set DNS to Quad9" : "imposta DNS Quad9", NetworkPrivacyWindow.Title },
                        { english ? "optimize ethernet speed" : "migliora velocità ethernet", NetworkPerformanceWindow.Title },
                        { english ? "create a VPN with Tailscale" : "crea una VPN con Tailscale", TailscaleWindow.Title },
                        { english ? "update my audio driver" : "aggiorna driver audio", "Manutenzione Windows e driver" },
                        { english ? "restore a file from backup" : "ripristina un file dal backup", "Cronologia e ripristino" }
                    };
                    for (int i = 0; i < routes.GetLength(0); i++)
                    {
                        request.Text = routes[i, 0];
                        Application.DoEvents();
                        if (!open.Enabled || open.AccessibleDescription != Locale.Text(routes[i, 1]))
                            throw new Exception("L’assistente ha scelto " + open.AccessibleDescription + " per " + routes[i, 0]);
                        if (open.PointToScreen(new Point(0, open.Height)).Y > results.PointToScreen(new Point(0, results.Height)).Y)
                            throw new Exception("Il pulsante di apertura è tagliato per " + routes[i, 0]);
                    }
                    bool openedBackup = false;
                    using (var close = new System.Windows.Forms.Timer { Interval = 180 })
                    {
                        close.Tick += (sender, args) =>
                        {
                            close.Stop();
                            var dialog = assistant.OwnedForms.SingleOrDefault(form => form.Visible);
                            openedBackup = dialog is BackupWindow;
                            if (dialog != null) dialog.Close();
                        };
                        close.Start();
                        open.PerformClick();
                    }
                    if (!openedBackup) throw new Exception("L’assistente non apre il Backup.");
                    request.Text = "zzzz-inauswer";
                    Application.DoEvents();
                    if (results.Items.Count != 0 || open.Enabled)
                        throw new Exception("Una ricerca senza corrispondenze permette ancora di aprire uno strumento.");
                    request.Text = english ? "set DNS to Quad9" : "imposta DNS Quad9";
                    CaptureDemo(assistant, directory, english ? "assistente-en" : "assistente-it");
                }
            }
        }
        Locale.SetEnglish(false, remember: false);
        Console.WriteLine("OK: Esplora funzioni apre l’assistente. Ricerca e apertura bilingui.");
    }

    private static void VerifyUpdateUi(string directory)
    {
        Application.EnableVisualStyles();
        var start = InfoAziUpdater.QuietInstaller(Path.Combine(directory, "aggiornamento di prova.msi"));
        if (!start.Arguments.Contains(" /quiet /norestart ") ||
            !start.Arguments.Contains("INFOAZIBACKGROUNDUPDATE=1") || start.UseShellExecute || !start.CreateNoWindow)
            throw new Exception("L’aggiornamento riaprirebbe la finestra del setup.");
        if (InfoAziSuite.IsAutomaticRelaunch(new string[0]) ||
            new[] { "--after-setup", "--after-update", "--skip-update-once" }
                .Any(argument => !InfoAziSuite.IsAutomaticRelaunch(new[] { argument })))
            throw new Exception("Il programma dovrebbe ignorare le riaperture automatiche dei vecchi installer.");
        foreach (bool english in new[] { false, true })
        {
            Locale.SetEnglish(english, remember: false);
            using (var wizard = new ServiceDeskWelcomeWindow())
            {
                ShowHidden(wizard);
                var buttons = Flatten(wizard).OfType<Button>().ToArray();
                var next = buttons.Single(button => button.Name == "WelcomeNext");
                var back = buttons.Single(button => button.Name == "WelcomeBack");
                var backup = buttons.Single(button => button.Text == (english ? "Set up backup" : "Configura il backup"));
                var storage = buttons.Single(button => button.Text == (english ? "Review storage" : "Analizza lo spazio"));
                var energy = buttons.Single(button => button.Text == (english ? "Open power profiles" : "Apri i profili energetici"));
                if (!backup.Visible || storage.Visible || energy.Visible || back.Visible)
                    throw new Exception("La configurazione guidata dovrebbe partire dal backup.");
                if (!english) SaveWindowImage(wizard, Path.Combine(directory, "wizard-backup.png"));
                next.PerformClick();
                if (backup.Visible || !storage.Visible || !energy.Visible || !back.Visible)
                    throw new Exception("Il passaggio delle ottimizzazioni non è raggiungibile.");
                if (!english) SaveWindowImage(wizard, Path.Combine(directory, "wizard-ottimizzazioni.png"));
                back.PerformClick();
                if (!backup.Visible || storage.Visible)
                    throw new Exception("Non è possibile tornare al backup dalla configurazione guidata.");
                wizard.CancelButton.PerformClick();
                if (wizard.Visible) throw new Exception("La configurazione guidata non si può saltare.");
            }
        }
        Locale.SetEnglish(false, remember: false);
        Console.WriteLine("OK: MSI silenzioso, nessuna riapertura automatica e configurazione guidata bilingue.");
    }

    private static int DriveDialogHeight(int count)
    {
        var disks = Enumerable.Range(0, count).Select(number =>
            new ExternalBackupDisk(@"G:\", "fixture-" + number, "Disco di prova " + number)).ToArray();
        using (var dialog = new ExternalBackupDiskWindow(disks))
        {
            dialog.Opacity = 0;
            dialog.ShowInTaskbar = false;
            dialog.Show();
            Application.DoEvents();
            return dialog.Height;
        }
    }

    private static void VerifyDialogLayout(string directory)
    {
        if (WindowsToolWindow.FitSize(new Size(1040, 730), new Size(805, 595)) != new Size(805, 595))
            throw new Exception("La finestra non si adatta allo spazio dello schermo.");
        Application.EnableVisualStyles();
        using (var backup = new BackupWindow(false))
        {
            ShowHidden(backup);
            var tabs = Flatten(backup).OfType<TabControl>().Single();
            var origins = Flatten(backup).OfType<ListBox>().Single();
            origins.Items.Clear();
            origins.Items.Add(new BackupEngine.Origin(directory));
            origins.Items.Add(new BackupEngine.Origin(Path.GetDirectoryName(directory)));
            var target = Flatten(backup).OfType<TextBox>().Single(box => box.AccessibleName == "Cartella di destinazione");
            target.Text = directory;
            CaptureDemo(backup, directory, "backup-piano");
            backup.Size = new Size(800, 580);
            ShowHidden(backup);
            CaptureDemo(backup, directory, "backup-piano-compatto");
            if (origins.Height < 115 || target.Width < 550)
                throw new Exception("Elenco origini o campo destinazione troppo piccolo. " + origins.Size + " / " + target.Size);
            tabs.SelectedTab = tabs.TabPages.Cast<TabPage>().Single(page => page.Text == "Ultimo esito");
            ShowHidden(backup);
            Application.DoEvents();
            var report = Flatten(backup).OfType<TextBox>().Single(box => box.AccessibleName == "Ultimo esito del backup");
            report.Text = "Resoconto di prova" + Environment.NewLine + "Origini configurate: 2" + Environment.NewLine +
                "Destinazione:" + Environment.NewLine + directory;
            if (report.Height < 250) throw new Exception("Resoconto di backup troppo piccolo.");
            CaptureDemo(backup, directory, "backup-resoconto-compatto");
        }
        using (var browser = new BackupFolderBrowser(directory, true))
        {
            browser.Size = new Size(800, 580);
            ShowHidden(browser);
            var list = Flatten(browser).OfType<ListBox>().Single();
            WaitUntil(() => list.Enabled && list.Items.Count > 0, "Le cartelle di prova non si sono caricate.");
            list.SelectedIndex = 0;
            var fullPath = Flatten(browser).OfType<TextBox>().Single(box => box.AccessibleName == "Selezione");
            var choose = Flatten(browser).OfType<Button>().Single(button => button.Text == "Usa cartella selezionata");
            bool canChoose = choose.Visible && choose.Enabled;
            CaptureDemo(browser, directory, "sfoglia-destinazione-compatto");
            if (list.Height < list.ItemHeight * 6 || fullPath.Width < 550 || !fullPath.Text.StartsWith(directory) || !canChoose)
                throw new Exception("Selettore di cartelle compresso o percorso selezionato non visibile. " +
                    list.Size + " / " + fullPath.Size);
        }
        using (var preparation = new OneClickPreparationWindow(
            new[] { new MemoryWindow.OpenApp(1, DateTime.Now, "Editor di prova", "Documento di prova", 0, new IntPtr(1), 0) },
            directory, new[] { "Firefox", "Edge" }, () => new string[0]))
        {
            preparation.Size = new Size(800, 580);
            ShowHidden(preparation);
            var list = Flatten(preparation).OfType<ListView>().Single();
            var confirm = Flatten(preparation).OfType<Button>().Single(button => button.Text == "Forza chiusura e pulisci");
            bool canConfirm = confirm.Visible && confirm.Enabled;
            CaptureDemo(preparation, directory, "conferma-oneclick-compatta");
            if (list.Height < 100 || !canConfirm)
                throw new Exception("La conferma One Click non lascia spazio all’elenco. " + list.Size);
        }
        Console.WriteLine("OK: dialoghi ridimensionabili, percorso leggibile, elenco e resoconto alle dimensioni compatte.");
    }

    private static void VerifyEnglishUi(string directory)
    {
        Locale.SetEnglish(true, remember: false);
        Application.EnableVisualStyles();
        string translated = Locale.Report("Punto di ripristino verificato (n. 17, creato nelle ultime 24 ore).\n" +
            "Installato tramite Windows Update - Audio Driver\nDISM: controllo dei componenti di Windows");
        if (!translated.Contains("Restore point verified (no. 17") || !translated.Contains("Installed through Windows Update - Audio Driver") ||
            !translated.Contains("DISM: checking Windows components"))
            throw new Exception("Maintenance report is not localized.");
        var power = PowerPlanCommand.RunAsync(PowerPlanAction.Anteprima).GetAwaiter().GetResult();
        if (power.ExitCode != 0 || !power.Output.Contains("Setting") || !power.Output.Contains("Battery saving threshold"))
            throw new Exception("English power plan preview is incomplete.");
        using (var home = new SuiteWindow())
        using (var browser = new BrowserCleanupWindow(null))
        using (var cleanup = new PuliziaWindow(startOnShown: false))
        using (var maintenance = new MaintenanceWindow())
        using (var backup = new BackupWindow())
        {
            if (home.Text != InfoAziBrand.ProductName ||
                !Flatten(home).OfType<Label>().Any(label => label.Text == "Cleanup, maintenance and backup for Windows") ||
                !Flatten(home).OfType<Button>().Any(button => button.Text == "Maintain and update this PC") ||
                !Flatten(home).OfType<ComboBox>().Any(combo => (string)combo.SelectedItem == "English") ||
                !Flatten(browser).OfType<Button>().Any(button => button.Text == "Clean selected data") ||
                !Flatten(browser).OfType<Button>().Any(button => button.Text == "Select all caches") ||
                !Flatten(cleanup).OfType<Button>().Any(button => button.Text == "Full Cleanup") ||
                !Flatten(maintenance).OfType<Button>().Any(button => button.Text == "Update all drivers") ||
                !Flatten(backup).OfType<Button>().Any(button => button.Text == "Browse source"))
                throw new Exception("English app labels are incomplete.");
            CaptureDemo(home, directory, "home-en");
            CaptureDemo(browser, directory, "browser-en");
            var choices = Flatten(browser).OfType<ListView>().Single();
            if (choices.Items.Count > 0)
            {
                ShowHidden(browser);
                var buttons = Flatten(browser).OfType<Button>().ToArray();
                buttons.Single(button => button.Text == "Select all caches").PerformClick();
                if (choices.Items.Cast<ListViewItem>().Any(item =>
                    item.Checked == ((BrowserCleanup.CacheOption)item.Tag).Personal))
                    throw new Exception("Select all caches also selected personal data or skipped a cache.");
                buttons.Single(button => button.Text == "Recommended selection").PerformClick();
                if (choices.Items.Cast<ListViewItem>().Any(item =>
                    item.Checked != ((BrowserCleanup.CacheOption)item.Tag).Recommended))
                    throw new Exception("Recommended selection did not restore the original choices.");
                browser.Hide();
            }
            CaptureDemo(maintenance, directory, "maintenance-en");
        }
        Locale.SetEnglish(false, remember: false);
        using (var home = new SuiteWindow())
            if (home.Text != InfoAziBrand.ProductName ||
                !Flatten(home).OfType<Label>().Any(label => label.Text == SuiteWindow.Subtitle) ||
                !Flatten(home).OfType<ComboBox>().Any(combo => (string)combo.SelectedItem == "Italiano"))
                throw new Exception("Italian language did not restore.");
        Console.WriteLine("OK: English and Italian interface, English power preview and maintenance reports.");
    }

    private static void VerifyJunkFolders(string root)
    {
        var downloads = Directory.CreateDirectory(Path.Combine(root, "Downloads")).FullName;
        string personal = Create(downloads, "my-file.pdf", DateTime.UtcNow);
        string unrelated = Create(root, "unrelated.pdf", DateTime.UtcNow);
        var report = new System.Text.StringBuilder();
        JunkCleanup.ReportDownloads(report, downloads, null, phase => { });
        if (!File.Exists(personal) || !report.ToString().Contains("contenuto conservato"))
            throw new Exception("Download deve rimanere intatta se l’utente sceglie di mantenerla.");
        report.Clear();
        JunkCleanup.ReportDownloads(report, downloads, root, phase => { });
        if (!File.Exists(unrelated) || !File.Exists(personal) || !report.ToString().Contains("percorso cambiato"))
            throw new Exception("Un percorso diverso da Download è stato accettato.");
        report.Clear();
        JunkCleanup.ReportDownloads(report, downloads, downloads, phase => { });
        if (File.Exists(personal) || !File.Exists(unrelated) || !Directory.Exists(downloads) ||
            !report.ToString().Contains("1 file"))
            throw new Exception("Svuotamento esplicito di Download non riuscito.");
        var windows = Directory.CreateDirectory(Path.Combine(root, "WindowsTempFixture")).FullName;
        string old = Create(windows, "old.tmp", DateTime.UtcNow.AddDays(-8));
        string recent = Create(windows, "recent.tmp", DateTime.UtcNow);
        var ageLimited = TempCleanup.PurgeFolder(windows, DateTime.UtcNow.AddDays(-7), false, false, null);
        if (ageLimited.Files != 1 || File.Exists(old) || !File.Exists(recent))
            throw new Exception("La pulizia dei temporanei di Windows deve preservare i file recenti.");
        Console.WriteLine("OK: Download conservata o svuotata su scelta e conservazione dei temporanei Windows recenti.");
    }

    private static void VerifyBrowserClosurePrompt()
    {
        string[] remaining = { "Firefox" };
        using (var prompt = new BrowserClosureWindow(new[] { "Chrome", "Firefox" }, () => remaining))
        {
            ShowHidden(prompt);
            var browsers = Flatten(prompt).OfType<ListBox>().Single();
            var retry = Flatten(prompt).OfType<Button>().Single(button => button.Text == "Ricontrolla");
            if (browsers.Items.Count != 2) throw new Exception("L’avviso non mostra tutti i browser aperti.");
            retry.PerformClick();
            if (prompt.DialogResult != DialogResult.None || browsers.Items.Count != 1 || (string)browsers.Items[0] != "Firefox")
                throw new Exception("L’avviso non è rimasto aperto quando Firefox era ancora in esecuzione.");
            remaining = new string[0];
            retry.PerformClick();
            if (prompt.DialogResult != DialogResult.OK) throw new Exception("Il ricontrollo non ha rilevato la chiusura dei browser.");
        }
        using (var prompt = new BrowserClosureWindow(new[] { "Firefox" }, () => new[] { "Firefox" }))
        {
            ShowHidden(prompt);
            Flatten(prompt).OfType<Button>().Single(button => button.Text == "Pulisci i browser chiusi").PerformClick();
            if (prompt.DialogResult != DialogResult.Ignore) throw new Exception("La pulizia non può proseguire con un browser aperto.");
        }
        using (var prompt = new BrowserClosureWindow(new[] { "Firefox" }, () => new[] { "Firefox" }))
        {
            ShowHidden(prompt);
            if (prompt.AcceptButton != null || !Flatten(prompt).OfType<Label>().Any(label => label.Text.Contains("modifiche non salvate")))
                throw new Exception("Manca un’avvertenza prima della chiusura dei browser.");
            Flatten(prompt).OfType<Button>().Single(button => button.Text == "Forza chiusura e pulisci").PerformClick();
            if (prompt.DialogResult != DialogResult.Yes) throw new Exception("La chiusura del browser non è stata confermata.");
        }
        using (var prompt = new BrowserClosureWindow(new[] { "Firefox" }, () => new[] { "Firefox" }, canForce: false))
        {
            ShowHidden(prompt);
            if (Flatten(prompt).OfType<Button>().Single(button => button.Text == "Forza chiusura e pulisci").Enabled)
                throw new Exception("Il pulsante di chiusura è attivo anche senza un processo verificato.");
            ((Button)prompt.CancelButton).PerformClick();
            if (prompt.DialogResult != DialogResult.Cancel) throw new Exception("La pulizia del browser non è stata annullata.");
        }
        Console.WriteLine("OK: avviso, ricontrollo, chiusura confermata, salto dei browser aperti e annullamento.");
    }

    private static void VerifyNormalClose()
    {
        foreach (bool cancel in new[] { false, true })
        {
            var options = new ProcessStartInfo(Application.ExecutablePath, cancel ? "--fixture-cancel-close" : "--fixture-window")
            { UseShellExecute = false, CreateNoWindow = true };
            using (Process fixture = Process.Start(options))
            {
                try
                {
                    DateTime deadline = DateTime.UtcNow.AddSeconds(5);
                    while (fixture.MainWindowHandle == IntPtr.Zero && DateTime.UtcNow < deadline)
                    {
                        Thread.Sleep(30);
                        fixture.Refresh();
                    }
                    MemoryWindow.OpenApp item = MemoryWindow.ReadOpenApps().Single(app => app.Pid == fixture.Id);
                    var stale = new MemoryWindow.OpenApp(item.Pid, item.Started.AddSeconds(-1), item.Name,
                        item.Title, item.Memory, item.Window, item.Session);
                    if (MemoryWindow.RequestClose(stale, TimeSpan.Zero) != MemoryWindow.CloseResult.Changed || fixture.HasExited)
                        throw new Exception("La richiesta ha accettato una finestra con identità obsoleta.");
                    var expected = cancel ? MemoryWindow.CloseResult.Open : MemoryWindow.CloseResult.Closed;
                    if (MemoryWindow.RequestClose(item, TimeSpan.FromSeconds(2)) != expected ||
                        (cancel ? fixture.HasExited : !fixture.WaitForExit(2000)))
                        throw new Exception("Chiusura normale: esito della finestra di prova inatteso.");
                }
                finally { if (!fixture.HasExited) fixture.Kill(); }
            }
        }
        Console.WriteLine("Chiudi app: chiusura confermata, selezione obsoleta e annullamento verificati.");
    }

    private static void VerifyForcedClosure()
    {
        var options = new ProcessStartInfo(Application.ExecutablePath, "--fixture-window")
        { UseShellExecute = false, CreateNoWindow = true };
        using (Process fixture = Process.Start(options))
        {
            try
            {
                DateTime deadline = DateTime.UtcNow.AddSeconds(5);
                while (fixture.MainWindowHandle == IntPtr.Zero && DateTime.UtcNow < deadline)
                {
                    Thread.Sleep(30);
                    fixture.Refresh();
                }
                var available = MemoryWindow.ReadOpenApps(OneClickPreparationWindow.IsEligible);
                var item = available.Single(app => app.Pid == fixture.Id);
                using (var dialog = new OneClickPreparationWindow(new[] { item }, @"C:\Demo\Downloads",
                    new[] { "Firefox" }, () => new string[0]))
                {
                    ShowHidden(dialog);
                    var checklist = Flatten(dialog).OfType<ListView>().Single();
                    if (checklist.Handle == IntPtr.Zero || !checklist.CheckBoxes || dialog.Selection().Length != 1 ||
                        dialog.DownloadsToEmpty != null || dialog.AcceptButton != null)
                        throw new Exception("La chiusura deve richiedere conferma e Download deve restare deselezionata.");
                    checklist.Items[0].Checked = false;
                    if (dialog.Selection().Length != 0) throw new Exception("L’app deselezionata resta nell’operazione di chiusura.");
                    Flatten(dialog).OfType<Button>().Single(button => button.Text == "Ricontrolla").PerformClick();
                    if (!Flatten(dialog).OfType<Label>().Any(label => label.Text == "Tutti i browser selezionati sono chiusi."))
                        throw new Exception("Il ricontrollo browser non aggiorna la schermata unica.");
                    Flatten(dialog).OfType<CheckBox>().Single().Checked = true;
                    checklist.Items[0].Checked = true;
                    if (dialog.Selection().Length != 1 || dialog.DownloadsToEmpty != @"C:\Demo\Downloads")
                        throw new Exception("Selezione esplicita non rilevata.");
                    ((Button)dialog.CancelButton).PerformClick();
                    if (dialog.DialogResult != DialogResult.Cancel || fixture.HasExited)
                        throw new Exception("Annullare la pulizia non deve chiudere l’app.");
                }
                var stale = new MemoryWindow.OpenApp(item.Pid, item.Started.AddSeconds(-1),
                    item.Name, item.Title, item.Memory, item.Window, item.Session);
                if (!OneClickPreparationWindow.CloseSelected(new[] { stale }).Contains("app cambiata") || fixture.HasExited)
                    throw new Exception("Controllo di identità del processo non riuscito.");
                string report = OneClickPreparationWindow.CloseSelected(new[] { item });
                if (!report.Contains("app chiusa") || !fixture.WaitForExit(3000))
                    throw new Exception("Chiusura della finestra di prova non riuscita. " + report);
                Console.WriteLine("OK: conferma, deselezione, annullamento e chiusura del solo processo di prova.");
            }
            finally
            {
                if (!fixture.HasExited && (!fixture.CloseMainWindow() || !fixture.WaitForExit(3000)))
                    fixture.Kill();
            }
        }
    }

    private static void VerifyBackgroundBrowserClosure(string workspace)
    {
        string root = Path.Combine(workspace, "browser-closure-fixture-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, @"Mozilla\Firefox\Profiles"));
        string alias = Path.Combine(root, "firefox.exe");
        File.Copy(Application.ExecutablePath, alias);
        try
        {
            var start = new ProcessStartInfo(alias, "--fixture-background-browser")
            { UseShellExecute = false, CreateNoWindow = true };
            using (Process browser = Process.Start(start))
            {
                try
                {
                    var caches = BrowserCleanup.CacheOptions(root, root);
                    var target = OneClickPreparationWindow.FindBrowserProcesses(caches).Single(process => process.Pid == browser.Id);
                    if (target.Window != IntPtr.Zero || !OneClickPreparationWindow.CloseSelected(new[] { target }).Contains("app chiusa") ||
                        !browser.WaitForExit(3000))
                        throw new Exception("La chiusura verificata del browser in background non è riuscita.");
                }
                finally { if (!browser.HasExited) { browser.Kill(); browser.WaitForExit(3000); } }
            }
        }
        finally { Directory.Delete(root, true); }
        Console.WriteLine("OK: chiusura del solo browser di prova in background.");
    }

    private static void VerifyEmptyTemp(string temp, string outside)
    {
        DateTime now = DateTime.UtcNow;
        string nested = Directory.CreateDirectory(Path.Combine(temp, "cache", "nested")).FullName;
        string newest = Create(temp, "newest.tmp", now);
        string hidden = Create(nested, "hidden.tmp", now);
        File.SetAttributes(hidden, FileAttributes.Hidden);
        string readOnly = Create(nested, "read-only.tmp", now);
        File.SetAttributes(readOnly, FileAttributes.ReadOnly);
        string busy = Create(temp, "busy.tmp", now);
        string protectedFile = Create(temp, "system.tmp", now);
        File.SetAttributes(protectedFile, FileAttributes.System);
        TempPurgeResult first;
        var progress = new System.Collections.Generic.List<string>();
        using (File.OpenRead(busy))
            first = TempCleanup.EmptyFolder(temp, progress.Add);
        if (first.Files != 3 || first.Directories != 2 || first.IsEmpty ||
            File.Exists(newest) || Directory.Exists(nested) || !File.Exists(busy) ||
            !File.Exists(protectedFile) || !File.Exists(outside) || !Directory.Exists(temp) ||
            !progress.Any(message => message.Contains("file da verificare")) || !progress.Last().Contains("sottocartelle vuote"))
            throw new Exception("Pulizia completa non selettiva o sottocartelle non rimosse.");
        File.SetAttributes(protectedFile, FileAttributes.Normal);
        var second = TempCleanup.EmptyFolder(temp);
        if (!second.IsEmpty || second.Files != 2 || !Directory.Exists(temp))
            throw new Exception("La cartella temporanea di prova non è stata svuotata.");
        Console.WriteLine("OK: pulizia completa, file recenti, sottocartelle e protezione dei file in uso.");
    }

    private static void CaptureDemo(Form form, string directory, string asset)
    {
        form.ShowInTaskbar = false;
        form.StartPosition = FormStartPosition.Manual;
        form.Location = new Point(-10000, -10000);
        form.Show();
        Application.DoEvents();
        SaveWindowImage(form, Path.Combine(directory, asset + ".png"));
        form.Hide();
    }

    private static void SaveWindowImage(Form form, string path)
    {
        using (var image = new Bitmap(form.Width, form.Height))
        {
            form.DrawToBitmap(image, new Rectangle(0, 0, image.Width, image.Height));
            image.Save(path);
        }
    }

    private static void DemoStatus(Form form, string text)
    {
        DialogStatus(form).Text = text;
    }

    private static Control DialogStatus(Form form)
    {
        var table = form.Controls.OfType<TableLayoutPanel>().Single();
        return table.Controls.Cast<Control>().Single(control => table.GetRow(control) == 4);
    }

    private static void WaitForPreview(ComboBox profiles)
    {
        Application.DoEvents();
        DateTime deadline = DateTime.UtcNow.AddSeconds(12);
        while (!profiles.Enabled && DateTime.UtcNow < deadline)
        {
            Application.DoEvents();
            Thread.Sleep(15);
        }
        if (!profiles.Enabled) throw new Exception("Anteprima del profilo non disponibile.");
        Application.DoEvents();
    }

    private static void VerifyBrowserCoverage(string root, DateTime now)
    {
        string roaming = Path.Combine(root, "Roaming");
        string[] cachePaths =
        {
            @"Google\Chrome\User Data\Profile 2\Cache\Cache_Data\f_000001",
            @"Google\Chrome Beta\User Data\Work\Code Cache\js\script",
            @"Microsoft\Edge SxS\User Data\Guest Profile\GPUCache\data_0",
            @"BraveSoftware\Brave-Browser\User Data\ShaderCache\data_0",
            @"Opera Software\Opera Stable\Cache\Cache_Data\f_000001",
            @"Opera Software\Opera GX Stable\Default\Cache\Cache_Data\f_000001",
            @"Roaming\Opera Software\Opera GX Stable\Default\Code Cache\js\script",
            @"Vivaldi\User Data\GraphiteDawnCache\data_0",
            @"Chromium\User Data\System Profile\GPUCache\data_0",
            @"Packages\DuckDuckGo.DesktopBrowser_ya2fgkz3nks94\LocalState\DDGWebView\Default\Cache\Cache_Data\data_0",
            @"Packages\Mozilla.Firefox_n80bbvh6b1yt2\LocalCache\Local\Mozilla\Firefox\Profiles\store\cache2\entries\entry",
            @"Packages\Mozilla.Firefox_n80bbvh6b1yt2\LocalCache\Roaming\Mozilla\Firefox\Profiles\store\shader-cache\entry",
            @"Roaming\Mozilla\Firefox\Profiles\desktop\shader-cache\entry",
            @"Mozilla\Firefox\Profiles\desktop\startupCache\startupCache.8.little"
        };
        string[] preservedPaths =
        {
            @"Google\Chrome Beta\User Data\Work\Preferences",
            @"Google\Chrome Beta\User Data\Work\History",
            @"Google\Chrome Beta\User Data\Work\Bookmarks",
            @"Google\Chrome Beta\User Data\Work\Login Data",
            @"Google\Chrome Beta\User Data\Work\Network\Cookies",
            @"Google\Chrome Beta\User Data\Work\Sessions\Session_1",
            @"Google\Chrome Beta\User Data\Work\Local Storage\leveldb\data",
            @"Google\Chrome Beta\User Data\Work\IndexedDB\data",
            @"Google\Chrome Beta\User Data\Work\Service Worker\CacheStorage\data",
            @"Google\Chrome Beta\User Data\Unrecognized\Cache\data",
            @"Roaming\Opera Software\Opera GX Stable\Default\Bookmarks",
            @"Roaming\Mozilla\Firefox\Profiles\desktop\sessionstore.jsonlz4",
            @"Packages\UnrelatedApp\LocalState\EBWebView\Default\Cache\data"
        };
        foreach (string relative in cachePaths.Concat(preservedPaths))
        {
            string path = Path.Combine(root, relative);
            Create(Directory.CreateDirectory(Path.GetDirectoryName(path)).FullName, Path.GetFileName(path), now);
        }
        var options = BrowserCleanup.CacheOptions(root, roaming);
        string[] browsers = { "Chrome", "Edge", "Firefox", "Brave", "Opera", "Opera GX", "Vivaldi", "Chromium", "DuckDuckGo" };
        if (!options.Select(option => option.Browser).Distinct().SequenceEqual(browsers))
            throw new Exception("Rilevamento dei browser Windows incompleto.");
        string preview = BrowserCleanup.RunAt(root, DateTime.MaxValue, false, process => false,
            thorough: true, options: options, roaming: roaming);
        if (!preview.Contains("Firefox — 4 file disponibili") ||
            cachePaths.Any(path => !File.Exists(Path.Combine(root, path))))
            throw new Exception("Analisi delle cache recenti o profili Firefox non riuscita.");

        string report = BrowserCleanup.RunAt(root, DateTime.MaxValue, true, process => process == "DuckDuckGo.WebView",
            thorough: true, options: options, roaming: roaming);
        if (!report.Contains("DuckDuckGo è aperto") || !report.Contains("Opera — 1 file rimossi") ||
            !report.Contains("Opera GX — 2 file rimossi") ||
            cachePaths.Any(path => File.Exists(Path.Combine(root, path)) != path.Contains("DuckDuckGo")))
            throw new Exception("Pulizia approfondita o controllo dei processi in background non riusciti.");
        BrowserCleanup.RunAt(root, DateTime.MaxValue, true, process => false,
            thorough: true, options: options, roaming: roaming);
        if (cachePaths.Any(path => File.Exists(Path.Combine(root, path))) ||
            preservedPaths.Any(path => !File.Exists(Path.Combine(root, path))))
            throw new Exception("Il controllo finale ha trovato cache residue o dati personali alterati.");
        var manual = BrowserCleanup.CacheOptions(root, roaming, includePersonalData: true);
        var history = manual.Single(option => option.Browser == "Chrome" && option.Label.StartsWith("Cronologia"));
        var cookies = manual.Single(option => option.Browser == "Chrome" && option.Label.StartsWith("Cookie"));
        string chrome = Path.Combine(root, @"Google\Chrome Beta\User Data\Work");
        string historyFile = Create(chrome, "History", now);
        string journal = Create(chrome, "History-wal", now);
        string cookieFile = Path.Combine(chrome, @"Network\Cookies");
        using (var locked = File.Open(historyFile, FileMode.Open, FileAccess.ReadWrite, FileShare.Read))
            BrowserCleanup.RunAt(root, DateTime.MaxValue, true, process => false, options: new[] { history }, roaming: roaming);
        if (!File.Exists(historyFile) || !File.Exists(journal))
            throw new Exception("Il diario della cronologia è stato rimosso mentre il database era in uso.");
        BrowserCleanup.RunAt(root, DateTime.MaxValue, false, process => false, options: new[] { history }, roaming: roaming);
        if (!File.Exists(historyFile) || !File.Exists(journal)) throw new Exception("L’anteprima ha rimosso la cronologia.");
        BrowserCleanup.RunAt(root, DateTime.MaxValue, true, process => false, options: new[] { history }, roaming: roaming);
        if (File.Exists(historyFile) || File.Exists(journal) || !File.Exists(cookieFile) ||
            !File.Exists(Path.Combine(chrome, "Bookmarks")) || !File.Exists(Path.Combine(chrome, "Login Data")))
            throw new Exception("La selezione Cronologia non è isolata dagli altri dati del browser.");
        BrowserCleanup.RunAt(root, DateTime.MaxValue, true, process => false, options: new[] { cookies }, roaming: roaming);
        if (File.Exists(cookieFile) || !File.Exists(Path.Combine(chrome, "Login Data")))
            throw new Exception("Rimozione selettiva dei cookie non riuscita.");
        Console.WriteLine("OK: cache di nove browser, profili multipli, analisi, processi in background e dati personali.");
    }

    private static string Create(string root, string name, DateTime modified)
    {
        string path = Path.Combine(root, name);
        File.WriteAllText(path, "verifica");
        File.SetLastWriteTimeUtc(path, modified);
        return path;
    }

    private static void VerifyNewTools(string directory)
    {
        Application.EnableVisualStyles();
        string fixture = Directory.CreateDirectory(Path.Combine(directory, "verify-registry-" + Guid.NewGuid().ToString("N"))).FullName;
        string[] roots = { fixture };
        string gone = "\"" + Path.Combine(fixture, @"Removed\gone.exe") + "\" /silent";
        string active = Directory.CreateDirectory(Path.Combine(fixture, "Active")).FullName;
        string live = "\"" + Create(active, "existing.exe", DateTime.UtcNow) + "\"";
        string missingInActive = "\"" + Path.Combine(active, "not-found.exe") + "\"";
        if (!RegistryStartupCleanup.IsMissing(gone, roots) || RegistryStartupCleanup.IsMissing(live, roots) ||
            RegistryStartupCleanup.IsMissing(missingInActive, roots) ||
            RegistryStartupCleanup.IsMissing(@"\\server\share\missing.exe", roots) ||
            RegistryStartupCleanup.IsMissing("cmd.exe /c example", roots))
            throw new Exception("Il filtro delle voci orfane non preserva tutte le voci ambigue o valide.");
        string testKey = @"Software\InfoAzi\Cleaner\Tests\" + Guid.NewGuid().ToString("N");
        try
        {
            using (var startup = Registry.CurrentUser.CreateSubKey(testKey + @"\Startup"))
            using (var store = Registry.CurrentUser.CreateSubKey(testKey + @"\Store"))
            {
                startup.SetValue("Gone", gone, RegistryValueKind.ExpandString);
                startup.SetValue("Live", live, RegistryValueKind.String);
                DateTime now = DateTime.UtcNow;
                if (RegistryStartupCleanup.ObserveAndClean(startup, store, roots, now) != 0 ||
                    RegistryStartupCleanup.ObserveAndClean(startup, store, roots, now.AddDays(6)) != 0 ||
                    RegistryStartupCleanup.ObserveAndClean(startup, store, roots, now.AddDays(7)) != 1 ||
                    startup.GetValue("Gone") != null || (string)startup.GetValue("Live") != live)
                    throw new Exception("Pulizia automatica del registro prematura o non selettiva.");
                string id;
                using (var recovery = store.OpenSubKey("Recovery"))
                {
                    id = recovery.GetSubKeyNames().Single();
                    using (var snapshot = recovery.OpenSubKey(id))
                        if ((string)snapshot.GetValue("Value") != gone ||
                            (int)snapshot.GetValue("Kind") != (int)RegistryValueKind.ExpandString)
                            throw new Exception("Copia di ripristino incompleta.");
                }
                var entry = new RegistryStartupCleanup.Entry("Gone", gone, RegistryValueKind.ExpandString, id);
                startup.SetValue("Gone", live);
                if (RegistryStartupCleanup.RestoreAt(startup, store, entry) || (string)startup.GetValue("Gone") != live)
                    throw new Exception("Il ripristino sovrascrive una voce esistente.");
                startup.DeleteValue("Gone");
                if (!RegistryStartupCleanup.RestoreAt(startup, store, entry) ||
                    startup.GetValueKind("Gone") != RegistryValueKind.ExpandString ||
                    (string)startup.GetValue("Gone", null, RegistryValueOptions.DoNotExpandEnvironmentNames) != gone)
                    throw new Exception("Ripristino della voce di avvio non riuscito.");
            }
        }
        finally { Registry.CurrentUser.DeleteSubKeyTree(testKey, false); }

        var previous = new BackupEngine.Destination(@"F:\Backups", "fixture");
        var updated = new BackupEngine.Destination(previous.Path, previous.Volume, true);
        var decoded = BackupEngine.Destination.Decode(updated.Encode());
        var normal = BackupEngine.Destination.Decode(previous.Encode());
        if (normal.EjectAfterCopy || !decoded.EjectAfterCopy || decoded.Path != previous.Path || decoded.Volume != previous.Volume ||
            !BackupEngine.Destination.Decode("fixture").Encode().Equals("fixture"))
            throw new Exception("La nuova opzione di espulsione modifica piani esistenti.");
        string drive = Path.GetPathRoot(Environment.SystemDirectory);
        if (BackupDriveEject.CanEject(drive, BackupEngine.VolumeId(drive)) ||
            BackupDriveEject.CanEject(@"\\server\share", "fixture"))
            throw new Exception("Espulsione consentita per una destinazione non USB.");

        var msi = new AppRemoval.App { Key = "{813C8A80-DD9B-4D63-9607-E436FCB83056}", Msi = true };
        string exe, arguments;
        if (!AppRemoval.TryCommand(msi, out exe, out arguments) || Path.GetFileName(exe) != "msiexec.exe" ||
            !arguments.StartsWith("/x ", StringComparison.Ordinal) || AppRemoval.Installed().Length == 0)
            throw new Exception("Inventario applicazioni o risoluzione del disinstallatore MSI mancanti.");
        var support = DriverSupport.ForModel("HP", "OMEN MAX Gaming Laptop 16-ak0xxx");
        if (support == null || !support.Drivers.Contains("16-ak0000") || !support.Automatic.Contains("support.hp.com") ||
            DriverSupport.ForModel("Unknown manufacturer", null) != null)
            throw new Exception("Collegamento ufficiale al produttore non riuscito.");
        var cache = PowerPlanCommand.RunEmbeddedAsync("Pulizia-Cache-Windows.ps1", "").GetAwaiter().GetResult();
        long size;
        if (cache.ExitCode != 0 || !long.TryParse(cache.Output, out size) || size < 0)
            throw new Exception("Stima della cache Windows non disponibile: " + cache.Output);

        using (var home = new SuiteWindow())
        using (var registry = new RegistryCleanupWindow(null))
        using (var disk = new DiskCleanupWindow())
        using (var apps = new AppUninstallWindow())
        using (var backup = new BackupWindow(false))
        using (var driver = new WindowsDriverSupportWindow(support))
        {
            if (new Form[] { home, registry, disk, apps, backup, driver }.Any(form =>
                form.BackColor.GetBrightness() < .8 || form.ForeColor.GetBrightness() > .45))
                throw new Exception("Il tema chiaro non si applica a una finestra InfoAzi.");
            ShowHidden(disk);
            var diskScan = Flatten(disk).OfType<Button>().Single(button => button.Text == "Analizza spazio");
            WaitUntil(() => diskScan.Enabled, "L’analisi del disco non si completa.");
            if (size > 0 && !Flatten(disk).OfType<ListView>().Single().Items.Cast<ListViewItem>()
                .Any(item => item.Text == "Cache di Ottimizzazione recapito"))
                throw new Exception("La stima della cache Windows non compare nell’analisi del disco.");
            disk.Hide();
            ShowHidden(apps);
            WaitUntil(() => Flatten(apps).OfType<ListView>().First().Items.Count > 0,
                "La finestra del disinstallatore non mostra l’inventario delle app.");
            apps.Hide();
            CaptureDemo(home, directory, "home-126-it");
            CaptureDemo(registry, directory, "registro-126-it");
            CaptureDemo(disk, directory, "disco-126-it");
            CaptureDemo(apps, directory, "app-126-it");
            CaptureDemo(backup, directory, "backup-126-it");
            CaptureDemo(driver, directory, "driver-126-it");
        }
        Console.WriteLine("OK: registro con attesa e ripristino, inventario app e desktop, espulsione protetta, tema chiaro, OEM HP e stima cache Windows.");
    }

    private static void VerifyFileTools(string root)
    {
        string branch = Directory.CreateDirectory(Path.Combine(root, "archivio")).FullName;
        string empty = Directory.CreateDirectory(Path.Combine(branch, "vuota")).FullName;
        File.WriteAllText(Path.Combine(branch, "foto-a.txt"), "ABC");
        File.WriteAllText(Path.Combine(root, "copia.txt"), "ABC");
        File.WriteAllText(Path.Combine(root, "altra.txt"), "XYZ");
        var space = FileTools.Scan(root, FileToolMode.Space, "", CancellationToken.None);
        var duplicates = FileTools.Scan(root, FileToolMode.Duplicates, "", CancellationToken.None);
        var folders = FileTools.Scan(root, FileToolMode.EmptyFolders, "", CancellationToken.None);
        var search = FileTools.Scan(root, FileToolMode.Search, "FOTO", CancellationToken.None);
        if (!space.Items.Any(item => item.Path == branch && item.Bytes == 3) ||
            duplicates.Items.Count != 2 || duplicates.Items.Any(item => item.Path.EndsWith("altra.txt")) ||
            folders.Items.Count != 1 || folders.Items[0].Path != empty ||
            search.Items.Count != 1 || !search.Items[0].Path.EndsWith("foto-a.txt"))
            throw new Exception("Risultati non validi per il modulo File e cartelle.");
        using (var cancel = new CancellationTokenSource())
        {
            cancel.Cancel();
            try { FileTools.Scan(root, FileToolMode.Space, "", cancel.Token); }
            catch (OperationCanceledException) { return; }
        }
        throw new Exception("La scansione non rispetta l'annullamento.");
    }

    private static void VerifyBackup(string root)
    {
        var origin = Directory.CreateDirectory(Path.Combine(root, "origine"));
        var target = Directory.CreateDirectory(Path.Combine(root, "copia"));
        if (BackupEngine.DataFolderName(target.FullName) != "Backup incrementale")
            throw new Exception("Il percorso di destinazione dipende dalla lingua dell’app.");
        Directory.CreateDirectory(Path.Combine(target.FullName, "Incremental backup"));
        if (BackupEngine.DataFolderName(target.FullName) != "Incremental backup")
            throw new Exception("Il backup salvato con il nome inglese non verrà riutilizzato.");
        var branch = Directory.CreateDirectory(Path.Combine(origin.FullName, "Documenti"));
        File.WriteAllText(Path.Combine(branch.FullName, "prova.txt"), "InfoAzi");
        string busy = Path.Combine(origin.FullName, "occupato.txt");
        File.WriteAllText(busy, "In uso");
        BackupEngine.CopyResult result;
        using (File.Open(busy, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            result = BackupEngine.CopyTree(origin.FullName, target.FullName, () => {});
        if (result.Files != 1 || result.Skipped != 1 ||
            File.ReadAllText(Path.Combine(target.FullName, "Documenti", "prova.txt")) != "InfoAzi" ||
            File.Exists(Path.Combine(target.FullName, "occupato.txt")))
            throw new Exception("Backup di prova non valido.");
        var other = Directory.CreateDirectory(Path.Combine(root, "altro", "origine"));
        var multiple = Directory.CreateDirectory(Path.Combine(root, "multiplo"));
        File.WriteAllText(Path.Combine(other.FullName, "altro.txt"), "InfoAzi");
        string missing = Path.Combine(root, "non-disponibile");
        var legacy = new[] { origin.FullName, "fixture", "daily", "1", "19:00" };
        if (!BackupEngine.PlanSources(legacy).SequenceEqual(new[] { origin.FullName }))
            throw new Exception("Piano precedente non riconosciuto.");
        var plan = legacy.Concat(new[] { other.FullName, missing }).ToArray();
        var copied = BackupEngine.CopySources(BackupEngine.PlanSources(plan), multiple.FullName, plan[1], () => {});
        if (copied.Files != 3 || copied.Skipped != 1 || copied.Unavailable.Count != 1 ||
            !File.Exists(Path.Combine(multiple.FullName, "01 - origine", "Documenti", "prova.txt")) ||
            !File.Exists(Path.Combine(multiple.FullName, "02 - origine", "altro.txt")))
            throw new Exception("Backup multiplo non valido.");
        var incremental = Directory.CreateDirectory(Path.Combine(root, "incrementale"));
        string[] origins = { origin.FullName, other.FullName };
        var first = BackupEngine.CopySources(origins, incremental.FullName, "fixture", () => {}, true);
        var second = BackupEngine.CopySources(origins.Reverse().ToArray(), incremental.FullName, "fixture", () => {}, true);
        string archived = Path.Combine(incremental.FullName, BackupEngine.SourceFolderName(origin.FullName), "occupato.txt");
        File.Delete(busy);
        string updated = Path.Combine(branch.FullName, "prova.txt");
        File.WriteAllText(updated, "Edited!");
        File.SetLastWriteTimeUtc(updated, DateTime.UtcNow.AddMinutes(1));
        var third = BackupEngine.CopySources(origins, incremental.FullName, "fixture", () => {}, true);
        if (first.Files != 3 || second.Files != 0 || second.Unchanged != 3 || third.Files != 1 ||
            third.Unchanged != 1 || !File.Exists(archived) || File.ReadAllText(Path.Combine(incremental.FullName,
                BackupEngine.SourceFolderName(origin.FullName), "Documenti", "prova.txt")) != "Edited!")
            throw new Exception("Backup incrementale non valido.");
        if (BackupEngine.SourcePath(@"\\server\condivisione\progetti") != @"\\server\condivisione\progetti" ||
            BackupFtp.ParseEntry("type=file;size=7;modify=20261126080000; prova.txt").Size != 7 ||
            BackupFtp.ParseEntry("type=file;size=7;modify=20261126080000; ..\\prova.txt") != null)
            throw new Exception("Validazione delle origini di rete non valida.");
        var single = Directory.CreateDirectory(Path.Combine(root, "singolo"));
        var savedFile = new BackupEngine.Origin(updated, true).Encode();
        var oneFile = BackupEngine.CopySources(new[] { savedFile }, single.FullName, "fixture", () => {}, true);
        var sameFile = BackupEngine.CopySources(new[] { savedFile }, single.FullName, "fixture", () => {}, true);
        if (oneFile.Files != 1 || sameFile.Unchanged != 1 || Directory.GetFiles(single.FullName, "*", SearchOption.AllDirectories).Length != 1 ||
            !File.Exists(updated) || !BackupEngine.Origin.Decode(savedFile).IsFile)
            throw new Exception("Backup di un singolo file non valido.");
        Console.WriteLine("OK: origini multiple, piano precedente, aggiornamento incrementale e validazione SMB/FTP.");
    }
}
