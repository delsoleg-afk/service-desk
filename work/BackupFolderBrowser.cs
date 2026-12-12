// SPDX-License-Identifier: MPL-2.0

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

internal sealed class BackupFolderBrowser : WindowsToolWindow
{
    private readonly TextBox address, login, password, filter, selectedLocation;
    private readonly ListBox folders;
    private readonly Button choose, up;
    private readonly Button addSelected;
    private readonly Button deepSearch;
    private readonly bool destination;
    private readonly Uri originalFtp;
    private Uri lastFtp;
    private string current;
    private string credential;
    private int request;
    private bool ready;
    private Folder[] entries = new Folder[0];
    private CancellationTokenSource search;
    internal string SelectedPath { get; private set; }
    internal BackupEngine.Origin[] SelectedOrigins { get; private set; }

    internal BackupFolderBrowser(string existing, bool destination, bool editing = false) : base(
        destination ? Locale.Text("Sfoglia destinazione") : Locale.Text("Sfoglia origine"), "")
    {
        this.destination = destination;
        originalFtp = !destination && BackupFtp.IsAddress(existing ?? "") ? BackupFtp.Parse(existing) : null;
        ClientSize = new Size(1005, 675);
        MinimumSize = new Size(730, 525);
        AddButton(Locale.Text("Questo PC"), async (sender, args) => await NavigateAsync(""));
        up = AddButton(Locale.Text("Livello superiore"), async (sender, args) => await NavigateAsync(ParentLocation(current)));
        AddButton(Locale.Text("Percorso di rete"), (sender, args) =>
        {
            address.Focus();
            address.SelectAll();
            Status.Text = Locale.Text(destination ? @"Inserisci un percorso SMB come \\server\condivisione." :
                "Inserisci un percorso SMB o un indirizzo FTP/FTPS.");
        });
        AddButton(Locale.Text("Apri percorso"), async (sender, args) => await NavigateAsync(address.Text.Trim()));
        addSelected = AddFooterButton(destination ? Locale.Text("Usa cartella selezionata") :
            editing ? Locale.Text("Usa selezionato") : Locale.Text("Aggiungi selezionati"),
            async (sender, args) => await ConfirmSelectionAsync(folders.SelectedItems.Cast<Folder>().ToArray()), true);
        choose = AddFooterButton(destination ? Locale.Text("Usa questa cartella") : Locale.Text("Usa cartella aperta"),
            async (sender, args) => await SelectCurrentAsync());
        addSelected.Enabled = false;
        choose.Enabled = up.Enabled = false;
        var cancel = AddFooterButton(Locale.Text("Annulla"), (sender, args) => Close());
        cancel.DialogResult = DialogResult.Cancel;
        CancelButton = cancel;

        var body = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 6, Margin = new Padding(0) };
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 133));
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        body.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        body.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        body.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        body.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        body.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        body.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        address = AddInput(body, 0, Locale.Text("Percorso"));
        login = AddInput(body, 1, Locale.Text("Utente FTPS"));
        password = AddInput(body, 2, Locale.Text("Password FTPS"));
        password.UseSystemPasswordChar = true;
        EventHandler updateFtpInputs = (sender, args) =>
        {
            bool visible = !destination && address.Text.TrimStart().StartsWith("ftps://", StringComparison.OrdinalIgnoreCase);
            body.GetControlFromPosition(0, 1).Visible = login.Visible = visible;
            body.GetControlFromPosition(0, 2).Visible = password.Visible = visible;
        };
        address.TextChanged += updateFtpInputs;
        updateFtpInputs(null, EventArgs.Empty);
        body.Controls.Add(new Label { Text = Locale.Text("Cerca per nome"), Anchor = AnchorStyles.Left, AutoSize = true }, 0, 3);
        var searchRow = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2 };
        searchRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        searchRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        filter = new TextBox { AccessibleName = Locale.Text("Cerca per nome"), Dock = DockStyle.Fill };
        CleanerTheme.StyleData(filter);
        deepSearch = new CleanerButton(Locale.Text("Cerca anche nelle sottocartelle")) { Enabled = false };
        searchRow.Controls.Add(filter, 0, 0);
        searchRow.Controls.Add(deepSearch, 1, 0);
        body.Controls.Add(searchRow, 1, 3);
        folders = new ListBox
        {
            Dock = DockStyle.Fill, HorizontalScrollbar = true,
            AccessibleName = destination ? Locale.Text("Sottocartelle e unità") : Locale.Text("File, cartelle e unità"),
            IntegralHeight = false, SelectionMode = destination || editing ? SelectionMode.One : SelectionMode.MultiExtended,
            DisplayMember = "DisplayName"
        };
        CleanerTheme.StyleData(folders);
        body.Controls.Add(folders, 0, 4);
        body.SetColumnSpan(folders, 2);
        selectedLocation = AddInput(body, 5, Locale.Text("Selezione"));
        selectedLocation.ReadOnly = true;
        WrapPath(selectedLocation);
        LayoutPanel.Controls.Add(body, 0, 3);
        address.KeyDown += async (sender, args) =>
        {
            if (args.KeyCode != Keys.Enter) return;
            args.SuppressKeyPress = true;
            await NavigateAsync(address.Text.Trim());
        };
        folders.DoubleClick += async (sender, args) => await OpenSelected();
        folders.KeyDown += async (sender, args) =>
        {
            if (args.KeyCode != Keys.Enter) return;
            args.SuppressKeyPress = true;
            await OpenSelected();
        };
        folders.SelectedIndexChanged += (sender, args) => UpdateChoices();
        address.TextChanged += (sender, args) => { CancelSearch(); UpdateChoices(); };
        login.TextChanged += (sender, args) => { CancelSearch(); ready = false; UpdateChoices(); };
        password.TextChanged += (sender, args) => { CancelSearch(); ready = false; UpdateChoices(); };
        filter.TextChanged += (sender, args) =>
        {
            CancelSearch();
            if (!ListingIsCurrent()) return;
            string name = filter.Text.Trim();
            ShowEntries(entries.Where(item => item.Name.IndexOf(name, StringComparison.CurrentCultureIgnoreCase) >= 0).ToArray());
            Status.Text = name.Length == 0 ? BrowseHint() : MatchCount(folders.Items.Count);
        };
        deepSearch.Click += async (sender, args) => await SearchAsync();
        filter.KeyDown += async (sender, args) =>
        {
            if (args.KeyCode != Keys.Enter || !deepSearch.Enabled) return;
            args.SuppressKeyPress = true;
            await SearchAsync();
        };
        FormClosed += (sender, args) => CancelSearch();
        Shown += async (sender, args) => await NavigateAsync(existing ?? "");
    }

    private static TextBox AddInput(TableLayoutPanel body, int row, string label)
    {
        var box = new TextBox { Dock = DockStyle.Fill, AccessibleName = label };
        body.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left }, 0, row);
        body.Controls.Add(box, 1, row);
        CleanerTheme.StyleData(box);
        return box;
    }

    private bool ListingIsCurrent()
    {
        return ready && string.Equals(address.Text, current, StringComparison.Ordinal);
    }

    private bool CurrentCanBeSelected()
    {
        return ListingIsCurrent() && !string.IsNullOrEmpty(current) && !IsHost(current);
    }

    private void UpdateChoices()
    {
        bool listed = ListingIsCurrent();
        choose.Enabled = CurrentCanBeSelected();
        addSelected.Enabled = listed && folders.SelectedItems.Count > 0;
        var selected = listed ? folders.SelectedItem as Folder : null;
        string description = listed && folders.SelectedItems.Count > 1
            ? string.Format(Locale.Text("{0} elementi selezionati"), folders.SelectedItems.Count)
            : selected == null ? "" : selected.Path;
        if (selectedLocation.Text != description)
        {
            selectedLocation.Text = description;
            selectedLocation.SelectionStart = 0;
        }
        if (description.Length != 0 && Status.Text == BrowseHint()) Status.Text = "";
        folders.Enabled = filter.Enabled = listed;
        // Keep the parent button available after a failed attempt to open a child.
        up.Enabled = !string.IsNullOrEmpty(current);
        deepSearch.Enabled = CurrentCanBeSelected() && !BackupFtp.IsAddress(current) &&
            filter.Text.Trim().Length > 0 && search == null;
    }

    private Task SelectCurrentAsync()
    {
        return CurrentCanBeSelected() ? ConfirmSelectionAsync(new[] { new Folder("", current) }) : Task.FromResult(0);
    }

    private async Task ConfirmSelectionAsync(Folder[] selected)
    {
        if (!ListingIsCurrent() || selected.Length == 0) return;
        int attempt = ++request;
        CancelSearch();
        ready = false;
        UpdateChoices();
        Status.Text = Locale.Text("Verifica dei percorsi selezionati…");
        Activity.SetActive(true);
        bool confirmed = false;
        try
        {
            var check = Task.Run(() => ValidateSelection(selected));
            if (await Task.WhenAny(check, Task.Delay(TimeSpan.FromSeconds(10))) != check)
            {
                if (!IsDisposed && attempt == request)
                    Status.Text = Locale.Text("Il percorso tarda a rispondere. Puoi riprovare o sceglierne un altro.");
                return;
            }
            string error = await check;
            if (IsDisposed || attempt != request || address.Text != current) return;
            if (error != null) { Status.Text = error; return; }
            if (destination)
            {
                SelectedPath = selected[0].Path;
                confirmed = true;
                DialogResult = DialogResult.OK;
                return;
            }
            var origins = selected.Select(item => new BackupEngine.Origin(item.Path, item.IsFile)).ToArray();
            foreach (var item in origins)
                if (BackupFtp.IsAddress(item.Path))
                    BackupFtp.SaveCredential(item.IsFile ? BackupFtp.ParseFile(item.Path) : BackupFtp.Parse(item.Path), credential);
            SelectedOrigins = origins;
            confirmed = true;
            DialogResult = DialogResult.OK;
        }
        catch (Exception ex) { if (!IsDisposed && attempt == request) Status.Text = ex.Message; }
        finally
        {
            if (attempt == request) Activity.SetActive(false);
            if (!confirmed && !IsDisposed && attempt == request)
            {
                ready = true;
                UpdateChoices();
            }
        }
    }

    private static string ValidateSelection(Folder[] selected)
    {
        try
        {
            foreach (var item in selected)
            {
                if (BackupFtp.IsAddress(item.Path)) continue; // Already obtained from a successful listing.
                if (item.IsFile)
                {
                    BackupEngine.SafeDirectory(Path.GetDirectoryName(item.Path));
                    if ((File.GetAttributes(item.Path) & (FileAttributes.Directory | FileAttributes.ReparsePoint | FileAttributes.Offline)) != 0)
                        return Locale.Text("Il file selezionato non è disponibile per il backup.");
                }
                else BackupEngine.SafeDirectory(item.Path);
            }
            return null;
        }
        catch (Exception ex) { return ex.Message; }
    }

    private Task OpenSelected()
    {
        if (!ListingIsCurrent()) return Task.FromResult(0);
        var item = folders.SelectedItem as Folder;
        if (item == null) return Task.FromResult(0);
        if (!item.IsFile) return NavigateAsync(item.Path);
        return ConfirmSelectionAsync(new[] { item });
    }

    private async Task NavigateAsync(string path)
    {
        int attempt = ++request;
        CancelSearch();
        ready = false;
        filter.Clear();
        string user = login.Text.Trim(), secret = password.Text;
        Uri requested;
        if (BackupFtp.IsAddress(path) && Uri.TryCreate(path, UriKind.Absolute, out requested))
        {
            if (lastFtp != null && !string.Equals(requested.GetLeftPart(UriPartial.Authority),
                lastFtp.GetLeftPart(UriPartial.Authority), StringComparison.OrdinalIgnoreCase))
            {
                login.Clear();
                password.Clear();
                user = secret = "";
            }
            lastFtp = requested;
        }
        address.Text = path;
        UpdateChoices();
        Status.Text = Locale.Text("Lettura del percorso…");
        Activity.SetActive(true);
        var browsing = Task.Run(() =>
        {
            try { return Tuple.Create(Browse(path, user, secret), (string)null); }
            catch (Exception ex) { return Tuple.Create((Listing)null, ex.Message); }
        });
        try
        {
            if (await Task.WhenAny(browsing, Task.Delay(TimeSpan.FromSeconds(12))) != browsing)
            {
                if (!IsDisposed && attempt == request && address.Text == path)
                    Status.Text = Locale.Text("Il percorso tarda a rispondere. Puoi riprovare o sceglierne un altro.");
                return;
            }
            var result = await browsing;
            if (IsDisposed || attempt != request || address.Text != path ||
                login.Text.Trim() != user || password.Text != secret) return;
            if (result.Item1 == null) { Status.Text = result.Item2; return; }
            var listing = result.Item1;
            current = listing.Path;
            credential = listing.Credential;
            address.Text = current;
            entries = listing.Folders;
            ShowEntries(entries, listing.SelectedPath);
            ready = true;
            UpdateChoices();
            Status.Text = BrowseHint();
        }
        catch (Exception ex)
        {
            if (!IsDisposed && attempt == request) Status.Text = ex.Message;
        }
        finally { if (attempt == request) Activity.SetActive(false); }
    }

    private void CancelSearch()
    {
        var previous = search;
        search = null;
        if (previous != null)
        {
            previous.Cancel();
            Activity.SetActive(false);
        }
    }

    private void ShowEntries(Folder[] items, string selected = null)
    {
        folders.BeginUpdate();
        try
        {
            folders.Items.Clear();
            folders.Items.AddRange(items);
            if (selected != null)
            {
                var comparison = BackupFtp.IsAddress(selected) ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
                int index = Array.FindIndex(items, item => string.Equals(item.Path, selected, comparison));
                if (index >= 0) folders.SetSelected(index, true);
            }
        }
        finally { folders.EndUpdate(); }
        UpdateChoices();
    }

    private string BrowseHint()
    {
        if (folders.Items.Count == 0) return Locale.Text("Nessun elemento da mostrare.");
        return destination ? Locale.Text("Seleziona una cartella nell’elenco oppure usa quella aperta.") :
            Locale.Text("Doppio clic per aprire. Usa Ctrl o Maiusc per selezionare più elementi.");
    }

    private static string MatchCount(int count)
    {
        return string.Format(Locale.Text("Risultati: {0}."), count);
    }

    private async Task SearchAsync()
    {
        if (!deepSearch.Enabled) return;
        string root = current, name = filter.Text.Trim();
        using (var pending = new CancellationTokenSource())
        {
            search = pending;
            UpdateChoices();
            Status.Text = Locale.Text("Ricerca in corso nelle sottocartelle…");
            Activity.SetActive(true);
            try
            {
                var token = pending.Token;
                var work = Task.Run(() => SearchBelow(root, name, destination, token));
                if (await Task.WhenAny(work, Task.Delay(TimeSpan.FromSeconds(12), token)) != work)
                {
                    if (search == pending)
                    {
                        pending.Cancel();
                        Status.Text = Locale.Text("La ricerca tarda a rispondere. Apri una sottocartella e cerca lì.");
                    }
                    return;
                }
                var found = await work;
                if (IsDisposed || search != pending || !ListingIsCurrent()) return;
                ShowEntries(found.Item1);
                Status.Text = MatchCount(found.Item1.Length) + (found.Item2 ?
                    Locale.Text(" Ricerca parziale. Apri una sottocartella per restringerla.") : "");
            }
            catch (Exception ex) { if (!IsDisposed && search == pending) Status.Text = ex.Message; }
            finally
            {
                if (!IsDisposed && search == pending)
                {
                    search = null;
                    Activity.SetActive(false);
                    UpdateChoices();
                }
            }
        }
    }

    private static Tuple<Folder[], bool> SearchBelow(string root, string name, bool foldersOnly, CancellationToken token)
    {
        var pending = new Queue<string>();
        var found = new List<Folder>();
        var elapsed = Stopwatch.StartNew();
        int directories = 0, scanned = 0;
        bool partial = false;
        pending.Enqueue(root);
        while (pending.Count > 0)
        {
            if (token.IsCancellationRequested || elapsed.Elapsed.TotalSeconds >= 8 || ++directories > 2000)
                return Tuple.Create(found.ToArray(), true);
            string path = pending.Dequeue();
            try
            {
                foreach (var entry in new DirectoryInfo(BackupEngine.SafeDirectory(path)).EnumerateFileSystemInfos())
                {
                    if (token.IsCancellationRequested || elapsed.Elapsed.TotalSeconds >= 8 || ++scanned > 100000)
                        return Tuple.Create(found.ToArray(), true);
                    if (IsUnsuitable(entry)) continue;
                    bool isFile = entry is FileInfo;
                    if (!isFile) pending.Enqueue(entry.FullName);
                    if ((!foldersOnly || !isFile) && entry.Name.IndexOf(name, StringComparison.CurrentCultureIgnoreCase) >= 0)
                    {
                        found.Add(new Folder(entry.Name, entry.FullName, isFile, entry.FullName));
                        if (found.Count >= 250) return Tuple.Create(found.ToArray(), true);
                    }
                }
            }
            catch (IOException) { partial = true; }
            catch (UnauthorizedAccessException) { partial = true; }
        }
        return Tuple.Create(found.ToArray(), partial);
    }

    private Listing Browse(string path, string user, string secret)
    {
        if (path.Length == 0)
        {
            var local = new List<Folder>();
            foreach (var special in new[] { Environment.SpecialFolder.DesktopDirectory, Environment.SpecialFolder.MyDocuments })
            {
                string folder = Environment.GetFolderPath(special);
                if (folder.Length != 0)
                    local.Add(new Folder(special == Environment.SpecialFolder.DesktopDirectory ? "Desktop" : Locale.Text("Documenti"), folder));
            }
            string downloads = JunkCleanup.DownloadsPath();
            if (!string.IsNullOrEmpty(downloads)) local.Add(new Folder(Locale.Text("Download"), downloads));
            var mapped = MappedShares();
            local.AddRange(DriveInfo.GetDrives().Where(d => !mapped.ContainsKey(d.Name)).Select(d => new Folder(d.Name, d.Name)));
            local.AddRange(mapped.Select(pair => new Folder(pair.Key.TrimEnd('\\') + " · " + pair.Value, pair.Value)));
            return new Listing("", null, local.ToArray());
        }
        if (IsHost(path))
        {
            path = path.TrimEnd('\\');
            return new Listing(path, null, Shares(path).Select(s => new Folder(s, path + "\\" + s)).ToArray());
        }
        if (BackupFtp.IsAddress(path))
        {
            if (destination) throw new IOException(Locale.Text("Scegli come destinazione una cartella locale o una condivisione SMB."));
            Uri url = BackupFtp.Parse(path);
            Uri file = url.AbsolutePath != "/" && !path.EndsWith("/", StringComparison.Ordinal)
                ? BackupFtp.ParseFile(path) : null;
            string key = BackupFtp.BrowserCredential(file ?? url, originalFtp, user, secret);
            if (file != null)
            {
                Uri parent = new Uri(file, ".");
                Folder[] items;
                try { items = FtpItems(parent, key); }
                catch (IOException) { return new Listing(url.AbsoluteUri, key, FtpItems(url, key)); }
                if (items.Any(item => item.IsFile && item.Path == file.AbsoluteUri))
                    return new Listing(parent.AbsoluteUri, key, items, file.AbsoluteUri);
            }
            return new Listing(url.AbsoluteUri, key, FtpItems(url, key));
        }
        if (path.Length >= 2 && path[1] == ':' && (path.Length == 2 || path[2] == '\\'))
        {
            string remote;
            if (MappedShares().TryGetValue(path.Substring(0, 2) + "\\", out remote))
                path = remote.TrimEnd('\\') + "\\" + (path.Length > 3 ? path.Substring(3) : "");
        }
        path = BackupEngine.NormalizeLocation(path);
        string filePath = null;
        if (!destination && (File.GetAttributes(path) & FileAttributes.Directory) == 0)
        {
            filePath = path;
            path = Path.GetDirectoryName(path);
        }
        path = BackupEngine.SafeDirectory(path);
        var directory = new DirectoryInfo(path);
        var children = destination ? directory.EnumerateDirectories().Cast<FileSystemInfo>() : directory.EnumerateFileSystemInfos();
        return new Listing(path, null, children
            .Where(f => !IsUnsuitable(f))
            .OrderBy(f => f is FileInfo).ThenBy(f => f.Name, StringComparer.OrdinalIgnoreCase)
            .Select(f => new Folder(f.Name, f.FullName, f is FileInfo)).ToArray(), filePath);
    }

    private static bool IsUnsuitable(FileSystemInfo item)
    {
        return (item.Attributes & (FileAttributes.ReparsePoint | FileAttributes.System | FileAttributes.Offline)) != 0;
    }

    private static Dictionary<string, string> MappedShares()
    {
        var mappings = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        using (var network = Registry.CurrentUser.OpenSubKey("Network"))
        {
            if (network == null) return mappings;
            foreach (string letter in network.GetSubKeyNames())
            {
                if (letter.Length != 1 || !char.IsLetter(letter[0])) continue;
                using (var drive = network.OpenSubKey(letter))
                {
                    string remote = drive == null ? null : drive.GetValue("RemotePath") as string;
                    if (!string.IsNullOrEmpty(remote) && remote.StartsWith(@"\\", StringComparison.Ordinal))
                        mappings[letter + @":\"] = remote;
                }
            }
        }
        return mappings;
    }

    private static Folder[] FtpItems(Uri path, string key)
    {
        return BackupFtp.Browse(path, key).OrderBy(entry => !entry.Directory).ThenBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase)
            .Select(entry => new Folder(entry.Name,
                new Uri(path, Uri.EscapeDataString(entry.Name) + (entry.Directory ? "/" : "")).AbsoluteUri,
                !entry.Directory)).ToArray();
    }

    private static bool IsHost(string path)
    {
        return path.StartsWith(@"\\", StringComparison.Ordinal) && path.Length > 2 &&
            path.TrimEnd('\\').Substring(2).IndexOfAny(new[] { '\\', '/', '?', ':', '*', '"', '|' }) == -1;
    }

    private static string ParentLocation(string path)
    {
        if (string.IsNullOrEmpty(path) || IsHost(path)) return "";
        if (BackupFtp.IsAddress(path))
        {
            var uri = BackupFtp.Parse(path);
            return uri.AbsolutePath == "/" ? "" : new Uri(uri, "../").AbsoluteUri;
        }
        if (path.StartsWith(@"\\", StringComparison.Ordinal)) return path.Substring(0, path.LastIndexOf('\\'));
        var parent = Directory.GetParent(path);
        return parent == null ? "" : parent.FullName;
    }

    private static IEnumerable<string> Shares(string server)
    {
        IntPtr buffer;
        uint read, total;
        uint resume = 0;
        int error = NetShareEnum(server, 1, out buffer, uint.MaxValue, out read, out total, ref resume);
        try
        {
            if (error != 0) throw new IOException(Locale.Text("Impossibile leggere le condivisioni SMB (codice ") + error + Locale.Text("). Puoi indicare il percorso completo."));
            int size = Marshal.SizeOf(typeof(ShareInfo));
            for (int i = 0; i < read; i++)
            {
                var share = (ShareInfo)Marshal.PtrToStructure(IntPtr.Add(buffer, i * size), typeof(ShareInfo));
                if (share.Type == 0) yield return share.Name;
            }
        }
        finally { if (buffer != IntPtr.Zero) NetApiBufferFree(buffer); }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShareInfo { internal string Name; internal uint Type; internal string Remark; }
    [DllImport("Netapi32.dll", CharSet = CharSet.Unicode)]
    private static extern int NetShareEnum(string server, uint level, out IntPtr buffer, uint maximum,
        out uint read, out uint total, ref uint resume);
    [DllImport("Netapi32.dll")]
    private static extern int NetApiBufferFree(IntPtr buffer);

    private sealed class Folder
    {
        internal readonly string Name, Path;
        private readonly string displayPath;
        internal readonly bool IsFile;
        internal Folder(string name, string path, bool isFile = false, string displayPath = null)
        { Name = name; Path = path; IsFile = isFile; this.displayPath = displayPath; }
        public string DisplayName { get { return (IsFile ? "File   " : Locale.Text("Cartella   ")) + (displayPath ?? Name); } }
        public override string ToString() { return Name; }
    }

    private sealed class Listing
    {
        internal readonly string Path, Credential;
        internal readonly Folder[] Folders;
        internal readonly string SelectedPath;
        internal Listing(string path, string credential, Folder[] folders, string selectedPath = null)
        { Path = path; Credential = credential; Folders = folders; SelectedPath = selectedPath; }
    }
}
