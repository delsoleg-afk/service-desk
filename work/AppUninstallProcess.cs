// SPDX-License-Identifier: MPL-2.0

using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

internal static class AppUninstallProcess
{
    internal const string WorkerArgument = "--app-uninstall";
    internal const int WorkerFailed = 0x2010;
    internal const int UserCancelled = 1223;

    internal static int RunInteractive(string executable, string arguments, bool elevateMsi, Action waiting)
    {
        string worker = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, BackupEngine.Worker);
        if (!File.Exists(worker)) throw new IOException(Locale.Text("Installa la suite per avviare la disinstallazione."));
        string payload = Convert.ToBase64String(Encoding.UTF8.GetBytes(executable + "\0" + arguments + "\0" +
            (elevateMsi ? "1" : "0")));
        if (payload.Length > 24000) throw new IOException(Locale.Text("Il comando di disinstallazione è troppo lungo."));

        dynamic service = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service", true));
        service.Connect();
        dynamic folder = service.GetFolder("\\");
        string name = "InfoAzi Uninstall " + Guid.NewGuid().ToString("N");
        string sid = BackupEngine.AccountId();
        dynamic definition = service.NewTask(0);
        definition.Principal.UserId = sid;
        definition.Principal.LogonType = 3;
        definition.Principal.RunLevel = 0;
        definition.Settings.DisallowStartIfOnBatteries = false;
        definition.Settings.StopIfGoingOnBatteries = false;
        definition.Settings.ExecutionTimeLimit = "PT0S";
        dynamic action = definition.Actions.Create(0);
        action.Path = worker;
        action.WorkingDirectory = Path.GetDirectoryName(worker);
        action.Arguments = WorkerArgument + " " + payload;
        dynamic task = folder.RegisterTaskDefinition(name, definition, 2, sid, null, 3, null);
        try
        {
            task.Run(null);
            var clock = Stopwatch.StartNew();
            long lastNotice = 0;
            while (true)
            {
                int state = (int)task.State;
                bool active = state == 2 || state == 4;
                if (!active && ((DateTime)task.LastRunTime).Year >= 2000) return (int)task.LastTaskResult;
                if (state != 4 && clock.Elapsed.TotalSeconds > 30)
                    throw new IOException(Locale.Text("Windows non ha avviato il disinstallatore nella sessione corrente."));
                if (clock.ElapsedMilliseconds - lastNotice >= 10000)
                {
                    lastNotice = clock.ElapsedMilliseconds;
                    waiting();
                }
                Thread.Sleep(500);
            }
        }
        finally { folder.DeleteTask(name, 0); }
    }

    internal static int RunWorker(string encoded)
    {
        try
        {
            using (var user = WindowsIdentity.GetCurrent())
                if (new WindowsPrincipal(user).IsInRole(WindowsBuiltInRole.Administrator)) return WorkerFailed;
            if (encoded.Length > 24000) return WorkerFailed;
            string[] command = Encoding.UTF8.GetString(Convert.FromBase64String(encoded)).Split('\0');
            if (command.Length != 3 || !Path.IsPathRooted(command[0]) || !File.Exists(command[0]) ||
                !command[0].EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return WorkerFailed;
            bool elevateMsi = command[2] == "1";
            if (elevateMsi && (!command[0].Equals(Path.Combine(Environment.SystemDirectory, "msiexec.exe"),
                StringComparison.OrdinalIgnoreCase) || !Regex.IsMatch(command[1],
                    @"^/x \{[0-9a-fA-F-]{36}\} /quiet /norestart$"))) return WorkerFailed;
            var start = new ProcessStartInfo(command[0], command[1])
            {
                UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(command[0]),
                Verb = elevateMsi ? "runas" : "open"
            };
            using (var child = Process.Start(start))
            {
                if (child == null) return WorkerFailed;
                child.WaitForExit();
                return child.ExitCode;
            }
        }
        catch (Win32Exception ex) { return ex.NativeErrorCode == UserCancelled ? UserCancelled : WorkerFailed; }
        catch (Exception) { return WorkerFailed; }
    }
}
