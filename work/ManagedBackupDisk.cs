// SPDX-License-Identifier: MPL-2.0

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Management;
using System.Security.Principal;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

internal static class ManagedBackupDisk
{
    private const string Storage = @"root\Microsoft\Windows\Storage";
    private const string RegistryRoot = @"SOFTWARE\InfoAzi\Cleaner\ScheduledUsb";
    internal const string OrchestrateArgument = "--managed-usb";
    internal const string CopyArgument = "--managed-copy";
    internal const string OrchestrateManualArgument = "--managed-usb-manual";
    internal const string CopyManualArgument = "--managed-copy-manual";

    internal static string CopyTaskName(bool manual) { return "InfoAzi Backup copy " + BackupEngine.AccountId() + (manual ? " manual" : " scheduled"); }

    internal static string[] ReadEnrollment()
    {
        using (var registry = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
        using (var key = registry.OpenSubKey(RegistryRoot + "\\" + BackupEngine.AccountId()))
            return key == null ? null : key.GetValue("Disk") as string[];
    }

    internal static void WriteEnrollment(string[] value)
    {
        using (var registry = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
        using (var key = registry.CreateSubKey(RegistryRoot + "\\" + BackupEngine.AccountId()))
        {
            if (value == null) key.DeleteValue("Disk", false);
            else key.SetValue("Disk", value, RegistryValueKind.MultiString);
        }
    }

    internal static string[] Enroll(BackupEngine.Destination destination, string resolved)
    {
        if (resolved == null)
        {
            string[] existing = ReadEnrollment();
            if (ValidEnrollment(existing) && string.Equals(existing[0], destination.Volume, StringComparison.OrdinalIgnoreCase))
                return existing;
            throw new IOException(Locale.Text("Collega il disco USB e rendilo online per la prima configurazione."));
        }
        uint number;
        if (!BackupDriveEject.CanEject(resolved, destination.Volume) ||
            !BackupDriveEject.TryDiskNumber(Path.GetPathRoot(resolved), out number))
            throw new IOException(Locale.Text("La gestione online/offline richiede un disco USB di backup dedicato."));
        using (var disk = FindDisk(item => Convert.ToUInt32(item["Number"]) == number))
        {
            string unique = disk == null ? null : disk["UniqueId"] as string;
            if (string.IsNullOrWhiteSpace(unique))
                throw new IOException(Locale.Text("Windows non espone un identificativo stabile per questo disco USB."));
            // Reject placeholder or ambiguous IDs before storing the hardware identity.
            using (var match = FindDisk(item => string.Equals(item["UniqueId"] as string, unique, StringComparison.OrdinalIgnoreCase)))
                if (match == null)
                    throw new IOException(Locale.Text("Windows non espone un identificativo stabile per questo disco USB."));
            return new[] { destination.Volume, unique };
        }
    }

    internal static bool ValidEnrollment(string[] value)
    {
        if (value == null || value.Length != 2 || string.IsNullOrEmpty(value[0]) ||
            !value[0].StartsWith(@"\\?\Volume{", StringComparison.OrdinalIgnoreCase) || !value[0].EndsWith(@"}\", StringComparison.Ordinal) ||
            string.IsNullOrWhiteSpace(value[1]) || value[1].Any(char.IsControl)) return false;
        Guid id;
        return Guid.TryParse(value[0].Substring(10, value[0].Length - 11), out id);
    }

    internal static int RunCoordinated(bool manual, bool manageDisk)
    {
        if (!IsElevatedInstalled()) return 2;
        using (var gate = new Mutex(false, @"Local\InfoAziBackupCoordinator-" + BackupEngine.AccountId()))
        using (var shadow = new BackupShadowCopy())
        {
            if (!BackupEngine.TryEnter(gate)) return 3;
            string result;
            string shadowStatus = "";
            int code = 2;
            string[] enrollment = null;
            bool readyToOffline = false;
            bool copyStarted = false;
            bool copyEnded = false;
            try
            {
                dynamic folder = SchedulerFolder();
                dynamic copy = folder.GetTask(CopyTaskName(manual));
                if (TaskActive(copy)) throw new IOException(Locale.Text("Un backup InfoAzi è già in corso."));
                if (manageDisk)
                {
                    enrollment = ReadEnrollment();
                    if (!ValidEnrollment(enrollment)) throw new IOException(Locale.Text("Disco USB di backup non configurato."));
                    BackupEngine.WriteProgress(Locale.Text("Preparazione del disco USB di backup…"));
                    SetOffline(enrollment[1], false);
                    readyToOffline = true;
                    for (int i = 0; i < 45 && BackupEngine.FindVolume(enrollment[0]) == null; i++)
                        Thread.Sleep(1000);
                    if (BackupEngine.FindVolume(enrollment[0]) == null)
                        throw new IOException(Locale.Text("Il volume USB configurato non è ricomparso dopo l’attivazione."));
                }

                BackupEngine.WriteProgress(Locale.Text("Preparazione delle istantanee Shadow Copy…"));
                try
                {
                    BackupShadowCopy.Unpublish();
                    shadow.Create(BackupEngine.ReadPlan(manual));
                    if (shadow.Count > 0) shadow.Publish();
                    else shadowStatus = Locale.Text("Shadow Copy non applicabile alle origini di questo backup.");
                }
                catch (Exception ex)
                {
                    shadow.Dispose();
                    shadowStatus = Locale.Text("Shadow Copy non disponibile. Copia diretta: ") + ex.Message;
                }
                BackupEngine.WriteProgress(Locale.Text("Copia in corso…"));

                DateTime previous = (DateTime)copy.LastRunTime;
                copy.Run(null);
                copyStarted = true;
                var clock = Stopwatch.StartNew();
                while (TaskActive(copy) || (DateTime)copy.LastRunTime == previous)
                {
                    if (!TaskActive(copy) && clock.Elapsed > TimeSpan.FromSeconds(30))
                    {
                        copyEnded = true;
                        throw new IOException(Locale.Text("Windows non ha completato l’avvio della copia."));
                    }
                    if (clock.Elapsed > TimeSpan.FromHours(72))
                        throw new TimeoutException(Locale.Text("La copia ha superato il tempo massimo previsto."));
                    Thread.Sleep(1000);
                }
                copyEnded = true;
                code = (int)copy.LastTaskResult;
                if (code >= 0 && code <= 2)
                {
                    result = BackupEngine.LastResult();
                    int separator = result.IndexOf(Environment.NewLine, StringComparison.Ordinal);
                    if (separator >= 0) result = result.Substring(separator + Environment.NewLine.Length);
                }
                else result = Locale.Text("Windows non ha completato l’avvio della copia.");
            }
            catch (Exception ex) { result = Locale.Text("Backup non completato. ") + ex.Message; }
            try
            {
                BackupShadowCopy.Unpublish();
                shadow.Dispose();
                if (shadowStatus.Length > 0) result += Environment.NewLine + shadowStatus;
            }
            catch (Exception ex)
            {
                if (code == 0) code = 1;
                result += Environment.NewLine + ex.Message;
            }
            try
            {
                if (readyToOffline && (!copyStarted || copyEnded))
                {
                    using (var copyGate = BackupEngine.OpenGate())
                    {
                        if (!BackupEngine.TryEnter(copyGate))
                            throw new IOException(Locale.Text("Un backup InfoAzi è già in corso."));
                        try { SetOffline(enrollment[1], true); }
                        finally { copyGate.ReleaseMutex(); }
                    }
                    result += Environment.NewLine + Locale.Text("Disco USB offline fino al prossimo backup.");
                }
            }
            catch (Exception ex)
            {
                if (code == 0) code = 1;
                result += Environment.NewLine + Locale.Text("Impossibile mettere offline il disco USB. ") + ex.Message;
            }
            finally
            {
                try { BackupEngine.WriteResult(result); }
                finally { BackupEngine.WriteProgress(null); gate.ReleaseMutex(); }
            }
            return code;
        }
    }

    private static bool IsElevatedInstalled()
    {
        using (var identity = WindowsIdentity.GetCurrent())
            if (!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator)) return false;
        string expected = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "InfoAzi", "Cleaner");
        string folder = AppDomain.CurrentDomain.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar);
        return expected.Equals(folder, StringComparison.OrdinalIgnoreCase) &&
            TempCleanup.SafeRoot(folder).Equals(expected, StringComparison.OrdinalIgnoreCase);
    }

    internal static dynamic SchedulerFolder()
    {
        dynamic service = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service", true));
        service.Connect();
        return service.GetFolder("\\");
    }

    internal static bool TaskActive(dynamic task)
    {
        return task != null && ((int)task.State == 4 || (int)task.State == 2);
    }

    private static void SetOffline(string identity, bool offline)
    {
        using (var disk = FindDisk(item => string.Equals(item["UniqueId"] as string, identity, StringComparison.OrdinalIgnoreCase)))
        {
            if (disk == null) throw new IOException(Locale.Text("Disco USB configurato non presente."));
            if ((bool)disk["IsOffline"] != offline)
            {
                if (!offline && Convert.ToUInt16(disk["OfflineReason"]) != 1)
                    throw new IOException(Locale.Text("Windows ha messo offline il disco USB per un motivo diverso dalla richiesta dell’utente."));
                using (var output = disk.InvokeMethod(offline ? "Offline" : "Online", null, null))
                    if (output == null || Convert.ToUInt32(output["ReturnValue"]) != 0)
                        throw new IOException(Locale.Text("Windows non ha eseguito il cambio di stato del disco USB."));
                disk.Get();
                if ((bool)disk["IsOffline"] != offline)
                    throw new IOException(Locale.Text("Windows non ha confermato lo stato del disco USB."));
            }
        }
    }

    private static ManagementObject FindDisk(Func<ManagementObject, bool> matches)
    {
        var found = new List<ManagementObject>();
        using (var query = new ManagementObjectSearcher(new ManagementScope(Storage), new ObjectQuery("SELECT * FROM MSFT_Disk")))
        using (var rows = query.Get())
            foreach (ManagementObject disk in rows)
            {
                if (matches(disk)) found.Add(disk);
                else disk.Dispose();
            }
        if (found.Count == 1 && Eligible(found[0])) return found[0];
        foreach (var disk in found) disk.Dispose();
        return null;
    }

    private static bool Eligible(ManagementObject disk)
    {
        return IsEligible(Convert.ToUInt16(disk["BusType"]), disk["IsBoot"], disk["IsSystem"],
            disk["IsClustered"], disk["IsReadOnly"]);
    }

    internal static bool IsEligible(ushort bus, object boot, object system, object cluster, object readOnly)
    {
        return bus == 7 && Equals(boot, false) && Equals(system, false) && Equals(cluster, false) && Equals(readOnly, false);
    }
}
