// SPDX-License-Identifier: MPL-2.0

using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

internal static class InfoAziUpdater
{
    private const string Origin = "https://www.infoazi.net/";
    internal const string Feed = Origin + "downloads/infoazi-pc-update.txt";
    private const string InstallerPrefix = "infoazi-ottimizza-pc-e-backup-setup-";
    private const string HelperPrefix = "InfoAzi-applica-aggiornamento-";
    private const string PackagePrefix = "InfoAzi-aggiornamento-";
    private const string SuiteFile = "InfoAzi Cleaner.exe";
    private const string UpdateMutex = @"Global\InfoAziCleanerUpdate";
    private const int MaximumPackage = 32 * 1024 * 1024;

    internal sealed class Release
    {
        internal Version Version;
        internal long Size;
        internal string Digest, LicenseDigest;
        internal byte[] SignedManifest;
        internal string Url { get { return Origin + "downloads/" + InstallerPrefix + Version.ToString(3) + ".msi"; } }
    }

    internal static bool TryUpgrade()
    {
        string folder = null;
        try
        {
            folder = InstalledFolder();
            if (folder == null) return false;
            using (var gate = new Mutex(false, UpdateMutex))
            {
                bool locked;
                try { locked = gate.WaitOne(0); }
                catch (AbandonedMutexException) { locked = true; }
                if (!locked) return true;
                try { return CheckAndInstall(folder); }
                finally { gate.ReleaseMutex(); }
            }
        }
        catch (Exception ex)
        {
            LogUpdate(folder, ex.Message);
            return false;
        }
    }

    private static string InstalledFolder()
    {
        string folder = Path.GetFullPath(AppDomain.CurrentDomain.BaseDirectory).TrimEnd(Path.DirectorySeparatorChar);
        string installed = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "InfoAzi", "Cleaner");
        return folder.Equals(installed, StringComparison.OrdinalIgnoreCase) &&
            TempCleanup.SafeRoot(folder).Equals(installed, StringComparison.OrdinalIgnoreCase) ? folder : null;
    }

    private static bool CheckAndInstall(string folder)
    {
        Version running = Assembly.GetExecutingAssembly().GetName().Version;
        foreach (string old in Directory.GetFiles(folder, PackagePrefix + "*.msi"))
        {
            Match match = Regex.Match(Path.GetFileName(old), @"^InfoAzi-aggiornamento-(\d+\.\d+\.\d+)-[a-f0-9]{32}\.msi$");
            Version oldVersion;
            if (match.Success && Version.TryParse(match.Groups[1].Value, out oldVersion) &&
                DateTime.UtcNow - File.GetLastWriteTimeUtc(old) > TimeSpan.FromHours(1))
                TryDelete(old);
        }
        foreach (string old in Directory.GetFiles(folder, HelperPrefix + "*.exe"))
        {
            if (Regex.IsMatch(Path.GetFileName(old), @"\AInfoAzi-applica-aggiornamento-[a-f0-9]{32}\.exe\z") &&
                DateTime.UtcNow - File.GetLastWriteTimeUtc(old) > TimeSpan.FromHours(1))
                TryDelete(old);
        }
        Release release;
        using (var deadline = new CancellationTokenSource(3000))
            release = ReadFeed(deadline.Token);
        if (release.Version <= running) return false;
        if (!LicenseMatches(release))
        {
            LogUpdate(folder, "Update deferred: the package requires acceptance of revised terms.");
            return false;
        }
        string id = Guid.NewGuid().ToString("N");
        string package = PackagePath(folder, id, release);
        string helper = Path.Combine(folder, HelperPrefix + id + ".exe");
        bool launched = false;
        try
        {
            using (var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(2)))
                Download(release, package, deadline.Token, null);
            File.Copy(Assembly.GetExecutingAssembly().Location, helper);
            using (var parent = Process.GetCurrentProcess())
            using (var process = Process.Start(new ProcessStartInfo(helper, "--apply-infoazi-update " + id + " " +
                parent.Id.ToString(CultureInfo.InvariantCulture) + " " + Convert.ToBase64String(release.SignedManifest))
            { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = folder }))
                launched = process != null;
            return launched;
        }
        finally
        {
            if (!launched) { TryDelete(package); TryDelete(helper); }
        }
    }

    private static string PackagePath(string folder, string id, Release release)
    {
        return Path.Combine(folder, PackagePrefix + release.Version.ToString(3) + "-" + id + ".msi");
    }

    private static bool LicenseMatches(Release release)
    {
        using (Stream terms = Assembly.GetExecutingAssembly().GetManifestResourceStream("InfoAzi.Terms.rtf"))
        using (var sha = SHA256.Create())
            return terms != null && Hex(sha.ComputeHash(terms)) == release.LicenseDigest;
    }

    internal static void ApplyFromHelper(string[] args)
    {
        string folder = null;
        string package = null;
        try
        {
            folder = InstalledFolder();
            int parent;
            if (folder == null || args.Length != 4 || !Regex.IsMatch(args[1], @"\A[a-f0-9]{32}\z") ||
                !string.Equals(Path.GetFileName(Assembly.GetExecutingAssembly().Location), HelperPrefix + args[1] + ".exe", StringComparison.OrdinalIgnoreCase) ||
                !int.TryParse(args[2], NumberStyles.None, CultureInfo.InvariantCulture, out parent) || parent < 1 ||
                args[3].Length > 5600 || !AdminStartup.CanRun(showError: false)) return;
            Release release = ParseFeed(Convert.FromBase64String(args[3]));
            Version previous = Assembly.GetExecutingAssembly().GetName().Version;
            if (release.Version <= previous || !LicenseMatches(release)) return;
            package = PackagePath(folder, args[1], release);
            string application = Path.Combine(folder, SuiteFile);
            using (var gate = new Mutex(false, UpdateMutex))
            {
                bool entered;
                try { entered = gate.WaitOne(TimeSpan.FromSeconds(20)); }
                catch (AbandonedMutexException) { entered = true; }
                if (!entered) throw new TimeoutException(Locale.Text("Un altro aggiornamento InfoAzi è in corso."));
                try
                {
                    WaitForPreviousProcess(parent);
                    using (var input = File.OpenRead(package)) VerifyPackage(input, package, release);
                    int result = InstallPackage(package);
                    Version installed = ReadInstalledVersion(application);
                    LogUpdate(folder, string.Format(CultureInfo.InvariantCulture,
                        "Update {0} → {1}. Windows Installer exit code {2}. Installed version: {3}.",
                        previous.ToString(3), release.Version, result, installed));
                }
                finally { gate.ReleaseMutex(); }
            }
        }
        catch (Exception error)
        {
            LogUpdate(folder, error.Message);
        }
        finally { if (package != null) TryDelete(package); }
    }

    private static void WaitForPreviousProcess(int id)
    {
        try
        {
            using (var process = Process.GetProcessById(id))
                if (!process.WaitForExit(15000))
                    throw new TimeoutException(Locale.Text("Chiudi la vecchia finestra di InfoAzi e riapri il programma per riprovare."));
        }
        catch (ArgumentException) { }
    }

    internal static ProcessStartInfo QuietInstaller(string package)
    {
        return new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "msiexec.exe"),
            "/i \"" + package + "\" /quiet /norestart ACCEPTLICENSE=1 INFOAZIBACKGROUNDUPDATE=1")
        { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Environment.SystemDirectory };
    }

    private static int InstallPackage(string package)
    {
        using (var installer = Process.Start(QuietInstaller(package)))
        {
            if (installer == null) throw new IOException(Locale.Text("Windows Installer non si è avviato."));
            installer.WaitForExit();
            return installer.ExitCode;
        }
    }

    private static Version ReadInstalledVersion(string application)
    {
        if (!File.Exists(application)) return null;
        var info = FileVersionInfo.GetVersionInfo(application);
        return new Version(info.FileMajorPart, info.FileMinorPart, info.FileBuildPart);
    }

    private static void LogUpdate(string folder, string message)
    {
        if (folder == null) return;
        try
        {
            File.AppendAllText(Path.Combine(folder, "ServiceDesk-Update.log"),
                DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture) + " " + message + Environment.NewLine);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    internal static Release ReadFeed(CancellationToken token)
    {
        using (var data = new MemoryStream())
        {
            ReadResponse(Feed, data, 4096, token, null);
            return ParseFeed(data.ToArray());
        }
    }

    internal static Release ParseFeed(byte[] bytes)
    {
        if (bytes.Length > 4096) throw new InvalidDataException(Locale.Text("Manifesto troppo lungo."));
        string[] envelope = Encoding.ASCII.GetString(bytes).Trim().Split('\n');
        if (envelope.Length != 2) throw new InvalidDataException(Locale.Text("Manifesto non valido."));
        byte[] payload = Convert.FromBase64String(envelope[0]);
        byte[] signature = Convert.FromBase64String(envelope[1]);
        using (var rsa = new RSACryptoServiceProvider(new CspParameters(24)) { PersistKeyInCsp = false })
        using (var key = new StreamReader(Assembly.GetExecutingAssembly().GetManifestResourceStream("InfoAzi.UpdateKey.xml")))
        {
            rsa.FromXmlString(key.ReadToEnd());
            if (!rsa.VerifyData(payload, CryptoConfig.MapNameToOID("SHA256"), signature))
                throw new InvalidDataException(Locale.Text("Firma dell’aggiornamento non valida."));
        }
        string[] fields = Encoding.ASCII.GetString(payload).Split('\n');
        Version version;
        long size;
        if (fields.Length != 5 || fields[0] != "InfoAzi Cleaner Update 1" ||
            !Regex.IsMatch(fields[1], @"\A[0-9]{1,3}\.[0-9]{1,3}\.[0-9]{1,5}\z") ||
            !Version.TryParse(fields[1], out version) ||
            !long.TryParse(fields[2], NumberStyles.None, CultureInfo.InvariantCulture, out size) ||
            size <= 0 || size > MaximumPackage ||
            !Regex.IsMatch(fields[3], @"\A[0-9a-f]{64}\z") || !Regex.IsMatch(fields[4], @"\A[0-9a-f]{64}\z"))
            throw new InvalidDataException(Locale.Text("Dati dell’aggiornamento non validi."));
        return new Release { Version = version, Size = size, Digest = fields[3], LicenseDigest = fields[4], SignedManifest = bytes };
    }

    private static void ReadResponse(string url, Stream output, long max, CancellationToken token, Action<int> progress)
    {
        token.ThrowIfCancellationRequested();
        ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
        var request = (HttpWebRequest)WebRequest.Create(url);
        request.AllowAutoRedirect = false;
        request.Timeout = 10000;
        request.ReadWriteTimeout = 10000;
        request.CachePolicy = new System.Net.Cache.RequestCachePolicy(System.Net.Cache.RequestCacheLevel.NoCacheNoStore);
        using (token.Register(request.Abort))
        using (var response = (HttpWebResponse)request.GetResponse())
        using (var input = response.GetResponseStream())
        {
            if (response.StatusCode != HttpStatusCode.OK || response.ContentLength > max)
                throw new InvalidDataException(Locale.Text("Risposta del server non valida."));
            byte[] buffer = new byte[65536];
            int count;
            while ((count = input.Read(buffer, 0, buffer.Length)) > 0)
            {
                token.ThrowIfCancellationRequested();
                if (output.Length + count > max) throw new InvalidDataException(Locale.Text("Download troppo grande."));
                output.Write(buffer, 0, count);
                if (progress != null) progress((int)(output.Length * 100 / max));
            }
            if (response.ContentLength >= 0 && output.Length != response.ContentLength)
                throw new EndOfStreamException(Locale.Text("La connessione è caduta prima del completamento del download."));
        }
    }

    internal static void RetryDownload(Stream output, Action transfer, CancellationToken token, Action<int> progress)
    {
        for (int attempt = 0; ; attempt++)
        {
            token.ThrowIfCancellationRequested();
            try { transfer(); return; }
            catch (Exception error)
            {
                token.ThrowIfCancellationRequested();
                if (attempt == 2 || !IsTransientDownloadError(error)) throw;
                output.SetLength(0);
                output.Position = 0;
                if (progress != null) progress(0);
                if (token.WaitHandle.WaitOne(600 * (attempt + 1))) token.ThrowIfCancellationRequested();
            }
        }
    }

    private static bool IsTransientDownloadError(Exception error)
    {
        if (IsSecurityBlock(error)) return false;
        var web = error as WebException;
        if (web != null)
        {
            if (web.Status == WebExceptionStatus.ProtocolError)
            {
                using (var response = web.Response as HttpWebResponse)
                {
                    int code = response == null ? 0 : (int)response.StatusCode;
                    return code == 408 || code == 502 || code == 503 || code == 504;
                }
            }
            return web.Status == WebExceptionStatus.Timeout || web.Status == WebExceptionStatus.ConnectFailure ||
                web.Status == WebExceptionStatus.NameResolutionFailure || web.Status == WebExceptionStatus.ConnectionClosed ||
                web.Status == WebExceptionStatus.KeepAliveFailure || web.Status == WebExceptionStatus.ReceiveFailure ||
                web.Status == WebExceptionStatus.SendFailure;
        }
        return error is EndOfStreamException || (error is IOException && error.InnerException is System.Net.Sockets.SocketException);
    }

    internal static bool IsSecurityBlock(Exception error)
    {
        for (var current = error; current != null; current = current.InnerException)
        {
            int code = current.HResult;
            if (code == unchecked((int)0x800700E1) || code == unchecked((int)0x800700E2)) return true;
        }
        return false;
    }

    internal static void Download(Release release, string package, CancellationToken token, Action<int> progress)
    {
        using (var output = new FileStream(package, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
        {
            if (!TempCleanup.IsSamePath(output.SafeFileHandle, package))
                throw new IOException(Locale.Text("Cartella dell’aggiornamento reindirizzata."));
            RetryDownload(output, () => ReadResponse(release.Url, output, release.Size, token, progress), token, progress);
            output.Flush(true);
            VerifyPackage(output, package, release);
        }
    }

    private static void VerifyPackage(FileStream input, string package, Release release)
    {
        using (var sha = SHA256.Create())
        {
            input.Position = 0;
            if (!TempCleanup.IsSamePath(input.SafeFileHandle, package) ||
                input.Length != release.Size || Hex(sha.ComputeHash(input)) != release.Digest)
                throw new InvalidDataException(Locale.Text("Il setup scaricato non corrisponde alla versione pubblicata."));
        }
    }

    private static string Hex(byte[] bytes)
    {
        return BitConverter.ToString(bytes).Replace("-", "").ToLowerInvariant();
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
