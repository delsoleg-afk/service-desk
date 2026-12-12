// SPDX-License-Identifier: MPL-2.0

using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;

internal enum PowerPlanAction
{
    Anteprima,
    Applica,
    Ripristina
}

internal enum PowerPlanPreset { Predefinito, Ufficio, Gaming, Lettura, MassimoRisparmio, Adattivo }

internal sealed class PowerPlanResult
{
    internal readonly int ExitCode;
    internal readonly string Output;

    internal PowerPlanResult(int exitCode, string output)
    {
        ExitCode = exitCode;
        Output = output;
    }
}

internal static class PowerPlanCommand
{
    internal static Task<PowerPlanResult> RunAsync(PowerPlanAction action, bool desktop = false,
        bool maximumPerformance = false, PowerPlanPreset preset = PowerPlanPreset.Predefinito)
    {
        return RunEmbeddedAsync("Risparmio-Batteria.ps1",
            "-Azione '" + action + "'" + (desktop ? " -ComputerFisso" : "") +
            (maximumPerformance ? " -PrestazioniMassime" : "") +
            (preset == PowerPlanPreset.Predefinito ? "" : " -Profilo " + preset) + (Locale.English ? " -English" : "") +
            " | Format-Table -AutoSize | Out-String -Width 120");
    }

    internal static async Task<PowerPlanResult> RunEmbeddedAsync(string resourceName, string invocation,
        Action<string> onOutput = null, int timeoutMilliseconds = 0)
    {
        string script = ReadScript(resourceName);
        string command =
            "$encoding = New-Object System.Text.UTF8Encoding($false)\n" +
            "[Console]::OutputEncoding = $encoding\n" +
            "$OutputEncoding = $encoding\n" +
            "$ProgressPreference = 'SilentlyContinue'\n" +
            "$env:PSModulePath = [IO.Path]::Combine($PSHOME, 'Modules')\n" +
            "try {\n" +
            "    $payload = $encoding.GetString([Convert]::FromBase64String([Console]::In.ReadToEnd()))\n" +
            "    & ([scriptblock]::Create($payload)) " + invocation + "\n" +
            "} catch {\n" +
            "    Write-Output ('Errore: ' + $_.Exception.Message)\n" +
            "    exit 1\n" +
            "}\n";

        string powershell = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.System),
            @"WindowsPowerShell\v1.0\powershell.exe");
        if (!File.Exists(powershell))
            throw new InvalidOperationException(Locale.Text("Windows PowerShell 5.1 non è disponibile su questo PC."));

        var options = new ProcessStartInfo(powershell)
        {
            Arguments = "-NoLogo -NoProfile -NonInteractive -OutputFormat Text -EncodedCommand " +
                Convert.ToBase64String(Encoding.Unicode.GetBytes(command)),
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };

        using (var process = Process.Start(options))
        {
            Task<string> output = ReadOutputAsync(process.StandardOutput, onOutput);
            Task<string> error = process.StandardError.ReadToEndAsync();
            using (var input = process.StandardInput)
                await input.WriteAsync(Convert.ToBase64String(Encoding.UTF8.GetBytes(script))).ConfigureAwait(false);
            Task reading = Task.WhenAll(output, error);
            if (timeoutMilliseconds > 0 &&
                await Task.WhenAny(reading, Task.Delay(timeoutMilliseconds)).ConfigureAwait(false) != reading)
            {
                try { process.Kill(); }
                catch (InvalidOperationException) { }
                throw new TimeoutException("Timed out while applying Ethernet preference.");
            }
            await reading.ConfigureAwait(false);
            process.WaitForExit();

            string text = output.Result.Trim();
            if (process.ExitCode != 0 && !string.IsNullOrWhiteSpace(error.Result))
                text = (text + Environment.NewLine + error.Result.Trim()).Trim();

            return new PowerPlanResult(process.ExitCode, text);
        }
    }

    private static async Task<string> ReadOutputAsync(StreamReader reader, Action<string> onOutput)
    {
        if (onOutput == null) return await reader.ReadToEndAsync().ConfigureAwait(false);
        var output = new StringBuilder();
        string line;
        while ((line = await reader.ReadLineAsync().ConfigureAwait(false)) != null)
            if (!line.StartsWith("INFOAZI-FASE ", StringComparison.Ordinal)) output.AppendLine(line);
            else onOutput(line.Substring("INFOAZI-FASE ".Length));
        return output.ToString();
    }

    private static string ReadScript(string resourceName)
    {
        Stream resource = Assembly.GetExecutingAssembly().GetManifestResourceStream(resourceName);
        if (resource == null)
            throw new InvalidOperationException(Locale.Text("Lo script integrato non è disponibile."));

        using (var reader = new StreamReader(resource, Encoding.UTF8))
            return reader.ReadToEnd();
    }
}
