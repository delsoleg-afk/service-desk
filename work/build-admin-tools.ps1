# SPDX-License-Identifier: MPL-2.0

$ErrorActionPreference = 'Stop'
$csc = Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$base = @('/nologo','/target:winexe','/platform:anycpu','/optimize+','/utf8output',
    '/win32manifest:work\InfoAzi-Administrator.manifest','/reference:System.Windows.Forms.dll',
    '/reference:System.Drawing.dll','/resource:work\service-desk-mark.png,ServiceDesk.Mark.png',
    '/resource:work\infoazi-logo-ufficiale.png,InfoAzi.Publisher.png',
    '/resource:work\infoazi-assistant.png,InfoAzi.Assistant.png',
    '/resource:work\service-smartphone-qr.png,InfoAzi.SmartphoneQr.png',
    '/win32icon:outputs\Service-Desk.ico')
$window = 'work\WindowsToolWindow.cs'
$clean = @('work\PuliziaTemporanei.cs','work\TempCleanup.cs','work\AutomaticTempCleanup.cs','work\JunkCleanup.cs','work\DeveloperAppCleanup.cs','work\CodexCacheCleanup.cs')
$extra = @('work\RegistryStartupCleanup.cs','work\RegistryCleanupWindow.cs','work\AppRemoval.cs','work\AppUseEvidence.cs','work\AppPackageRemoval.cs',
    'work\AppUninstallWindow.cs','work\DiskCleanupWindow.cs','work\DeepCleanupWindow.cs','work\DeepCleanup.cs','work\NetworkPrivacy.cs','work\NetworkPrivacyWindow.cs',
    'work\NetworkPerformanceWindow.cs','work\TailscaleWindow.cs','/reference:System.Web.Extensions.dll',
    '/resource:work\Ottimizza-Rete-ServiceDesk.ps1,Ottimizza-Rete-ServiceDesk.ps1',
    '/resource:work\Pulizia-Cache-Windows.ps1,Pulizia-Cache-Windows.ps1')
$backupDisks = @('/reference:System.Management.dll','work\ExternalBackupDisks.cs','work\BackupDriveEject.cs','work\ManagedBackupDisk.cs','work\BackupShadowCopy.cs','work\BackupHistory.cs')
$workerShared = @('work\AppUninstallProcess.cs','work\ServiceDeskTray.cs','work\AdaptivePower.cs','work\LiveSystemStatus.cs')
$performance = @('/reference:Microsoft.VisualBasic.dll','work\PrestazioniWindows.cs','work\MemoryWindow.cs','work\WinGetUpdates.cs')
$battery = @('/resource:work\Risparmio-Batteria-Portatile.ps1,Risparmio-Batteria.ps1',
    '/resource:work\Priorita-Rete-ServiceDesk.ps1,Priorita-Rete-ServiceDesk.ps1',
    'work\PortableLauncher.cs','work\PortablePowerPlanCommand.cs')
$maintenance = @('/resource:work\Manutenzione-Windows.ps1,Manutenzione-Windows.ps1',
    '/reference:System.ServiceProcess.dll','work\InfoAziMaintenanceService.cs',
    'work\WindowsMaintenance.cs','work\BrowserCleanup.cs','work\BrowserCleanupWindow.cs',
    'work\OneClickWindow.cs','work\OneClickPreparationWindow.cs','work\OneClickIdleUpdates.cs')
$releaseMetadata = 'work\ReleaseAssemblyInfo.cs'
$sources = @($releaseMetadata,'work\InfoAziSuite.cs','work\InfoAziUpdater.cs','work\ServiceDeskWelcomeWindow.cs','work\ServiceDeskAssistantWindow.cs','work\OllamaSuggestions.cs','work\SystemOverview.cs',
    'work\Locale.cs','/resource:work\infoazi-en.txt,InfoAzi.English.txt',
    '/resource:work\infoazi-update-public.xml,InfoAzi.UpdateKey.xml',
    '/resource:work\infoazi-cleaner-setup-info.rtf,InfoAzi.Terms.rtf',
    $window,'/reference:Microsoft.CSharp.dll','/reference:System.Security.dll','work\BackupEngine.cs','work\BackupFtp.cs',
    'work\BackupWindow.cs','work\BackupFolderBrowser.cs','work\BackupHistoryWindow.cs') +
    $backupDisks + $workerShared + $battery + $clean + $extra + $performance + $maintenance +
    @('work\AdminStartup.cs','work\InfoAziBrand.cs','work\CleanerTheme.cs','work\FileTools.cs')
if (($args -contains '-Verify') -or ($args -contains '-VerifyPrivacyBackup') -or ($args -contains '-VerifyUninstaller') -or ($args -contains '-VerifyProgress') -or ($args -contains '-VerifyDeepCleanup') -or ($args -contains '-VerifyStartupTray') -or ($args -contains '-VerifySilentUpdate')) {
    $testOptions = $base | Where-Object { $_ -notmatch '^/(target|win32manifest):' }
    & $csc @testOptions /target:exe /main:VerifySuite /define:INFOAZI_SUITE /out:work\VerifySuite.exe @sources work\VerifySuite.cs
    if ($LASTEXITCODE -ne 0) { throw 'Compilazione della verifica non riuscita.' }
    $workspace = (Resolve-Path -LiteralPath work).Path
    if ($args -contains '-VerifySilentUpdate') {
        & .\work\VerifySuite.exe --update-ui $workspace
    } elseif ($args -contains '-VerifyStartupTray') {
        & .\work\VerifySuite.exe --sign-in-notice $workspace
    } elseif ($args -contains '-VerifyDeepCleanup') {
        & .\work\VerifySuite.exe --deep-cleanup $workspace
    } elseif ($args -contains '-VerifyPrivacyBackup') {
        & .\work\VerifySuite.exe --privacy-backup $workspace
    } elseif ($args -contains '-VerifyUninstaller') {
        & .\work\VerifySuite.exe --uninstaller
    } elseif ($args -contains '-VerifyProgress') {
        & .\work\VerifySuite.exe --progress
    } else {
        & .\work\VerifySuite.exe $workspace
    }
    if ($LASTEXITCODE -ne 0) { throw 'Verifica di InfoAzi Cleaner non riuscita.' }
    return
}
& $csc @base /define:INFOAZI_SUITE /out:work\InfoAzi-Cleaner-1.0.61.exe @sources
if ($LASTEXITCODE -ne 0) { throw 'Compilazione di InfoAzi Cleaner non riuscita.' }
& $csc /nologo /target:winexe /platform:anycpu /optimize+ /utf8output /define:INFOAZI_BACKUP_WORKER /win32manifest:work\InfoAzi-Backup-Worker.manifest /win32icon:outputs\Service-Desk.ico /reference:System.Windows.Forms.dll /reference:System.Drawing.dll /reference:System.Security.dll /reference:Microsoft.CSharp.dll /out:work\InfoAzi-Backup-Worker.exe /resource:work\infoazi-en.txt,InfoAzi.English.txt $releaseMetadata work\Locale.cs work\BackupEngine.cs work\BackupFtp.cs work\TempCleanup.cs work\CleanerTheme.cs @backupDisks @workerShared
if ($LASTEXITCODE -ne 0) { throw 'Compilazione del servizio di backup non riuscita.' }
& $csc /nologo /target:winexe /platform:anycpu /optimize+ /utf8output /define:INFOAZI_MAINTENANCE_SERVICE /out:work\InfoAzi-Maintenance-Service.exe /reference:System.ServiceProcess.dll /resource:work\infoazi-en.txt,InfoAzi.English.txt /resource:work\Priorita-Rete-ServiceDesk.ps1,Priorita-Rete-ServiceDesk.ps1 $releaseMetadata work\Locale.cs work\TempCleanup.cs work\InfoAziMaintenanceService.cs work\PortablePowerPlanCommand.cs
if ($LASTEXITCODE -ne 0) { throw 'Compilazione del servizio di manutenzione non riuscita.' }
Get-Item -LiteralPath work\InfoAzi-Cleaner-1.0.61.exe,work\InfoAzi-Backup-Worker.exe,work\InfoAzi-Maintenance-Service.exe | Select-Object Name,Length
