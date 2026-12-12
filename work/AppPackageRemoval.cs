// SPDX-License-Identifier: MPL-2.0

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

internal static class AppPackageRemoval
{
    private const string Prepare = "$ErrorActionPreference='Stop'; $ProgressPreference='SilentlyContinue'; " +
        "Import-Module (Join-Path $PSHOME 'Modules\\Appx\\Appx.psd1') -ErrorAction Stop; ";
    private const string MainPackages = "Appx\\Get-AppxPackage -PackageTypeFilter Main";
    private const string Protected = "'Microsoft.WindowsStore','Microsoft.StorePurchaseApp','Microsoft.DesktopAppInstaller'," +
        "'Microsoft.SecHealthUI','Microsoft.Windows.SecHealthUI'";
    private const string Removable = "$_.NonRemovable -eq $false -and !$_.IsFramework -and !$_.IsResourcePackage " +
        "-and !$_.IsBundle -and $_.SignatureKind -ne 'System' -and $_.Name -notlike 'OpenAI.CodexPrimaryRuntime.*' " +
        "-and $_.Name -notin @(" + Protected + ")";
    private static readonly Regex Identity = new Regex(
        @"^[a-zA-Z0-9][a-zA-Z0-9.-]{1,79}_[0-9]+(?:\.[0-9]+){3}_[a-zA-Z0-9]+_[a-zA-Z0-9.~\-]*_[a-zA-Z0-9]{13}$",
        RegexOptions.CultureInvariant);

    internal static AppRemoval.App[] Installed()
    {
        string script = MainPackages + " | Where-Object { " + Removable + " } | ForEach-Object { " +
            "$fields=@($_.Name,$_.PackageFullName,$_.PackageFamilyName,$_.Version,$_.PublisherDisplayName,$_.InstallLocation); " +
            "[Console]::WriteLine((($fields | ForEach-Object { [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes([string]$_)) }) -join '|')) }";
        var apps = new List<AppRemoval.App>();
        foreach (string row in Query(script))
        {
            string[] fields = row.Split('|');
            if (fields.Length != 6) continue;
            for (int i = 0; i < fields.Length; i++) fields[i] = Encoding.UTF8.GetString(Convert.FromBase64String(fields[i]));
            if (!ValidIdentity(fields[1]) || string.IsNullOrWhiteSpace(fields[0]) || string.IsNullOrWhiteSpace(fields[2])) continue;
            apps.Add(new AppRemoval.App
            {
                Name = fields[0], Key = fields[1], PackageFamily = fields[2], Version = fields[3],
                Publisher = fields[4], Location = fields[5], Package = true
            });
        }
        return apps.ToArray();
    }

    internal static bool Registered(string family)
    {
        if (string.IsNullOrEmpty(family) || !Regex.IsMatch(family, @"^[a-zA-Z0-9.-]+_[a-zA-Z0-9]{13}$"))
            throw new IOException(Locale.Text("Identificativo dell’app pacchettizzata non valido."));
        return Query(MainPackages + " | Where-Object { $_.PackageFamilyName -eq '" + family +
            "' } | ForEach-Object { [Console]::WriteLine($_.PackageFullName) }").Length > 0;
    }

    internal static bool ValidIdentity(string value) { return value != null && Identity.IsMatch(value); }

    internal static string RemovalArguments(string package)
    {
        if (!ValidIdentity(package)) throw new IOException(Locale.Text("Identificativo dell’app pacchettizzata non valido."));
        return Arguments("$package = " + MainPackages + " | Where-Object { $_.PackageFullName -eq '" + package +
            "' -and (" + Removable + ") }; if (!$package) { exit 2 }; " +
            "Appx\\Remove-AppxPackage -Package $package.PackageFullName -ErrorAction Stop");
    }

    internal static string PowerShell
    {
        get { return Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"); }
    }

    private static string Arguments(string script)
    {
        return "-NoProfile -NonInteractive -WindowStyle Hidden -EncodedCommand " +
            Convert.ToBase64String(Encoding.Unicode.GetBytes(Prepare + script));
    }

    private static string[] Query(string script)
    {
        var start = new ProcessStartInfo(PowerShell, Arguments(script))
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Environment.SystemDirectory,
            RedirectStandardOutput = true, RedirectStandardError = true
        };
        using (var process = Process.Start(start))
        {
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(20000))
            {
                try { process.Kill(); } catch (InvalidOperationException) { }
                throw new TimeoutException(Locale.Text("Windows non ha risposto alla richiesta sulle app pacchettizzate."));
            }
            if (process.ExitCode != 0)
                throw new IOException(Locale.Text("Windows non ha restituito l’elenco delle app pacchettizzate.") +
                    " " + stderr.GetAwaiter().GetResult().Trim());
            return stdout.GetAwaiter().GetResult().Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
        }
    }
}
