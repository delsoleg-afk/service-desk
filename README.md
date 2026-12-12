# Service Desk by InfoAzi

Service Desk is a Windows 10 and 11 utility for disk and browser cleanup, system maintenance, scheduled backups, power profiles and network settings. The assistant can use an optional local Ollama model to suggest a tool. The interface is available in Italian and English.

[Official downloads and documentation](https://www.infoazi.net/service-desk.html) · [Pagina italiana](https://www.infoazi.net/ottimizzazioni-windows.html)

## Build on Windows

Use a Windows machine with PowerShell and the .NET Framework 4.x compiler included with current Windows installations. Run from the repository root:

```powershell
.\Build-Installer.ps1
```

The build pins and verifies WiX Toolset 3.14.1. You can also supply the location of that WiX distribution with `-WixDirectory`. The three Windows executables are built from source, and the unsigned MSI is written under `artifacts/`. GitHub Actions uses the same script. Building the project requires neither administrator access nor a production signing key.

For a local test of the progress display and the WinGet log with fixture data, run `./work/build-admin-tools.ps1 -VerifyProgress` from the repository root.

## System changes

The MSI requests administrator access and installs a Windows maintenance service and a sign-in tray utility. Review the installer terms and the available settings before enabling automatic cleanup, software and driver updates, power or network changes, and scheduled backups. Service Desk can be removed from **Settings → Apps → Installed apps**.

## License and code signing

The Windows source, build scripts and original build resources are available under the [Mozilla Public License 2.0](LICENSE). InfoAzi and the Service Desk branding identify the official project. Trademark rights are reserved. See the [code signing policy](CODE_SIGNING.md) for the release process and privacy information.

Developed by Beppe Del Sole for InfoAzi S.R.L.S.
