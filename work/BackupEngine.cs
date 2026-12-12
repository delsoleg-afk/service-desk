// SPDX-License-Identifier: MPL-2.0

using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

internal static class BackupEngine
{
    private const string Key = @"Software\InfoAzi\Cleaner\Backup";
    private const string DefaultDataFolder = "Backup incrementale";
    private const string EnglishDataFolder = "Incremental backup";
    internal const string Worker = "InfoAzi Backup Worker.exe";
    private const FileAttributes Excluded = FileAttributes.ReparsePoint | FileAttributes.Offline;

    internal static string AccountId()
    {
        using (WindowsIdentity user = WindowsIdentity.GetCurrent()) return user.User.Value;
    }

    internal static string[] ReadPlan(bool manual = false)
    {
        using (var key = Registry.CurrentUser.OpenSubKey(Key))
            return key == null ? null : key.GetValue(manual ? "PianoManuale" : "Piano") as string[];
    }

    internal static Mutex OpenGate()
    {
        return new Mutex(false, @"Local\InfoAziBackup-" + AccountId());
    }

    internal static bool TryEnter(Mutex gate)
    {
        try { return gate.WaitOne(0); }
        catch (AbandonedMutexException) { return true; }
    }

    internal static void WritePlan(string[] plan, bool manual = false)
    {
        using (var key = Registry.CurrentUser.CreateSubKey(Key))
        {
            string value = manual ? "PianoManuale" : "Piano";
            if (plan == null) key.DeleteValue(value, false);
            else key.SetValue(value, plan, RegistryValueKind.MultiString);
        }
    }

    internal static string LastResult()
    {
        using (var key = Registry.CurrentUser.OpenSubKey(Key))
            return key == null ? "" : key.GetValue("UltimoEsito", "").ToString();
    }

    internal static string LastProgress()
    {
        using (var key = Registry.CurrentUser.OpenSubKey(Key))
            return key == null ? "" : key.GetValue("Avanzamento", "").ToString();
    }

    internal static void WriteProgress(string message)
    {
        try
        {
            using (var key = Registry.CurrentUser.CreateSubKey(Key))
            {
                if (message == null) key.DeleteValue("Avanzamento", false);
                else key.SetValue("Avanzamento", message);
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        catch (System.Security.SecurityException) { }
    }

    internal static void WriteResult(string message)
    {
        using (var key = Registry.CurrentUser.CreateSubKey(Key))
            key.SetValue("UltimoEsito", DateTime.Now.ToString("g") + Environment.NewLine + message);
    }

    internal static string VolumeId(string drive)
    {
        var id = new StringBuilder(80);
        return GetVolumeNameForVolumeMountPointW(drive, id, id.Capacity) ? id.ToString() : null;
    }

    internal static DriveInfo FindVolume(string volume)
    {
        return DriveInfo.GetDrives().FirstOrDefault(drive =>
            (drive.DriveType == DriveType.Fixed || drive.DriveType == DriveType.Removable) &&
            string.Equals(VolumeId(drive.Name), volume, StringComparison.OrdinalIgnoreCase));
    }

    internal static string NormalizeLocation(string source)
    {
        if (BackupFtp.IsAddress(source)) return BackupFtp.Parse(source).AbsoluteUri;
        if (source.Length == 2 && char.IsLetter(source[0]) && source[1] == ':') source += "\\";
        if (source.StartsWith(@"\\", StringComparison.Ordinal))
        {
            var pieces = source.TrimEnd('\\').Substring(2).Split('\\');
            if (pieces.Length < 2 || pieces.Any(piece => piece.Length == 0 || piece == "." || piece == ".." ||
                piece.IndexOfAny(new[] { '?', '*', ':', '/', '"' }) >= 0))
                throw new IOException(@"Usa un percorso di rete come \\server\condivisione\cartella.");
            return new DirectoryInfo(source).FullName.TrimEnd('\\');
        }
        if (source.Length < 3 || source[1] != ':' || source[2] != Path.DirectorySeparatorChar)
            throw new IOException(Locale.Text("Seleziona una cartella locale con un percorso completo."));
        if (!char.IsLetter(source[0]) || source.IndexOfAny(Path.GetInvalidPathChars()) >= 0 ||
            source.IndexOf(':', 2) >= 0 || source.Contains("*") || source.Contains("?"))
            throw new IOException(Locale.Text("Percorso locale non valido."));
        return new DirectoryInfo(source).FullName;
    }

    internal static string SourcePath(string source)
    {
        string path = NormalizeLocation(source);
        return BackupFtp.IsAddress(path) || path.StartsWith(@"\\", StringComparison.Ordinal) ? path : SafeDirectory(path);
    }

    internal static string SafeDirectory(string path)
    {
        if (!path.StartsWith(@"\\", StringComparison.Ordinal)) return TempCleanup.SafeRoot(path);
        var folder = new DirectoryInfo(path);
        if (folder.Parent == null)
        {
            // A share root has no Win32 file attributes. Open its directory listing instead.
            using (var entries = Directory.EnumerateFileSystemEntries(folder.FullName).GetEnumerator()) entries.MoveNext();
        }
        for (var current = folder; current.Parent != null; current = current.Parent)
            if ((File.GetAttributes(current.FullName) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory)
                throw new IOException(Locale.Text("La cartella di rete non è accessibile o è un collegamento."));
        return folder.FullName.TrimEnd('\\');
    }

    internal static string SourceVolume(string source)
    {
        string root = Path.GetPathRoot(source);
        return root != null && root.Length == 3 && root[1] == ':' ? VolumeId(root) : null;
    }

    internal static string[] PlanSources(string[] plan)
    {
        if (plan == null || plan.Length < 5) return new string[0];
        return new[] { plan[0] }.Concat(plan.Skip(5)).ToArray();
    }

    internal sealed class Origin
    {
        private const string FilePrefix = "file|";
        internal readonly string Path;
        internal readonly bool IsFile;

        internal Origin(string path, bool isFile = false)
        {
            Path = path;
            IsFile = isFile;
        }

        internal string Encode()
        {
            string path = IsFile && BackupFtp.IsAddress(Path) ? BackupFtp.ParseFile(Path).AbsoluteUri : NormalizeLocation(Path);
            return IsFile ? FilePrefix + path : path;
        }

        internal static Origin Decode(string value)
        {
            return value.StartsWith(FilePrefix, StringComparison.Ordinal)
                ? new Origin(value.Substring(FilePrefix.Length), true) : new Origin(value);
        }

        internal bool SamePath(Origin other)
        {
            return string.Equals(Path, other.Path,
                BackupFtp.IsAddress(Path) ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);
        }

        public override string ToString() { return (IsFile ? "File   " : Locale.Text("Cartella   ")) + Path; }
    }

    internal sealed class Destination
    {
        private const string EjectPrefix = "espelli|";
        private const string OfflinePrefix = "usb-offline|";
        internal readonly string Path, Volume;
        internal readonly bool EjectAfterCopy, ManagedUsb;
        internal Destination(string path, string volume, bool ejectAfterCopy = false, bool managedUsb = false)
        {
            Path = path;
            Volume = volume;
            EjectAfterCopy = ejectAfterCopy && !managedUsb;
            ManagedUsb = managedUsb;
        }
        internal string Encode()
        {
            return (ManagedUsb ? OfflinePrefix : EjectAfterCopy ? EjectPrefix : "") +
                (Path == null ? Volume : "cartella|" + (Volume ?? "") + "|" + Path);
        }
        internal string Resolve()
        {
            if (string.IsNullOrEmpty(Volume)) return Path;
            var drive = FindVolume(Volume);
            if (drive == null) return null;
            return string.IsNullOrEmpty(Path) ? drive.Name :
                System.IO.Path.Combine(drive.Name, Path.Substring(System.IO.Path.GetPathRoot(Path).Length));
        }
        internal static Destination Decode(string value)
        {
            bool eject = value.StartsWith(EjectPrefix, StringComparison.Ordinal);
            bool managed = value.StartsWith(OfflinePrefix, StringComparison.Ordinal);
            if (eject) value = value.Substring(EjectPrefix.Length);
            if (managed) value = value.Substring(OfflinePrefix.Length);
            if (!value.StartsWith("cartella|", StringComparison.Ordinal)) return new Destination(null, value, eject, managed);
            var parts = value.Split(new[] { '|' }, 3);
            if (parts.Length != 3 || parts[2].Length == 0) throw new IOException(Locale.Text("Destinazione non valida."));
            string path = NormalizeLocation(parts[2]);
            return new Destination(path, parts[1], eject, managed);
        }
        internal static Destination Select(string path)
        {
            path = NormalizeLocation(path);
            if (BackupFtp.IsAddress(path)) throw new IOException(Locale.Text("Scegli una destinazione locale o SMB."));
            path = SafeDirectory(path);
            return new Destination(path, SourceVolume(path));
        }
    }

    internal static bool IsInside(string path, string folder)
    {
        string root = folder.TrimEnd('\\');
        return path.TrimEnd('\\').Equals(root, StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase);
    }

    internal static CopyResult CopyPlan(string[] plan, string path, Action verifyDestination,
        IDictionary<string, string> snapshots = null, Action<string> progress = null)
    {
        string[] sources = PlanSources(plan);
        if (sources.Length == 0) throw new IOException(Locale.Text("Aggiungi un file o una cartella di origine."));
        var targetAncestors = new HashSet<string>(StringComparer.Ordinal);
        for (var folder = new DirectoryInfo(path); folder != null; folder = folder.Parent)
        {
            string identity = TempCleanup.DirectoryIdentity(folder.FullName);
            if (identity != null) targetAncestors.Add(identity);
        }
        foreach (string source in sources.Select(Origin.Decode).Where(s => !s.IsFile && !BackupFtp.IsAddress(s.Path)).Select(s => s.Path))
            if (IsInside(path, source) || targetAncestors.Contains(TempCleanup.DirectoryIdentity(source)))
                throw new IOException(Locale.Text("Scegli una destinazione esterna alle cartelle di origine."));
        verifyDestination();
        string basePath = ChildFolder(ChildFolder(path, "InfoAzi Backup"), AccountId());
        var history = new BackupHistory.Capture(basePath, verifyDestination, progress);
        var result = CopySources(sources, "", "destinazione-selezionata", verifyDestination, true, snapshots, history, progress);
        verifyDestination();
        if (progress != null) progress(Locale.Text("Registrazione del punto di ripristino…"));
        result.Version = history.Commit(result.Skipped);
        return result;
    }

    internal static T RetrySmb<T>(Func<T> operation, Action<int> wait)
    {
        for (int attempt = 0; ; attempt++)
        {
            try { return operation(); }
            catch (IOException error)
            {
                uint code = unchecked((uint)error.HResult);
                if (code == 0x80090006 || code == 0xC000A000)
                    throw new IOException(Locale.Text("La verifica della firma SMB del server di backup è fallita."), error);
                if (!IsSmbConnectionError(error)) throw;
                if (attempt == 2) throw new IOException(Locale.Text("Server di backup SMB non raggiungibile. Controlla la rete del server o del NAS."), error);
                wait(attempt + 1);
            }
        }
    }

    private static bool IsSmbConnectionError(IOException error)
    {
        uint code = unchecked((uint)error.HResult);
        if ((code & 0xFFFF0000) != 0x80070000) return false;
        switch (code & 0xFFFF)
        {
            case 53: case 59: case 64: case 121: case 1222: case 1231: case 1232: case 1236:
                return true;
            default: return false;
        }
    }

    internal static string DataFolderName(string basePath)
    {
        if (!Directory.Exists(Path.Combine(basePath, DefaultDataFolder)) &&
            Directory.Exists(Path.Combine(basePath, EnglishDataFolder)))
            return EnglishDataFolder;
        return DefaultDataFolder;
    }

    internal static int Run(bool notify, bool manual, bool managedUsb = false, bool shadowCopy = false)
    {
        using (var gate = OpenGate())
        {
            if (!TryEnter(gate)) return 3;
            string message;
            int code;
            string path = null;
            bool volume = false;
            var activity = System.Diagnostics.Stopwatch.StartNew();
            int updates = 0;
            WriteProgress(Locale.Text("Verifica della destinazione…"));
            Action<string> progress = status =>
            {
                if (updates++ >= 2 && activity.ElapsedMilliseconds < 350) return;
                WriteProgress(status);
                activity.Restart();
            };
            try
            {
                var plan = ReadPlan(manual);
                if (plan == null || plan.Length < 5) throw new IOException(Locale.Text("Piano di backup assente o non valido."));
                var destination = Destination.Decode(plan[1]);
                if (destination.ManagedUsb != managedUsb)
                    throw new IOException(Locale.Text("Avvia il backup USB gestito dalla sua pianificazione."));
                if (managedUsb)
                {
                    var disk = ManagedBackupDisk.ReadEnrollment();
                    if (!ManagedBackupDisk.ValidEnrollment(disk) || !string.Equals(destination.Volume, disk[0], StringComparison.OrdinalIgnoreCase))
                        throw new IOException(Locale.Text("Disco USB di backup non configurato."));
                }
                volume = !string.IsNullOrEmpty(destination.Volume) &&
                    (string.IsNullOrEmpty(destination.Path) || !string.Equals(Path.GetPathRoot(destination.Path),
                        Path.GetPathRoot(Environment.SystemDirectory), StringComparison.OrdinalIgnoreCase));
                path = destination.Resolve();
                if (path == null && (notify || (shadowCopy && !manual && !managedUsb))) path = WaitForDrive(destination.Resolve);
                if (path == null) throw new IOException(Locale.Text("Unità di destinazione scollegata o non disponibile."));
                bool network = path.StartsWith(@"\\", StringComparison.Ordinal);
                Action<int> waitNetwork = attempt => Thread.Sleep(attempt * 900);
                path = network ? RetrySmb(() => SafeDirectory(path), waitNetwork) : SafeDirectory(path);
                var serverProbe = System.Diagnostics.Stopwatch.StartNew();
                Action verifyDestination = () => {
                    if (network && serverProbe.ElapsedMilliseconds >= 2500)
                    {
                        SafeDirectory(path);
                        serverProbe.Restart();
                    }
                    if (!string.IsNullOrEmpty(destination.Volume) &&
                        !string.Equals(SourceVolume(path), destination.Volume, StringComparison.OrdinalIgnoreCase))
                        throw new IOException(Locale.Text("L’unità di backup è stata scollegata."));
                };
                var snapshots = shadowCopy ? BackupShadowCopy.Read() : null;
                var result = network ? RetrySmb(() => CopyPlan(plan, path, verifyDestination, snapshots, progress), waitNetwork)
                    : CopyPlan(plan, path, verifyDestination, snapshots, progress);
                verifyDestination();
                code = result.Skipped == 0 ? 0 : 1;
                string basePath = Path.Combine(path, "InfoAzi Backup", AccountId());
                message = (code == 0 ? Locale.Text("Backup completato.") : Locale.Text("Backup parziale.")) + Environment.NewLine +
                    string.Format(Locale.Text("Contenuti salvati: {0} · riutilizzati: {1} · elementi saltati: {2}"), result.Files, result.Unchanged, result.Skipped) +
                    Environment.NewLine + (result.Version == null ? Locale.Text("Nessun punto di ripristino registrato.") :
                        string.Format(Locale.Text("Punto di ripristino del {0:g}"), result.Version.Value.ToLocalTime())) +
                    Environment.NewLine + BackupHistory.PathFor(basePath);
                if (result.ShadowSources > 0)
                    message += Environment.NewLine + string.Format(Locale.Text("Origini lette con Shadow Copy: {0}."), result.ShadowSources);
                if (result.Unavailable.Count > 0)
                    message += Environment.NewLine + "Dettagli:" + Environment.NewLine +
                        string.Join(Environment.NewLine, result.Unavailable);
                if (destination.EjectAfterCopy)
                    message += Environment.NewLine + Environment.NewLine + (code == 0
                        ? BackupDriveEject.Eject(path, destination.Volume)
                        : Locale.Text("Espulsione automatica saltata perché il backup è parziale."));
                else if (volume && !managedUsb)
                    message += Environment.NewLine + Environment.NewLine +
                        Locale.Text("Se hai usato un’unità esterna, puoi rimuoverla in sicurezza da Windows.");
            }
            catch (Exception ex)
            {
                code = 2;
                message = Locale.Text("Backup non completato. ") + ex.Message;
                if (path != null) message += Environment.NewLine + path;
            }
            try
            {
                WriteResult(message);
            }
            finally { WriteProgress(null); gate.ReleaseMutex(); }
            if (notify && (code != 2 || path != null))
                MessageBox.Show(message, "InfoAzi · Backup",
                    MessageBoxButtons.OK, code == 0 ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
            return code;
        }
    }

    private static string WaitForDrive(Func<string> resolve)
    {
        string path = null;
        using (var dialog = new Form
        {
            Text = Locale.Text("InfoAzi · Unità di backup scollegata"),
            StartPosition = FormStartPosition.CenterScreen, FormBorderStyle = FormBorderStyle.FixedDialog,
            MinimizeBox = false, MaximizeBox = false, AutoScaleMode = AutoScaleMode.Dpi,
            AutoScaleDimensions = new SizeF(96, 96), ClientSize = new Size(480, 158),
            Font = SystemFonts.MessageBoxFont
        })
        using (var timer = new System.Windows.Forms.Timer { Interval = 1200 })
        {
            CleanerTheme.Apply(dialog);
            var message = new Label
            {
                Dock = DockStyle.Fill, Padding = new Padding(19, 17, 18, 8),
                Text = Locale.Text("Collega l’unità del piano. Il backup partirà automaticamente appena Windows la rileva.")
            };
            var cancel = new Button
            {
                Text = Locale.Text("Annulla"), AutoSize = true, DialogResult = DialogResult.Cancel,
                Margin = new Padding(10)
            };
            var actions = new FlowLayoutPanel
            { Dock = DockStyle.Bottom, Height = 48, FlowDirection = FlowDirection.RightToLeft };
            actions.Controls.Add(cancel);
            var progress = new ProgressBar
            {
                Dock = DockStyle.Bottom, Height = 12, Style = ProgressBarStyle.Marquee, MarqueeAnimationSpeed = 28,
                AccessibleName = Locale.Text("Avanzamento dell’operazione")
            };
            dialog.Controls.Add(message);
            dialog.Controls.Add(progress);
            dialog.Controls.Add(actions);
            dialog.CancelButton = cancel;

            timer.Tick += async (sender, args) =>
            {
                timer.Stop();
                string detected = null;
                try { detected = await Task.Run(resolve); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                if (dialog.IsDisposed || !dialog.Visible) return;
                if (detected == null) timer.Start();
                else
                {
                    path = detected;
                    dialog.DialogResult = DialogResult.OK;
                }
            };
            dialog.Shown += (sender, args) => timer.Start();
            return dialog.ShowDialog() == DialogResult.OK ? path : null;
        }
    }

    internal static string ChildFolder(string parent, string name)
    {
        string path = Path.Combine(SafeDirectory(parent), name);
        Directory.CreateDirectory(path);
        return SafeDirectory(path);
    }

    internal sealed class CopyResult
    {
        internal int Files, Skipped, Unchanged, ShadowSources;
        internal DateTime? Version;
        internal readonly List<string> Unavailable = new List<string>();
    }

    internal static CopyResult CopySources(string[] sources, string target, string destinationId, Action verifyDrive,
        bool incremental = false, IDictionary<string, string> snapshots = null, BackupHistory.Capture history = null,
        Action<string> progress = null)
    {
        var result = new CopyResult();
        for (int i = 0; i < sources.Length; i++)
        {
            if (progress != null) progress(string.Format(Locale.Text("Controllo origine {0} di {1}…"), i + 1, sources.Length));
            verifyDrive();
            var origin = Origin.Decode(sources[i]);
            try
            {
                string source = origin.IsFile && BackupFtp.IsAddress(origin.Path)
                    ? BackupFtp.ParseFile(origin.Path).AbsoluteUri : NormalizeLocation(origin.Path);
                bool remote = BackupFtp.IsAddress(source);
                if (!remote && string.Equals(SourceVolume(source), destinationId, StringComparison.OrdinalIgnoreCase))
                    throw new IOException(Locale.Text("Origine sulla stessa unità del backup."));
                string snapshot = remote ? null : BackupShadowCopy.Source(source, snapshots);
                if (!remote && !origin.IsFile && snapshot == null) SafeDirectory(source);
                string name = incremental ? TargetFolder(target, SourceFolderName(source), history) : sources.Length == 1 ? target :
                    ChildFolder(target, string.Format("{0:00} - {1}", i + 1, Path.GetFileName(source)));
                if (history != null) history.AddOrigin(name, new Origin(source, origin.IsFile));
                CopyResult copied;
                if (remote)
                    copied = origin.IsFile ? BackupFtp.CopyFile(new Uri(source), name, verifyDrive, history) :
                        BackupFtp.Copy(new Uri(source), name, verifyDrive, history);
                else if (snapshot != null)
                {
                    copied = CopyFromSnapshot(snapshot, name, origin.IsFile, verifyDrive, incremental, history);
                    result.ShadowSources++;
                }
                else if (origin.IsFile)
                {
                    SafeDirectory(Path.GetDirectoryName(source));
                    copied = new CopyResult();
                    CopyFile(new FileInfo(source), name, verifyDrive, incremental,
                        incremental && history == null ? TimestampTolerance(name) : TimeSpan.Zero, copied, history);
                }
                else copied = CopyTree(source, name, verifyDrive, incremental, history);
                result.Files += copied.Files;
                result.Skipped += copied.Skipped;
                result.Unchanged += copied.Unchanged;
                result.Unavailable.AddRange(copied.Unavailable.Take(Math.Max(0, 10 - result.Unavailable.Count)));
            }
            catch (Exception ex)
            {
                if (!(ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException)) throw;
                verifyDrive();
                result.Skipped++;
                if (result.Unavailable.Count < 10) result.Unavailable.Add(origin.Path + " — " + ex.Message);
            }
        }
        return result;
    }

    internal static string TargetFolder(string parent, string name, BackupHistory.Capture history)
    {
        return history == null ? ChildFolder(parent, name) : history.AddDirectory(parent, name);
    }

    private static CopyResult CopyFromSnapshot(string source, string target, bool file, Action verifyDrive,
        bool incremental, BackupHistory.Capture history)
    {
        var result = new CopyResult();
        TimeSpan tolerance = incremental && history == null ? TimestampTolerance(target) : TimeSpan.Zero;
        var pending = new Stack<KeyValuePair<string, string>>();
        pending.Push(new KeyValuePair<string, string>(source, target));
        while (pending.Count > 0)
        {
            var folder = pending.Pop();
            verifyDrive();
            string pattern = file ? folder.Key : folder.Key.TrimEnd('\\') + "\\*";
            try
            {
                foreach (var entry in BackupShadowCopy.Entries(pattern))
                {
                    verifyDrive();
                    if ((entry.Attributes & Excluded) != 0 || entry.Name.EndsWith(".", StringComparison.Ordinal) ||
                        entry.Name.EndsWith(" ", StringComparison.Ordinal)) { result.Skipped++; continue; }
                    string original = file ? folder.Key : folder.Key.TrimEnd('\\') + "\\" + entry.Name;
                    try
                    {
                        if ((entry.Attributes & FileAttributes.Directory) != 0)
                        {
                            if (file) throw new IOException(Locale.Text("Origine non disponibile come file."));
                            pending.Push(new KeyValuePair<string, string>(original, TargetFolder(folder.Value, entry.Name, history)));
                        }
                        else CopyEntry(entry.Name, entry.Length, entry.Modified, folder.Value, verifyDrive,
                            incremental, tolerance, result, () => BackupShadowCopy.OpenFile(original), history);
                    }
                    catch (IOException ex) { Skip(result, entry.Name, ex.Message); }
                    catch (UnauthorizedAccessException ex) { Skip(result, entry.Name, ex.Message); }
                }
            }
            catch (IOException ex) { Skip(result, folder.Key, ex.Message); }
            catch (UnauthorizedAccessException ex) { Skip(result, folder.Key, ex.Message); }
        }
        return result;
    }

    internal static string SourceFolderName(string source)
    {
        bool ftp = BackupFtp.IsAddress(source);
        string name = ftp ? new Uri(source).Host : Path.GetFileName(source);
        if (string.IsNullOrWhiteSpace(name)) name = "Origine";
        foreach (char invalid in Path.GetInvalidFileNameChars()) name = name.Replace(invalid, '_');
        if (name.Length > 45) name = name.Substring(0, 45);
        using (var sha = SHA256.Create())
            return "Origine - " + name + " - " + BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(
                ftp ? source : source.ToUpperInvariant())), 0, 8).Replace("-", "");
    }

    internal static bool Matches(string path, long length, DateTime modified, TimeSpan tolerance)
    {
        var existing = new FileInfo(path);
        return existing.Exists && (existing.Attributes & Excluded) == 0 &&
            existing.Length == length && (existing.LastWriteTimeUtc - modified).Duration() <= tolerance;
    }

    internal static TimeSpan TimestampTolerance(string target)
    {
        string format = target.StartsWith(@"\\", StringComparison.Ordinal) ? "" :
            new DriveInfo(Path.GetPathRoot(target)).DriveFormat;
        if (format.StartsWith("FAT", StringComparison.OrdinalIgnoreCase)) return TimeSpan.FromSeconds(2);
        return format.Equals("exFAT", StringComparison.OrdinalIgnoreCase) ? TimeSpan.FromMilliseconds(10) : TimeSpan.Zero;
    }

    internal static void RemovePartial(string partial, Action verifyDestination)
    {
        if (partial == null || !File.Exists(partial)) return;
        verifyDestination();
        try { File.Delete(partial); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    internal static void PublishCopy(string partial, string destination, DateTime modified)
    {
        File.SetLastWriteTimeUtc(partial, modified);
        if (!MoveFileExW(TempCleanup.ExtendedPath(partial), TempCleanup.ExtendedPath(destination), 9))
            throw new IOException(new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error()).Message);
    }

    internal static CopyResult CopyTree(string source, string target, Action verifyDestination, bool incremental = false,
        BackupHistory.Capture history = null)
    {
        var result = new CopyResult();
        var pending = new Stack<KeyValuePair<string, string>>();
        source = SafeDirectory(source);
        if (history == null) target = SafeDirectory(target);
        var tolerance = incremental && history == null ? TimestampTolerance(target) : TimeSpan.Zero;
        if (history == null && IsInside(target, source))
            throw new IOException(Locale.Text("La destinazione si trova nella cartella di origine."));
        pending.Push(new KeyValuePair<string, string>(source, target));
        while (pending.Count != 0)
        {
            var path = pending.Pop();
            verifyDestination();
            FileSystemInfo[] entries;
            try { entries = new DirectoryInfo(SafeDirectory(path.Key)).GetFileSystemInfos(); }
            catch (IOException ex) { Skip(result, path.Key, ex.Message); continue; }
            catch (UnauthorizedAccessException ex) { Skip(result, path.Key, ex.Message); continue; }
            foreach (var entry in entries)
            {
                verifyDestination();
                try
                {
                    if (entry is DirectoryInfo)
                    {
                        if ((entry.Attributes & Excluded) != 0) { result.Skipped++; continue; }
                        pending.Push(new KeyValuePair<string, string>(SafeDirectory(entry.FullName),
                            TargetFolder(path.Value, entry.Name, history)));
                    }
                    else CopyFile((FileInfo)entry, path.Value, verifyDestination, incremental, tolerance, result, history);
                }
                catch (IOException ex) { Skip(result, entry.FullName, ex.Message); }
                catch (UnauthorizedAccessException ex) { Skip(result, entry.FullName, ex.Message); }
            }
        }
        return result;
    }

    private static void CopyFile(FileInfo file, string folder, Action verifyDestination,
        bool incremental, TimeSpan tolerance, CopyResult result, BackupHistory.Capture history)
    {
        if ((File.GetAttributes(file.FullName) & (Excluded | FileAttributes.Directory)) != 0)
        {
            Skip(result, file.FullName, Locale.Text("Origine non disponibile come file."));
            return;
        }
        CopyEntry(file.Name, file.Length, file.LastWriteTimeUtc, folder, verifyDestination, incremental, tolerance, result, () =>
        {
            var input = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (TempCleanup.IsSamePath(input.SafeFileHandle, file.FullName)) return input;
            input.Dispose();
            throw new IOException(Locale.Text("Il percorso del file è cambiato."));
        }, history);
    }

    private static void CopyEntry(string name, long length, DateTime modified, string folder, Action verifyDestination,
        bool incremental, TimeSpan tolerance, CopyResult result, Func<Stream> open, BackupHistory.Capture history)
    {
        if (history != null)
        {
            history.StoreFromStream(folder, name, length, modified, result, open);
            return;
        }
        string destination = Path.Combine(SafeDirectory(folder), name);
        if (incremental && Matches(destination, length, modified, tolerance))
        {
            result.Unchanged++;
            return;
        }
        string partial = null;
        try
        {
            using (var input = open())
            {
                verifyDestination();
                partial = Path.Combine(folder, ".incompleto-" + Guid.NewGuid().ToString("N"));
                using (var output = new FileStream(partial, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    if (!TempCleanup.IsSamePath(output.SafeFileHandle, partial))
                        throw new IOException(Locale.Text("Destinazione reindirizzata."));
                    input.CopyTo(output);
                    output.Flush(true);
                }
            }
            verifyDestination();
            PublishCopy(partial, destination, modified);
            result.Files++;
        }
        finally { RemovePartial(partial, verifyDestination); }
    }

    private static void Skip(CopyResult result, string path, string reason)
    {
        result.Skipped++;
        if (result.Unavailable.Count < 10) result.Unavailable.Add(path + " — " + reason);
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern bool GetVolumeNameForVolumeMountPointW(string path, StringBuilder name, int length);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool MoveFileExW(string source, string destination, int flags);
}

#if INFOAZI_BACKUP_WORKER
internal static class Program
{
    private static readonly string SuiteFolder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "InfoAzi", "Cleaner");

    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length == 2 && args[0] == AppUninstallProcess.WorkerArgument)
            return AppUninstallProcess.RunWorker(args[1]);
        if (args.Length == 1 && (args[0] == "--after-setup" || args[0] == "--after-update"))
            return 0;
        if (args.Length == 1 && (args[0] == ServiceDeskTray.WorkerArgument || args[0] == "--startup-notice"))
            return RunStartupTray();
        if (args.Length == 1 && args[0] == ManagedBackupDisk.OrchestrateArgument)
            return ManagedBackupDisk.RunCoordinated(false, true);
        if (args.Length == 1 && args[0] == ManagedBackupDisk.OrchestrateManualArgument)
            return ManagedBackupDisk.RunCoordinated(true, true);
        if (args.Length == 1 && args[0] == ManagedBackupDisk.CopyArgument)
            return BackupEngine.Run(false, false, true, true);
        if (args.Length == 1 && args[0] == ManagedBackupDisk.CopyManualArgument)
            return BackupEngine.Run(false, true, true, true);
        if (args.Length == 1 && args[0] == "--shadow-scheduled")
            return ManagedBackupDisk.RunCoordinated(false, false);
        if (args.Length == 1 && args[0] == "--shadow-manual")
            return ManagedBackupDisk.RunCoordinated(true, false);
        if (args.Length == 1 && args[0] == "--shadow-copy")
            return BackupEngine.Run(false, false, false, true);
        if (args.Length == 1 && args[0] == "--shadow-copy-manual")
            return BackupEngine.Run(false, true, false, true);
        bool manual = args.Length > 0 && args[0] == "--manual";
        return BackupEngine.Run(!manual, manual);
    }

    private static void OpenInstalledSuite()
    {
        if (!IsInstalledInInteractiveSession()) return;
        try
        {
            using (var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                Path.Combine(SuiteFolder, "InfoAzi Cleaner.exe")) { UseShellExecute = true, WorkingDirectory = SuiteFolder })) { }
        }
        catch (System.ComponentModel.Win32Exception error)
        {
            if (error.NativeErrorCode != 1223)
                MessageBox.Show(Locale.Text("Apri InfoAzi dal menu Start."), "InfoAzi", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
    }

    private static int RunStartupTray()
    {
        if (!IsInstalledInInteractiveSession() || !Environment.UserInteractive) return 2;
        bool first;
        using (var instance = new Mutex(false, @"Local\InfoAzi.ServiceDesk.SignInNotice", out first))
        {
            if (!first) return 0;
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            using (var icon = System.Drawing.Icon.ExtractAssociatedIcon(Application.ExecutablePath))
            using (var tray = new ServiceDeskTray(icon ?? System.Drawing.SystemIcons.Application,
                OpenInstalledSuite))
                Application.Run(tray);
        }
        return 0;
    }

    private static bool IsInstalledInInteractiveSession()
    {
        if (!string.Equals(AppDomain.CurrentDomain.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar), SuiteFolder,
            StringComparison.OrdinalIgnoreCase)) return false;
        using (var current = System.Diagnostics.Process.GetCurrentProcess())
            return current.SessionId != 0;
    }
}
#endif
