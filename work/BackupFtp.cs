// SPDX-License-Identifier: MPL-2.0

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32;

internal static class BackupFtp
{
    private const string Credentials = @"Software\InfoAzi\Cleaner\Backup\Credenziali FTP";

    internal static bool IsAddress(string value)
    {
        return value.StartsWith("ftp://", StringComparison.OrdinalIgnoreCase) ||
            value.StartsWith("ftps://", StringComparison.OrdinalIgnoreCase);
    }

    internal static Uri Parse(string value)
    {
        Uri uri;
        if (!IsAddress(value) || !Uri.TryCreate(value, UriKind.Absolute, out uri) ||
            uri.Host.Length == 0 || !string.IsNullOrEmpty(uri.UserInfo) || !string.IsNullOrEmpty(uri.Query) ||
            !string.IsNullOrEmpty(uri.Fragment) || value.IndexOf('\r') >= 0 || value.IndexOf('\n') >= 0)
            throw new IOException(Locale.Text("Usa un indirizzo come ftps://server/cartella, con le credenziali nei campi dedicati."));
        return new Uri(uri.AbsoluteUri.TrimEnd('/') + "/");
    }

    internal static Uri ParseFile(string value)
    {
        var path = Parse(value);
        if (path.AbsolutePath == "/") throw new IOException(Locale.Text("Indica un file sul server FTP."));
        return new Uri(path.AbsoluteUri.TrimEnd('/'));
    }

    internal static void SaveCredentials(Uri source, string login, string password)
    {
        if (login.Length == 0 && password.Length == 0) return;
        SaveCredential(source, FormatCredential(source, login, password));
    }

    private static string FormatCredential(Uri source, string login, string password)
    {
        if (source.Scheme != "ftps" || login.Length == 0 ||
            login.IndexOfAny(new[] { ':', '\r', '\n', '\0' }) >= 0 ||
            password.IndexOfAny(new[] { '\r', '\n', '\0' }) >= 0)
            throw new IOException(Locale.Text("Le credenziali richiedono FTPS e un nome utente valido."));
        return login + ":" + password;
    }

    internal static void SaveCredential(Uri source, string credential)
    {
        if (source.Scheme != "ftps" || credential == null) return;
        using (var key = Registry.CurrentUser.CreateSubKey(Credentials))
        {
            byte[] secret = Encoding.UTF8.GetBytes(credential);
            try { key.SetValue(source.AbsoluteUri, ProtectedData.Protect(secret, null, DataProtectionScope.CurrentUser)); }
            finally { Array.Clear(secret, 0, secret.Length); }
        }
    }

    private static string StoredCredential(Uri source)
    {
        if (source == null || source.Scheme != "ftps") return null;
        using (var key = Registry.CurrentUser.OpenSubKey(Credentials))
        {
            byte[] encrypted = key == null ? null : key.GetValue(source.AbsoluteUri) as byte[];
            if (encrypted == null) return null;
            byte[] secret = ProtectedData.Unprotect(encrypted, null, DataProtectionScope.CurrentUser);
            try { return Encoding.UTF8.GetString(secret); }
            finally { Array.Clear(secret, 0, secret.Length); }
        }
    }

    internal static string BrowserCredential(Uri path, Uri previous, string login, string password)
    {
        if (login.Length != 0 || password.Length != 0) return FormatCredential(path, login, password);
        if (previous != null && string.Equals(path.GetLeftPart(UriPartial.Authority),
            previous.GetLeftPart(UriPartial.Authority), StringComparison.OrdinalIgnoreCase))
            return StoredCredential(path) ?? StoredCredential(previous);
        return StoredCredential(path);
    }

    private static void Transfer(Uri address, string credential, bool listing, Stream target, long limit)
    {
        var actualUrl = new UriBuilder(address) { Scheme = "ftp", Port = address.IsDefaultPort ? 21 : address.Port };
        string curl = Path.Combine(Environment.SystemDirectory, "curl.exe");
        if (!File.Exists(curl)) throw new IOException(Locale.Text("FTP richiede curl incluso in Windows."));
        var options = new ProcessStartInfo(curl,
            "--disable --config - --silent --show-error --globoff --ftp-skip-pasv-ip --connect-timeout 10 " +
            (listing ? "--max-time 60 --request MLSD " : "--speed-time 40 --speed-limit 1 ") +
            (address.Scheme == "ftps" ? "--ssl-reqd " : "") + "\"" + actualUrl.Uri.AbsoluteUri + "\"")
        {
            CreateNoWindow = true, UseShellExecute = false,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        using (var process = Process.Start(options))
        {
            var error = process.StandardError.ReadToEndAsync();
            try
            {
                using (var input = process.StandardInput)
                    input.WriteLine("user = \"" + (credential ?? "anonymous:backup@infoazi.net")
                        .Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"");
                using (var output = process.StandardOutput.BaseStream)
                {
                    byte[] buffer = new byte[65536];
                    int count;
                    long transferred = 0;
                    while ((count = output.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        transferred += count;
                        if (transferred > limit) throw new IOException(Locale.Text("Il server FTP ha restituito più dati del previsto."));
                        target.Write(buffer, 0, count);
                    }
                }
                process.WaitForExit();
                if (process.ExitCode != 0) throw new IOException(Locale.Text("Accesso FTP non riuscito (curl ") + process.ExitCode + ").");
                error.GetAwaiter().GetResult();
            }
            finally { if (!process.HasExited) process.Kill(); }
        }
    }

    internal sealed class Entry
    {
        internal string Name;
        internal bool Directory;
        internal long Size;
        internal DateTime Modified;
    }

    internal static Entry[] Browse(Uri source, string credential)
    {
        using (var listing = new MemoryStream())
        {
            Transfer(source, credential, true, listing, 8 * 1024 * 1024);
            listing.Position = 0;
            var entries = new List<Entry>();
            using (var reader = new StreamReader(listing, new UTF8Encoding(false, true)))
            {
                string line;
                while ((line = reader.ReadLine()) != null)
                {
                    Entry entry = ParseEntry(line);
                    if (entry != null) entries.Add(entry);
                }
            }
            return entries.ToArray();
        }
    }

    internal static BackupEngine.CopyResult CopyFile(Uri source, string target, Action verifyDrive, BackupHistory.Capture history = null)
    {
        string credential = StoredCredential(source);
        string name = Uri.UnescapeDataString(source.Segments.Last());
        var entry = Browse(new Uri(source, "."), credential).FirstOrDefault(item => !item.Directory && item.Name == name);
        if (entry == null) throw new IOException(Locale.Text("Il file FTP non è più disponibile."));
        var result = new BackupEngine.CopyResult();
        Download(source, entry, credential, target, history == null ? BackupEngine.TimestampTolerance(target) : TimeSpan.Zero,
            verifyDrive, result, history);
        return result;
    }

    internal static Entry ParseEntry(string line)
    {
        int blank = line.IndexOf(' ');
        if (blank < 0) return null;
        var facts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string fact in line.Substring(0, blank).Split(';'))
        {
            int equals = fact.IndexOf('=');
            if (equals > 0) facts[fact.Substring(0, equals)] = fact.Substring(equals + 1);
        }
        string type;
        if (!facts.TryGetValue("type", out type) || (type != "dir" && type != "file")) return null;
        string name = line.Substring(blank + 1);
        if (name.Length == 0 || name.Length > 220 || name.EndsWith(".") || name.EndsWith(" ") ||
            name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            System.Text.RegularExpressions.Regex.IsMatch(name, @"\A(?:CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(?:\.|\z)",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            return null;
        if (type == "dir") return new Entry { Name = name, Directory = true };
        string size, modify;
        long length;
        DateTime updated;
        if (!facts.TryGetValue("size", out size) || !long.TryParse(size, NumberStyles.None, CultureInfo.InvariantCulture, out length) ||
            !facts.TryGetValue("modify", out modify) || !DateTime.TryParseExact(modify.Split('.')[0], "yyyyMMddHHmmss",
                CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out updated))
            return null;
        return new Entry { Name = name, Size = length, Modified = updated };
    }

    internal static BackupEngine.CopyResult Copy(Uri source, string target, Action verifyDrive, BackupHistory.Capture history = null)
    {
        string credential = StoredCredential(source);
        var result = new BackupEngine.CopyResult();
        var tolerance = history == null ? BackupEngine.TimestampTolerance(target) : TimeSpan.Zero;
        var directories = new Stack<Tuple<Uri, string, int>>();
        directories.Push(Tuple.Create(source, target, 0));
        while (directories.Count > 0)
        {
            var current = directories.Pop();
            verifyDrive();
            string local = history == null ? BackupEngine.SafeDirectory(current.Item2) : current.Item2;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using (var listing = new MemoryStream())
            {
                Transfer(current.Item1, credential, true, listing, 8 * 1024 * 1024);
                listing.Position = 0;
                using (var reader = new StreamReader(listing, new UTF8Encoding(false, true)))
                {
                    string line;
                    while ((line = reader.ReadLine()) != null)
                    {
                        verifyDrive();
                        Entry entry = ParseEntry(line);
                        if (entry == null || !seen.Add(entry.Name))
                        {
                            if (!line.StartsWith("type=cdir;", StringComparison.OrdinalIgnoreCase) &&
                                !line.StartsWith("type=pdir;", StringComparison.OrdinalIgnoreCase)) result.Skipped++;
                            continue;
                        }
                        var child = new Uri(current.Item1.AbsoluteUri + Uri.EscapeDataString(entry.Name) + (entry.Directory ? "/" : ""));
                        if (entry.Directory)
                        {
                            if (current.Item3 >= 50) result.Skipped++;
                            else directories.Push(Tuple.Create(child, BackupEngine.TargetFolder(local, entry.Name, history), current.Item3 + 1));
                            continue;
                        }
                        try { Download(child, entry, credential, local, tolerance, verifyDrive, result, history); }
                        catch (IOException) { result.Skipped++; }
                        catch (UnauthorizedAccessException) { result.Skipped++; }
                    }
                }
            }
        }
        return result;
    }

    private static void Download(Uri source, Entry entry, string credential, string local, TimeSpan tolerance,
        Action verifyDrive, BackupEngine.CopyResult result, BackupHistory.Capture history)
    {
        if (history != null)
        {
            history.Store(local, entry.Name, entry.Size, entry.Modified, result,
                output => Transfer(source, credential, false, output, entry.Size));
            return;
        }
        verifyDrive();
        string destination = Path.Combine(BackupEngine.SafeDirectory(local), entry.Name);
        if (BackupEngine.Matches(destination, entry.Size, entry.Modified, tolerance))
        {
            result.Unchanged++;
            return;
        }
        string partial = Path.Combine(local, ".incompleto-" + Guid.NewGuid().ToString("N"));
        try
        {
            using (var output = new FileStream(partial, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                if (!TempCleanup.IsSamePath(output.SafeFileHandle, partial))
                    throw new IOException(Locale.Text("Destinazione FTP reindirizzata."));
                Transfer(source, credential, false, output, entry.Size);
                if (output.Length != entry.Size) throw new IOException(Locale.Text("File FTP incompleto."));
                output.Flush(true);
            }
            verifyDrive();
            BackupEngine.PublishCopy(partial, destination, entry.Modified);
            result.Files++;
        }
        finally { BackupEngine.RemovePartial(partial, verifyDrive); }
    }
}
