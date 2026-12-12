// SPDX-License-Identifier: MPL-2.0

using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

internal sealed class AdaptivePower : IDisposable
{
    internal enum Scenario { MainsLight, MainsDemanding, MainsEthernet, BatteryLight, BatteryDemanding, BatterySaving }
    private const string Settings = @"Software\InfoAzi\Cleaner";
    private const string Value = "AdaptivePowerScheme";
    private static readonly Guid Processor = new Guid("54533251-82be-4824-96c1-47b60b740d00");
    private static readonly Guid CpuLimit = new Guid("bc5038f7-23e0-4960-96da-33abaf5935ec");
    private static readonly Guid CpuPreference = new Guid("36687f9e-e3a5-4dbf-b1dc-15eb381c6863");
    private static readonly Guid CpuBoost = new Guid("be337238-0d82-4146-a960-4f3749d470c7");
    private readonly Timer timer = new Timer { Interval = 8000 };
    private ulong lastIdle, lastTotal;
    private int busySamples, lightSamples;
    private bool demanding;
    private Guid lastScheme;
    private Scenario lastSetting;
    private bool pendingActivation;
    private bool sampling;
    private static readonly uint[,] Tuning = { { 85, 70, 3 }, { 100, 30, 3 }, { 100, 0, 2 },
        { 65, 95, 0 }, { 90, 75, 3 }, { 60, 100, 0 } };

    internal AdaptivePower()
    {
        timer.Tick += async (sender, args) => await UpdateAsync();
        timer.Start();
        timer.Interval = 2000;
    }

    private async Task UpdateAsync()
    {
        if (sampling) return;
        sampling = true;
        timer.Interval = 8000;
        try { await Task.Run((Action)Sample); }
        finally { sampling = false; }
    }

    internal static void Remember(bool enabled)
    {
        Guid scheme = enabled ? ActiveScheme() : Guid.Empty;
        using (var settings = Registry.CurrentUser.CreateSubKey(Settings))
        {
            if (scheme == Guid.Empty) settings.DeleteValue(Value, false);
            else settings.SetValue(Value, scheme.ToString("D"));
        }
    }

    internal static bool Configured { get { return SavedScheme() != Guid.Empty; } }

    private static Guid SavedScheme()
    {
        using (var settings = Registry.CurrentUser.OpenSubKey(Settings))
        {
            Guid scheme;
            return settings != null && Guid.TryParse(settings.GetValue(Value) as string, out scheme) ? scheme : Guid.Empty;
        }
    }

    internal static Scenario SelectScenario(bool battery, int charge, bool demanding, bool ethernet = false)
    {
        if (!battery) return ethernet ? Scenario.MainsEthernet : demanding ? Scenario.MainsDemanding : Scenario.MainsLight;
        if (charge >= 0 && charge <= 49) return Scenario.BatterySaving;
        return demanding ? Scenario.BatteryDemanding : Scenario.BatteryLight;
    }

    private void Sample()
    {
        try
        {
            var scheme = SavedScheme();
            var power = SystemInformation.PowerStatus;
            if (scheme == Guid.Empty || scheme != ActiveScheme() || power.PowerLineStatus == PowerLineStatus.Unknown)
            {
                lastScheme = Guid.Empty;
                lastTotal = 0;
                busySamples = lightSamples = 0;
                demanding = false;
                pendingActivation = false;
                return;
            }
            UpdateLoad();
            bool battery = power.PowerLineStatus == PowerLineStatus.Offline;
            int charge = power.BatteryLifePercent >= 0 && power.BatteryLifePercent <= 1
                ? (int)Math.Round(power.BatteryLifePercent * 100) : -1;
            bool ethernet = !battery && LiveSystemStatus.ConnectedAdapters().Any(LiveSystemStatus.IsEthernet);
            Scenario scenario = SelectScenario(battery, charge, demanding, ethernet);
            if (lastScheme == scheme && lastSetting == scenario) return;

            string state = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "RisparmioBatteriaDinamico", "piani.lock");
            using (var gate = new FileStream(state, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                if (SavedScheme() != scheme || ActiveScheme() != scheme) return;
                pendingActivation |= ApplyIndex(scheme, CpuLimit, battery, Tuning[(int)scenario, 0]);
                pendingActivation |= ApplyIndex(scheme, CpuPreference, battery, Tuning[(int)scenario, 1]);
                pendingActivation |= ApplyIndex(scheme, CpuBoost, battery, Tuning[(int)scenario, 2]);
                if (pendingActivation)
                {
                    if (ActiveScheme() != scheme || PowerSetActiveScheme(IntPtr.Zero, ref scheme) != 0) return;
                    pendingActivation = false;
                }
                lastScheme = scheme;
                lastSetting = scenario;
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        catch (System.Security.SecurityException) { }
    }

    private void UpdateLoad()
    {
        ulong idle, total;
        if (!LiveSystemStatus.CpuTimes(out idle, out total)) return;
        if (lastTotal != 0 && total > lastTotal && idle >= lastIdle)
        {
            double load = 1 - (idle - lastIdle) / (double)(total - lastTotal);
            busySamples = load >= 0.35 ? Math.Min(2, busySamples + 1) : 0;
            lightSamples = load <= 0.18 ? Math.Min(3, lightSamples + 1) : 0;
            if (busySamples == 2) demanding = true;
            if (lightSamples == 3) demanding = false;
        }
        lastIdle = idle;
        lastTotal = total;
    }

    private static bool ApplyIndex(Guid scheme, Guid setting, bool battery, uint target)
    {
        Guid group = Processor;
        uint current;
        uint result = battery ? PowerReadDCValueIndex(IntPtr.Zero, ref scheme, ref group, ref setting, out current) :
            PowerReadACValueIndex(IntPtr.Zero, ref scheme, ref group, ref setting, out current);
        if (result != 0 || current == target) return false;
        return (battery ? PowerWriteDCValueIndex(IntPtr.Zero, ref scheme, ref group, ref setting, target) :
            PowerWriteACValueIndex(IntPtr.Zero, ref scheme, ref group, ref setting, target)) == 0;
    }

    private static Guid ActiveScheme()
    {
        IntPtr pointer;
        if (PowerGetActiveScheme(IntPtr.Zero, out pointer) != 0 || pointer == IntPtr.Zero) return Guid.Empty;
        try { return (Guid)Marshal.PtrToStructure(pointer, typeof(Guid)); }
        finally { LocalFree(pointer); }
    }

    public void Dispose() { timer.Dispose(); }

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr pointer);
    [DllImport("powrprof.dll")]
    private static extern uint PowerGetActiveScheme(IntPtr key, out IntPtr scheme);
    [DllImport("powrprof.dll")]
    private static extern uint PowerSetActiveScheme(IntPtr key, ref Guid scheme);
    [DllImport("powrprof.dll")]
    private static extern uint PowerReadACValueIndex(IntPtr key, ref Guid scheme, ref Guid group, ref Guid setting, out uint value);
    [DllImport("powrprof.dll")]
    private static extern uint PowerReadDCValueIndex(IntPtr key, ref Guid scheme, ref Guid group, ref Guid setting, out uint value);
    [DllImport("powrprof.dll")]
    private static extern uint PowerWriteACValueIndex(IntPtr key, ref Guid scheme, ref Guid group, ref Guid setting, uint value);
    [DllImport("powrprof.dll")]
    private static extern uint PowerWriteDCValueIndex(IntPtr key, ref Guid scheme, ref Guid group, ref Guid setting, uint value);
}
