// SPDX-License-Identifier: MPL-2.0

using System;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Windows.Forms;

internal static class AdminStartup
{
    private const uint ProcessQueryLimitedInformation = 0x1000;
    private const uint TokenQuery = 0x0008;

    internal static bool CanRun(bool showError = true)
    {
        using (WindowsIdentity current = WindowsIdentity.GetCurrent())
        {
            if (!new WindowsPrincipal(current).IsInRole(WindowsBuiltInRole.Administrator))
            {
                if (showError)
                    ShowError(Locale.Text("Apri lo strumento da Esplora file e conferma la richiesta di Windows per avviarlo come amministratore."));
                return false;
            }

            SecurityIdentifier desktopUser = GetDesktopUser();
            if (desktopUser != null && !desktopUser.Equals(current.User))
            {
                if (showError)
                    ShowError(Locale.Text("Per operare sul profilo corretto, accedi a Windows con un account amministratore e riapri lo strumento con quello stesso account."));
                return false;
            }
        }
        return true;
    }

    private static SecurityIdentifier GetDesktopUser()
    {
        IntPtr shell = GetShellWindow();
        uint pid;
        if (shell == IntPtr.Zero || GetWindowThreadProcessId(shell, out pid) == 0)
            return null;
        return ReadShellUser(pid, false);
    }

    internal static bool IsUnelevatedDesktopShell(IntPtr window)
    {
        uint desktop, pid;
        IntPtr shell = GetShellWindow();
        if (shell == IntPtr.Zero || window == IntPtr.Zero || GetWindowThreadProcessId(shell, out desktop) == 0 ||
            GetWindowThreadProcessId(window, out pid) == 0 || pid != desktop) return false;
        SecurityIdentifier user = ReadShellUser(pid, true);
        using (var current = WindowsIdentity.GetCurrent()) return user != null && user.Equals(current.User);
    }

    private static SecurityIdentifier ReadShellUser(uint pid, bool requireUnelevated)
    {
        IntPtr process = OpenProcess(ProcessQueryLimitedInformation, false, pid);
        if (process == IntPtr.Zero)
            return null;

        try
        {
            IntPtr token;
            if (!OpenProcessToken(process, TokenQuery, out token))
                return null;
            try
            {
                int elevated, returned;
                if (requireUnelevated && (!GetTokenInformation(token, 20, out elevated, sizeof(int), out returned) || elevated != 0))
                    return null;
                using (var user = new WindowsIdentity(token))
                    return user.User;
            }
            finally { CloseHandle(token); }
        }
        finally { CloseHandle(process); }
    }

    private static void ShowError(string message)
    {
        MessageBox.Show(message, Locale.Text("InfoAzi Ottimizzazioni Windows"), MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetShellWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint pid);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inheritHandle, uint pid);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool GetTokenInformation(IntPtr token, int informationClass,
        out int information, int length, out int returned);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);
}
