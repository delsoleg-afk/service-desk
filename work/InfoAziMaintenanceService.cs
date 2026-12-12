// SPDX-License-Identifier: MPL-2.0

using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net.NetworkInformation;
using System.Security;
using System.ServiceProcess;
using System.Threading;

internal sealed class InfoAziMaintenanceService : ServiceBase
{
    internal const string Name = "InfoAziPCSprint";
    private const int FirstRunDelay = 120000;
    private const int DailyInterval = 86400000;
    private readonly object sync = new object();
    private Timer scheduled;
    private Timer network;
    private bool checkingNetwork, networkChanged;
    private string networkError;
    private volatile bool stopping;

    internal InfoAziMaintenanceService()
    {
        ServiceName = Name;
        CanStop = true;
        CanShutdown = true;
        AutoLog = true;
    }

#if INFOAZI_MAINTENANCE_SERVICE
    private static void Main()
    {
        if (Environment.UserInteractive) return;
        using (var service = new InfoAziMaintenanceService()) Run(service);
    }
#endif

    protected override void OnStart(string[] args)
    {
        lock (sync)
        {
            stopping = false;
            scheduled = new Timer(Maintain, null, FirstRunDelay, Timeout.Infinite);
            network = new Timer(PreferEthernet, null, 4000, Timeout.Infinite);
            NetworkChange.NetworkAddressChanged += OnNetworkAddressChanged;
        }
    }

    protected override void OnStop()
    {
        lock (sync)
        {
            stopping = true;
            NetworkChange.NetworkAddressChanged -= OnNetworkAddressChanged;
            if (scheduled != null) scheduled.Dispose();
            if (network != null) network.Dispose();
            scheduled = null;
            network = null;
        }
    }

    protected override void OnShutdown() { OnStop(); }

    private void OnNetworkAddressChanged(object sender, EventArgs args)
    {
        lock (sync)
        {
            if (network == null) return;
            if (checkingNetwork) networkChanged = true;
            else network.Change(4000, Timeout.Infinite);
        }
    }

    private void PreferEthernet(object ignored)
    {
        lock (sync)
        {
            if (stopping || checkingNetwork) return;
            checkingNetwork = true;
            networkChanged = false;
        }
        try
        {
            var result = PowerPlanCommand.RunEmbeddedAsync("Priorita-Rete-ServiceDesk.ps1", "-Azione Applica",
                timeoutMilliseconds: 30000).GetAwaiter().GetResult();
            if (result.ExitCode == 0) networkError = null;
            else RecordNetworkError(result.Output);
        }
        catch (Exception error) { RecordNetworkError(error.Message); }
        finally
        {
            lock (sync)
            {
                checkingNetwork = false;
                // A route may change after DHCP or router discovery without a new local address.
                if (network != null) network.Change(networkChanged ? 4000 : 120000, Timeout.Infinite);
            }
        }
    }

    private void RecordNetworkError(string error)
    {
        if (stopping || error == networkError) return;
        networkError = error;
        WriteEvent("Service Desk Ethernet: " + error, EventLogEntryType.Warning, 103);
    }

    private void Maintain(object ignored)
    {
        try
        {
            string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            string programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
            int removed = 0, skipped = 0, unavailable = 0;
            long bytes = 0;
            DateTime now = DateTime.UtcNow;
            foreach (string folder in new[] {
                windows.Length > 0 ? Path.Combine(windows, "Temp") : null,
                programData.Length > 0 ? Path.Combine(programData, @"Microsoft\Windows\WER\ReportArchive") : null })
            {
                if (stopping) return;
                if (folder == null || !Directory.Exists(folder)) continue;
                try
                {
                    var result = CleanOldSystemFiles(folder, now, () => stopping);
                    removed += result.Files;
                    bytes += result.Bytes;
                    skipped += result.Skipped;
                }
                catch (IOException) { unavailable++; }
                catch (UnauthorizedAccessException) { unavailable++; }
                catch (SecurityException) { unavailable++; }
            }
            if (!stopping) WriteEvent(string.Format(CultureInfo.InvariantCulture,
                "Service Desk system maintenance. Removed {0} files ({1} bytes). Skipped {2} files. Unavailable folders: {3}.",
                removed, bytes, skipped, unavailable), unavailable == 0 ? EventLogEntryType.Information : EventLogEntryType.Warning, 101);
        }
        catch (Exception ex) { if (!stopping) WriteEvent(ex.Message, EventLogEntryType.Warning, 102); }
        finally
        {
            lock (sync)
                if (scheduled != null) scheduled.Change(DailyInterval, Timeout.Infinite);
        }
    }

    private void WriteEvent(string message, EventLogEntryType type, int id)
    {
        try { EventLog.WriteEntry(message, type, id); }
        catch (InvalidOperationException) { }
        catch (System.ComponentModel.Win32Exception) { }
        catch (SecurityException) { }
    }

    internal static TempPurgeResult CleanOldSystemFiles(string folder, DateTime now, Func<bool> stopping)
    {
        var result = new TempPurgeResult();
        DateTime cutoff = now.AddDays(-30);
        string root = TempCleanup.SafeRoot(folder);
        foreach (var candidate in TempCleanup.FindBefore(root, cutoff))
        {
            if (stopping()) break;
            if (TempCleanup.DeleteBefore(root, candidate, cutoff))
            {
                result.Files++;
                result.Bytes += candidate.Length;
            }
            else result.Skipped++;
        }
        return result;
    }
}
