// SPDX-License-Identifier: MPL-2.0

using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Forms;

internal static class WinGetUpdates
{
    private const int NeedMoreSpace = 122;
    private const string AppInstallerFamily = "Microsoft.DesktopAppInstaller_8wekyb3d8bbwe";
    private static readonly object Gate = new object();
    private static Session current;
    internal const string UpgradeArguments = "upgrade --all --include-unknown --accept-source-agreements --accept-package-agreements --disable-interactivity --silent";
    internal const string UpgradeDescription = "Aggiorna le app riconosciute da WinGet, anche se la versione installata è sconosciuta. Accetta in automatico le condizioni delle sorgenti e dei pacchetti.";

    internal static void Describe(Button button)
    {
        button.AccessibleDescription = Locale.Text(UpgradeDescription);
        var tip = new ToolTip();
        tip.SetToolTip(button, Locale.Text(UpgradeDescription));
        button.Disposed += (sender, args) => tip.Dispose();
    }

    internal static Session Start()
    {
        lock (Gate)
        {
            if (current == null || current.Completion.IsCompleted)
            {
                var session = new Session();
                session.Completion = Task.Run(() => RunProcessAsync(session));
                current = session;
            }
            return current;
        }
    }

    internal sealed class Session
    {
        private static readonly Regex EscapeCodes = new Regex(@"\x1b\[[0-?]*[ -/]*[@-~]");
        private readonly object gate = new object();
        private readonly StringBuilder history = new StringBuilder();
        private readonly Stopwatch clock = Stopwatch.StartNew();
        private string progress = "";
        private int progressPercentage = -1;
        internal Task<string> Completion { get; set; }
        internal TimeSpan Elapsed { get { return clock.Elapsed; } }
        internal int ProgressPercentage { get { lock (gate) return progressPercentage; } }

        internal string Snapshot()
        {
            lock (gate) return history.ToString() + progress;
        }

        internal void Update(string value, bool transient)
        {
            string line = EscapeCodes.Replace(value, "").Trim();
            if (line.Length == 0 || (line.Length == 1 && "-|/\\".IndexOf(line[0]) >= 0)) return;
            lock (gate)
            {
                if (transient)
                {
                    progress = line;
                    progressPercentage = OperationProgressBar.ReadPercentage(line);
                    return;
                }
                progress = "";
                progressPercentage = -1;
                history.AppendLine(line);
                if (history.Length > 30000)
                    history.Remove(0, history.Length - 24000);
            }
        }
    }

    private static async Task<string> RunProcessAsync(Session session)
    {
        try
        {
            string executable = FindExecutable();
            if (executable == null)
                return Locale.Text("WinGet non è disponibile. Serve App Installer di Microsoft.");
            var start = new ProcessStartInfo(executable, UpgradeArguments)
            {
                UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetDirectoryName(executable),
                RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
            };
            return await ReadProcessAsync(start, session).ConfigureAwait(false);
        }
        catch (Win32Exception error) { return error.Message; }
        catch (IOException error) { return error.Message; }
    }

    internal static async Task<string> ReadProcessAsync(ProcessStartInfo start, Session session)
    {
        using (var process = Process.Start(start))
        {
            if (process == null) return Locale.Text("WinGet non si è avviato.");
            await Task.WhenAll(ReadOutputAsync(process.StandardOutput, session),
                ReadOutputAsync(process.StandardError, session)).ConfigureAwait(false);
            process.WaitForExit();
            return process.ExitCode == 0 ? Locale.Text("WinGet ha concluso il controllo e gli aggiornamenti disponibili.")
                : Locale.Text("WinGet ha terminato con codice 0x") + unchecked((uint)process.ExitCode).ToString("X8") +
                    Locale.Text(". Consulta il resoconto per i dettagli.");
        }
    }

    private static async Task ReadOutputAsync(TextReader reader, Session session)
    {
        var buffer = new char[1024];
        var line = new StringBuilder();
        string beforeReturn = null;
        int read;
        while ((read = await reader.ReadAsync(buffer, 0, buffer.Length).ConfigureAwait(false)) > 0)
        {
            for (int i = 0; i < read; i++)
            {
                char value = buffer[i];
                if (value == '\r')
                {
                    beforeReturn = line.ToString();
                    session.Update(beforeReturn, true);
                    line.Clear();
                }
                else if (value == '\n')
                {
                    session.Update(beforeReturn ?? line.ToString(), false);
                    line.Clear();
                    beforeReturn = null;
                }
                else
                {
                    beforeReturn = null;
                    line.Append(value);
                }
            }
            if (line.Length != 0) session.Update(line.ToString(), true);
        }
        if (line.Length != 0) session.Update(line.ToString(), false);
        else if (beforeReturn != null) session.Update(beforeReturn, false);
    }

    internal static string FindExecutable()
    {
        uint count = 0, chars = 0;
        if (GetPackagesByPackageFamily(AppInstallerFamily, ref count, IntPtr.Zero, ref chars, IntPtr.Zero) != NeedMoreSpace ||
            count == 0 || chars == 0)
            return null;

        IntPtr names = Marshal.AllocHGlobal(checked((int)count * IntPtr.Size));
        IntPtr strings = IntPtr.Zero;
        try
        {
            strings = Marshal.AllocHGlobal(checked((int)chars * sizeof(char)));
            if (GetPackagesByPackageFamily(AppInstallerFamily, ref count, names, ref chars, strings) != 0)
                return null;

            Version bestVersion = null;
            string bestPath = null;
            for (int i = 0; i < count; i++)
            {
                string name = Marshal.PtrToStringUni(Marshal.ReadIntPtr(names, i * IntPtr.Size));
                string[] fields = name.Split('_');
                Version version;
                if (fields.Length < 2 || !Version.TryParse(fields[1], out version) ||
                    (bestVersion != null && version.CompareTo(bestVersion) <= 0))
                    continue;

                uint length = 0;
                if (GetPackagePathByFullName(name, ref length, null) != NeedMoreSpace || length == 0)
                    continue;
                var packagePath = new StringBuilder((int)length);
                if (GetPackagePathByFullName(name, ref length, packagePath) != 0)
                    continue;

                var package = new DirectoryInfo(packagePath.ToString());
                if (package.Parent == null || !package.Parent.Name.Equals("WindowsApps", StringComparison.OrdinalIgnoreCase))
                    continue;
                string candidate = Path.Combine(package.FullName, "winget.exe");
                if (!File.Exists(candidate)) continue;
                bestPath = candidate;
                bestVersion = version;
            }
            return bestPath;
        }
        finally
        {
            Marshal.FreeHGlobal(strings);
            Marshal.FreeHGlobal(names);
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int GetPackagesByPackageFamily(string family, ref uint count, IntPtr names, ref uint length, IntPtr strings);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int GetPackagePathByFullName(string packageFullName, ref uint pathLength, StringBuilder path);
}
