# SPDX-License-Identifier: MPL-2.0

param(
    [ValidateSet('Automatico', 'Manutenzione', 'Controlla', 'AggiornaDriver', 'DriverAutomatici', 'AggiornamentiOneClick', 'Definizioni')]
    [string] $Modo = 'Automatico'
)

$ErrorActionPreference = 'Stop'
$settings = 'HKLM:\SOFTWARE\InfoAzi\Cleaner\Manutenzione'
$native = [Environment]::GetFolderPath([Environment+SpecialFolder]::System)

function Write-Stage([string] $Message) {
    [Console]::WriteLine('INFOAZI-FASE ' + $Message)
}

function Get-Preference([string] $Name) {
    $record = Get-ItemProperty -LiteralPath $settings -Name $Name -ErrorAction SilentlyContinue
    if ($null -ne $record) { return $record.$Name }
}

function Test-Due([string] $Name, [double] $Hours) {
    $parsed = [DateTime]::MinValue
    $stored = Get-Preference $Name
    $now = [DateTime]::UtcNow
    if ([DateTime]::TryParseExact($stored, 'o', [Globalization.CultureInfo]::InvariantCulture,
            [Globalization.DateTimeStyles]::RoundtripKind, [ref]$parsed)) {
        return $parsed -gt $now -or $parsed -le $now.AddHours(-$Hours)
    }
    return $true
}

function Set-Completed([string] $Name, [DateTime] $Time = [DateTime]::UtcNow) {
    if (-not (Test-Path -LiteralPath $settings)) { [void](New-Item -Path $settings -Force) }
    [void](New-ItemProperty -LiteralPath $settings -Name $Name -Value ($Time.ToString('o')) -PropertyType String -Force)
}

function Get-RecentRestorePoint {
    Get-ComputerRestorePoint -ErrorAction Stop | Where-Object {
        if (-not $_.CreationTime) { return $false }
        $created = if ($_.CreationTime -is [DateTime]) { $_.CreationTime.ToUniversalTime() }
            else { [Management.ManagementDateTimeConverter]::ToDateTime($_.CreationTime).ToUniversalTime() }
        $created -ge [DateTime]::UtcNow.AddHours(-24) -and $created -le [DateTime]::UtcNow
    } | Select-Object -Last 1
}

function Confirm-RestorePoint {
    $policy = Get-ItemProperty -LiteralPath 'HKLM:\SOFTWARE\Policies\Microsoft\Windows NT\SystemRestore' -ErrorAction SilentlyContinue
    if ($policy.DisableSR -eq 1) { throw 'Un criterio di Windows disattiva il Ripristino configurazione di sistema.' }
    if ($policy.DisableConfig -eq 1) {
        Write-Host 'Un criterio di Windows impedisce di configurare Protezione sistema.'
    } else {
        $drive = [IO.Path]::GetPathRoot($native)
        try {
            Enable-ComputerRestore -Drive $drive -Confirm:$false -ErrorAction Stop
            Write-Host ('Attivazione di Protezione sistema richiesta per {0}' -f $drive)
        } catch {
            throw ('Attivazione di Protezione sistema su {0} - {1}' -f $drive, $_.Exception.Message)
        }
    }

    # Windows può inizializzare la protezione in modo asincrono.
    $requested = $false
    $failure = $null
    for ($attempt = 0; $attempt -le 3; $attempt++) {
        if ($attempt -gt 0) { Start-Sleep -Seconds $attempt }
        try {
            $point = Get-RecentRestorePoint
            if ($null -ne $point) {
                Write-Host ('Punto di ripristino verificato (n. {0}, creato nelle ultime 24 ore).' -f $point.SequenceNumber)
                return $true
            }
        } catch { $failure = $_.Exception.Message }
        if ($requested -or $attempt -eq 3) { continue }
        try {
            Checkpoint-Computer -Description 'InfoAzi Cleaner - manutenzione Windows' -RestorePointType MODIFY_SETTINGS
            $requested = $true
            $failure = $null
        } catch { $failure = $_.Exception.Message }
    }
    if ($failure) { throw $failure }
    throw 'Windows non ha restituito un punto di ripristino recente.'
}

function Test-RebootPending {
    $info = New-Object -ComObject Microsoft.Update.SystemInfo
    return $info.RebootRequired -or
        (Test-Path -LiteralPath 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending')
}

function Get-PowerStatus {
    Add-Type -AssemblyName System.Windows.Forms
    return [Windows.Forms.SystemInformation]::PowerStatus
}

function Get-FirmwareHold {
    if ((Get-Preference 'FirmwareAutomatico') -ne 1) { return 'attivazione necessaria nella suite' }
    $power = Get-PowerStatus
    if ($power.PowerLineStatus -ne 'Online') { return 'collega il PC alla corrente' }
    if ($power.BatteryChargeStatus -eq 'Unknown') { return 'stato della batteria non verificabile' }
    if (($power.BatteryChargeStatus -band [Windows.Forms.BatteryChargeStatus]::NoSystemBattery) -eq 0 -and
        ($power.BatteryLifePercent -lt 0.5 -or $power.BatteryLifePercent -gt 1)) {
        return 'batteria al 50% o superiore richiesta'
    }
    try {
        $device = Get-CimInstance -Namespace 'root\CIMV2\Security\MicrosoftVolumeEncryption' -Class Win32_EncryptableVolume |
            Where-Object { $_.DriveLetter -eq ([IO.Path]::GetPathRoot($native).TrimEnd('\')) } | Select-Object -First 1
        if ($null -ne $device) {
            $protection = Invoke-CimMethod -InputObject $device -MethodName GetProtectionStatus
            if ($protection.ReturnValue -eq 0 -and $protection.ProtectionStatus -eq 0) { return }
            if ($protection.ProtectionStatus -eq 1) { return 'protezione BitLocker attiva sul disco di sistema' }
        }
    } catch { }
    return 'stato di BitLocker non verificabile'
}

function Invoke-ServicingCommand([string] $Name, [string[]] $Arguments, [string] $Phase) {
    if ($Phase) { Write-Stage $Phase }
    $lines = New-Object 'System.Collections.Generic.List[string]'
    $lastPercent = ''
    & (Join-Path $native $Name) @Arguments | ForEach-Object {
        $line = ([string]$_).Replace([string][char]0, '')
        if ($Phase -and $line -match '^\s*\[[^\r\n]*?(\d{1,3}(?:[.,]\d+)?)%' -and $Matches[1] -ne $lastPercent) {
            $lastPercent = $Matches[1]
            Write-Stage ($Phase + ' · ' + $lastPercent + '%')
        } elseif ($line -notmatch '^\s*(\[|$)') { $lines.Add($line) }
    }
    $exitCode = $LASTEXITCODE
    $lines | ForEach-Object { Write-Host $_ }
    if ($exitCode -eq 3010) { Write-Host 'Riavvio necessario. Riavvia Windows quando ti è comodo.' }
    elseif ($exitCode -ne 0) { throw ('{0} ha restituito il codice {1}.' -f $Name, $exitCode) }
    return [pscustomobject]@{ Text = ($lines -join "`n"); Restart = $exitCode -eq 3010 }
}

function Invoke-WindowsMaintenance([bool] $Manual, [bool] $CleanComponents = $true) {
    if ($Manual -and -not (Test-Due 'ControlloWindows' (1.0 / 6))) {
        Write-Host 'Il controllo di Windows è già stato completato negli ultimi dieci minuti.'
        return
    }
    $needsScan = $Manual -or (Test-Due 'AnalisiWindows' 168)
    if (-not $needsScan -and -not (Test-Due 'ControlloWindows' 24)) { return }
    $systemDrive = [IO.DriveInfo]::new([IO.Path]::GetPathRoot($native))
    if ($systemDrive.AvailableFreeSpace -lt 5GB) {
        Write-Host 'Manutenzione rimandata. Occorrono almeno 5 GB liberi sul disco di sistema.'
        return
    }
    $health = if ($needsScan) { '/ScanHealth' } else { '/CheckHealth' }
    Write-Host 'Controllo dei componenti di Windows.'
    $report = Invoke-ServicingCommand 'dism.exe' @('/English', '/Online', '/Cleanup-Image', $health, '/NoRestart') 'DISM: controllo dei componenti di Windows'
    if ($report.Restart -or (Test-RebootPending)) { return }
    if ($report.Text -match 'The component store is repairable') {
        Write-Host 'Danni rilevati. Riparazione dei componenti di Windows.'
        $repair = Invoke-ServicingCommand 'dism.exe' @('/English', '/Online', '/Cleanup-Image', '/RestoreHealth', '/NoRestart') 'DISM: riparazione dei componenti di Windows'
        if ($repair.Restart -or (Test-RebootPending)) { return }
        $needsScan = $true
    } elseif ($report.Text -notmatch 'No component store corruption detected') {
        throw 'DISM non ha restituito uno stato riparabile o integro. Controlla il resoconto di Windows.'
    }
    if ($needsScan) {
        Write-Stage 'SFC: verifica dei file protetti di Windows'
        Write-Host 'Verifica e riparazione dei file protetti di Windows con SFC.'
        $sfc = Invoke-ServicingCommand 'sfc.exe' @('/scannow')
        if ($sfc.Restart -or (Test-RebootPending)) { return }
        Set-Completed 'AnalisiWindows'
    }
    if ($CleanComponents -and (Test-Due 'PuliziaWindows' 720)) {
        Write-Host 'Pulizia dei componenti sostituiti dagli aggiornamenti di Windows.'
        $cleanup = Invoke-ServicingCommand 'dism.exe' @('/English', '/Online', '/Cleanup-Image', '/StartComponentCleanup', '/NoRestart') 'DISM: pulizia dei componenti di Windows'
        if ($cleanup.Restart) { return }
        Set-Completed 'PuliziaWindows'
    }
    Set-Completed 'ControlloWindows'
}

function Get-DriverType($Update) {
    try {
        $class = [string]$Update.DriverClass
        $hardware = [string]$Update.DriverHardwareID
    } catch { return 'Da verificare' }
    if ($hardware -match '^UEFI\\RES_\{[0-9A-F]{8}(-[0-9A-F]{4}){3}-[0-9A-F]{12}\}$') { return 'Firmware UEFI' }
    if ($class -eq 'Firmware' -or [string]$Update.Title -match '\b(BIOS|UEFI|firmware)\b') { return 'Firmware da verificare' }
    if ([string]::IsNullOrWhiteSpace($class) -or [string]::IsNullOrWhiteSpace($hardware)) { return 'Da verificare' }
    return 'Driver'
}

function Get-UpdateHold($Update, [string] $Kind, [bool] $AllDrivers = $false) {
    if ($Update.IsBeta) { return 'versione di anteprima, consultabile in Windows Update' }
    if ($Kind -eq 'Firmware UEFI') {
        $hold = Get-FirmwareHold
        if ($hold) { return $hold }
    } elseif ($Kind -ne 'Driver') {
        return 'disponibile per verifica in Windows Update'
    } elseif ($AllDrivers -and $Update.InstallationBehavior.CanRequestUserInput) {
        return 'il pacchetto richiede interazione, disponibile in Windows Update'
    } elseif (-not $AllDrivers -and $Update.BrowseOnly) {
        return 'driver facoltativo, selezionabile in Windows Update'
    }
    if (-not $AllDrivers -and -not $Update.EulaAccepted) {
        return 'richiede di accettare le condizioni in Windows Update'
    }
}

function Invoke-DriverUpdates([bool] $ScanOnly, [bool] $AllDrivers = $false, [hashtable] $Hardware = @{}) {
    Write-Stage 'Windows Update: ricerca dei driver compatibili'
    $session = New-Object -ComObject Microsoft.Update.Session
    $session.ClientApplicationID = 'InfoAzi Cleaner'
    $searcher = $session.CreateUpdateSearcher()
    $searcher.Online = $true
    Write-Host 'Ricerca di driver e firmware compatibili sul servizio Windows Update configurato.'
    $result = $searcher.Search("IsInstalled=0 and IsHidden=0 and Type='Driver'")
    if ($result.ResultCode -ne 2) { throw ('Ricerca Windows Update incompleta (codice {0}).' -f $result.ResultCode) }
    if ($result.Updates.Count -eq 0) { Write-Host 'Windows Update non offre driver o firmware per questo PC.' }
    $drivers = New-Object -ComObject Microsoft.Update.UpdateColl
    $individual = New-Object 'System.Collections.Generic.List[object]'
    foreach ($update in $result.Updates) {
        $kind = Get-DriverType $update
        if ($AllDrivers -and $kind -ne 'Driver') {
            Write-Host ('{0} - {1} (gestito dalla sezione firmware)' -f $kind, $update.Title)
            continue
        }
        $hold = Get-UpdateHold $update $kind $AllDrivers
        if ($hold) { Write-Host ('{0} - {1} ({2})' -f $kind, $update.Title, $hold); continue }
        $hardwareId = [string]$update.DriverHardwareID
        $devices = @($Hardware[$hardwareId] | Select-Object -Unique)
        Write-Host ('{0} - {1}' -f $kind, $update.Title)
        if ($devices.Count) { Write-Host ('  Periferica - {0} · {1}' -f ($devices -join ', '), $hardwareId) }
        if ($kind -eq 'Driver' -and $update.InstallationBehavior.Impact -ne 2) { [void]$drivers.Add($update) }
        else { $individual.Add([pscustomobject]@{ Update=$update; IsFirmware=$kind -eq 'Firmware UEFI' }) }
    }
    if ($ScanOnly) { return }
    $restart = Install-Updates $session $drivers $false $AllDrivers
    foreach ($entry in $individual) {
        if ($restart -or (Test-RebootPending)) {
            Write-Host 'Ulteriori aggiornamenti rimandati fino al riavvio.'
            break
        }
        $single = New-Object -ComObject Microsoft.Update.UpdateColl
        [void]$single.Add($entry.Update)
        $restart = Install-Updates $session $single $entry.IsFirmware $AllDrivers
    }
    Set-Completed 'RicercaDriver'
}

function Get-ComputerManufacturer {
    try { Get-CimInstance -ClassName Win32_ComputerSystem -Property Manufacturer,Model -ErrorAction Stop }
    catch { Write-Host ('Identificazione del PC non disponibile. ' + $_.Exception.Message) }
}

function Get-DriverInventory {
    Write-Stage 'Dispositivi: rilevamento delle periferiche e dei driver'
    $hardware = @{}
    $present = @{}
    $signed = @{}
    $nvidia = @()
    try {
        $devices = @(Get-CimInstance -ClassName Win32_PnPEntity -Property DeviceID,Name,HardwareID,CompatibleID,Present,PNPClass,ConfigManagerErrorCode |
            Where-Object { $_.Present -eq $true -and $_.HardwareID })
        $missing = 0
        foreach ($device in $devices) {
            $present[$device.DeviceID] = $device
            foreach ($id in (@($device.HardwareID) + @($device.CompatibleID))) {
                if ($id) { $hardware[$id] += @($device.Name) }
            }
            if ($device.ConfigManagerErrorCode -eq 28) {
                Write-Host ('Driver mancante - {0} · {1}' -f $device.Name, @($device.HardwareID)[0])
                $missing++
            }
        }
        Write-Host ('Periferiche presenti con ID hardware: {0}. Driver mancanti: {1}.' -f $devices.Count, $missing)
        foreach ($driver in Get-CimInstance Win32_PnPSignedDriver -Property DeviceID,DeviceName,DeviceClass,DriverVersion,DriverDate) {
            if ($driver.DeviceID -and $present.ContainsKey($driver.DeviceID)) { $signed[$driver.DeviceID] = $driver }
        }
        $nvidia = @($signed.Values | Where-Object { $_.DeviceClass -eq 'DISPLAY' -and $_.DeviceID -match '^PCI\\VEN_10DE&DEV_' -and
                $_.DeviceName -match '^(NVIDIA )?GeForce (RTX|GTX) ' })
    } catch { Write-Host ('Inventario delle periferiche incompleto. ' + $_.Exception.Message) }
    return @{ Hardware = $hardware; Present = $present; Nvidia = $nvidia; Signed = $signed }
}

function Test-OemSignature([string] $File, [string[]] $Signers) {
    if (-not (Test-Path -LiteralPath $File -PathType Leaf)) { return $false }
    $current = Get-Item -LiteralPath $File -Force
    if ($current.Attributes -band [IO.FileAttributes]::ReparsePoint) { return $false }
    $parent = $current.Directory
    while ($parent) {
        if ($parent.Attributes -band [IO.FileAttributes]::ReparsePoint) { return $false }
        $parent = $parent.Parent
    }
    $signature = Get-AuthenticodeSignature -LiteralPath $File
    return ($signature.Status -eq 'Valid' -and $signature.SignerCertificate -and $Signers -contains
        $signature.SignerCertificate.GetNameInfo([Security.Cryptography.X509Certificates.X509NameType]::SimpleName, $false))
}

function Find-SignedOemTool([string[]] $Names, [string[]] $Signers) {
    $roots = [Environment]::GetFolderPath('ProgramFiles'), [Environment]::GetFolderPath('ProgramFilesX86') |
        Where-Object { $_ } | Select-Object -Unique
    foreach ($root in $roots) {
        foreach ($name in $Names) {
            $file = Join-Path $root $name
            if (-not (Test-Path -LiteralPath $file -PathType Leaf)) { continue }
            if (Test-OemSignature $file $Signers) { return $file }
            Write-Host ('Firma del produttore non verificata - {0}' -f $file)
        }
    }
}

function New-DriverReportFolder {
    $root = Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'InfoAzi\Cleaner'
    if (-not (Test-Path -LiteralPath $root -PathType Container)) {
        throw 'Installa la suite per avviare la ricerca automatica del produttore.'
    }
    $current = Get-Item -LiteralPath $root -Force
    while ($current) {
        if ($current.Attributes -band [IO.FileAttributes]::ReparsePoint) {
            throw 'Cartella di installazione InfoAzi non adatta al resoconto del produttore.'
        }
        $current = $current.Parent
    }
    $folder = Join-Path $root ('Driver-' + [Guid]::NewGuid().ToString('N'))
    (New-Item -ItemType Directory -Path $folder).FullName
}

function Invoke-OemTool([string] $Program, [string] $Arguments, [string] $Phase) {
    Write-Stage $Phase
    $options = @{
        FilePath=$Program; ArgumentList=$Arguments; WorkingDirectory=[IO.Path]::GetDirectoryName($Program)
        WindowStyle='Hidden'; Wait=$true; PassThru=$true; ErrorAction='Stop'
    }
    $process = Start-Process @options
    try { return $process.ExitCode }
    finally { $process.Dispose() }
}

function Get-ComponentDriverTargets($Inventory) {
    foreach ($device in $Inventory.Present.Values | Sort-Object Name,DeviceID) {
        $driver = $Inventory.Signed[$device.DeviceID]
        $ids = @($device.HardwareID | Where-Object { $_ -match '^(PCI|USB|HDAUDIO|INTELAUDIO|ACPI)\\[A-Z0-9_&\\]{5,120}$' })
        if (-not $ids.Count) { continue }
        $identity = $ids[0]
        $category = $null
        $driverClass = $null
        if ($identity -match '^(HDAUDIO|INTELAUDIO)\\FUNC_01&VEN_' -and ($device.PNPClass -eq 'MEDIA' -or $device.ConfigManagerErrorCode -eq 28)) {
            $category = 'Audio'
            $driverClass = 'MEDIA'
        } elseif ($device.PNPClass -eq 'Net' -or ($device.ConfigManagerErrorCode -eq 28 -and
                    ($device.CompatibleID -match '^PCI\\CC_02' -or $device.Name -match '(Ethernet|Network Controller|Wi-Fi)'))) {
            if ($device.Name -match '(Wi[ -]?Fi|WLAN|Wireless (LAN|Network)|802\.11)' -or
                ($device.CompatibleID -match '^PCI\\CC_0280' -and $device.Name -notmatch '(WWAN|Broadband|Cellular)')) {
                $category = 'Wi-Fi'
            } elseif ($device.Name -match '(Ethernet|GbE|Gigabit Network)' -or $device.CompatibleID -match '^PCI\\CC_0200') {
                $category = 'Ethernet'
            }
            $driverClass = 'Net'
        } elseif ($identity -match '^PCI\\VEN_1022&DEV_17F0' -and ($device.PNPClass -eq 'ComputeAccelerator' -or $device.ConfigManagerErrorCode -eq 28)) {
            $category = 'Chipset'
            $driverClass = 'ComputeAccelerator'
        } elseif ($device.PNPClass -eq 'System' -or $device.ConfigManagerErrorCode -eq 28) {
            if ($identity -match '^ACPI\\(?:VEN_(?:AMDI|INTC)&DEV_[0-9A-F]{4}|(?:AMDI|INTC)[0-9A-F]{4})$' -or
                ($identity -match '^PCI\\VEN_(1022|8086|1002)&DEV_' -and
                    $device.Name -match '(SMBus|GPIO|I2C|Serial IO|AMD PCI$|AMD PSP)')) {
                $category = 'Chipset'
                $driverClass = 'System'
            }
        }
        if (-not $category) { continue }
        $id = $identity -replace '&REV_[0-9A-F]{2,4}$',''
        if ($category -eq 'Chipset' -and $id -match '^PCI\\VEN_(1022|8086|1002)&DEV_' -and $driverClass -eq 'System') {
            $id = $id -replace '&SUBSYS_[0-9A-F]{8}$',''
        }
        if ($ids -notcontains $id -and $device.CompatibleID -notcontains $id) { continue }
        $version = $null
        if (-not [version]::TryParse([string]$driver.DriverVersion, [ref]$version) -and $device.ConfigManagerErrorCode -ne 28) { continue }
        [pscustomobject]@{ Device=$device; Id=$id; Category=$category; Class=$driverClass; Version=$version; Date=$driver.DriverDate }
    }
}

function Get-CatalogRows([string] $Html, [string] $WindowsRelease, $Target) {
    $rows = [regex]::Matches($Html, '(?is)<tr\s+id="(?<id>[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12})_R\d+"[^>]*>.*?</tr>')
    foreach ($row in $rows) {
        $cells = [regex]::Matches($row.Value, '(?is)<td\b[^>]*>(?<text>.*?)</td>')
        if ($cells.Count -ne 8) { continue }
        $product = [Net.WebUtility]::HtmlDecode($cells[2].Groups['text'].Value).Trim()
        $class = $cells[3].Groups['text'].Value.Trim()
        if ($product -notmatch '^Windows 11(?: Client)?(?:,|$)' -or $class -notmatch '^Drivers \(' -or
            $class -match '(Firmware|Video|Extension|Storage|Printing)') { continue }
        $release = [regex]::Match($product, '(?i)version\s+(\d\dH[12])(\s+and later)?')
        $targetRelease = if ($release.Success) { $release.Groups[1].Value.ToUpperInvariant() } else { '' }
        if ($targetRelease -and ($targetRelease -gt $WindowsRelease -or
                ($targetRelease -ne $WindowsRelease -and -not $release.Groups[2].Success))) { continue }
        $version = $null
        if (-not [version]::TryParse($cells[5].Groups['text'].Value.Trim(), [ref]$version) -or
            ($Target.Version -and $version -le $Target.Version)) { continue }
        $name = [Net.WebUtility]::HtmlDecode(([regex]::Replace($cells[1].Groups['text'].Value, '<[^>]+>', '')).Trim())
        if ($name -match '[\r\n]' -or $name.Length -gt 250) { continue }
        [pscustomobject]@{ Id=$row.Groups['id'].Value; Name=$name; Version=$version; Release=$targetRelease }
    }
}

function Get-CatalogPackage($Target, [string] $WindowsRelease) {
    $base = 'https://www.catalog.update.microsoft.com/'
    $page = Invoke-WebRequest -UseBasicParsing -Uri ($base + 'Search.aspx?q=' + [uri]::EscapeDataString($Target.Id)) -TimeoutSec 15 -MaximumRedirection 0
    $candidates = Get-CatalogRows $page.Content $WindowsRelease $Target | Sort-Object Version,Release -Descending | Select-Object -First 6
    foreach ($candidate in $candidates) {
        $details = Invoke-WebRequest -UseBasicParsing -Uri ($base + 'ScopedViewInline.aspx?updateid=' + $candidate.Id) -TimeoutSec 15 -MaximumRedirection 0
        $text = $details.Content
        if ($text -notmatch '(?is)<div id="archDiv">\s*<span[^>]*>[^<]+</span>\s*AMD64\s*</div>') { continue }
        $dateField = [regex]::Match($text, 'id="ScopedViewHandler_versionDate">([^<]+)<')
        $date = [datetime]::MinValue
        if (-not [datetime]::TryParseExact($dateField.Groups[1].Value.Trim(), 'M/d/yyyy',
                [Globalization.CultureInfo]::GetCultureInfo('en-US'), [Globalization.DateTimeStyles]::None, [ref]$date) -or
            ($Target.Date -and $date.Date -lt $Target.Date.Date)) { continue }
        $hardware = [regex]::Match($text, '(?is)<div[^>]*id="driverhwIDs"[^>]*>(?<ids>.*?)id="ScopedViewHandler_labelSupportedUpdateIDs"')
        $hardwareIds = [Net.WebUtility]::HtmlDecode([regex]::Replace($hardware.Groups['ids'].Value, '<[^>]+>', ' ')) -split '\s+'
        $bindingId = @($Target.Device.HardwareID) + @($Target.Id) | Where-Object {
            $_ -and ($_.Equals($Target.Id, [StringComparison]::OrdinalIgnoreCase) -or
                $_.StartsWith(($Target.Id + '&REV_'), [StringComparison]::OrdinalIgnoreCase)) -and $hardwareIds -contains $_
        } | Select-Object -First 1
        if (-not $bindingId) { continue }
        $candidate | Add-Member -NotePropertyName HardwareId -NotePropertyValue $bindingId
        return $candidate
    }
}

function Get-ComponentPackageLink([string] $Id) {
    $entry = @{ size=0; updateID=$Id; uidInfo=$Id }
    $request = @{
        Uri='https://www.catalog.update.microsoft.com/DownloadDialog.aspx'; Method='Post'
        Body=@{ updateIDs=(ConvertTo-Json -InputObject @($entry) -Compress) }
        TimeoutSec=15; MaximumRedirection=0; UseBasicParsing=$true
    }
    $dialog = Invoke-WebRequest @request
    $files = @([regex]::Matches($dialog.Content, '(?i)https://(?:catalog\.s\.download|download)\.windowsupdate\.com/(?:[a-z]/)?msdownload/update/driver/drvs/\d{4}/\d{2}/[0-9a-z_-]+\.cab(?=[''"])') |
        ForEach-Object Value | Select-Object -Unique)
    if ($files.Count -ne 1) { throw 'Collegamento al driver Microsoft non verificato.' }
    return $files[0]
}

function Read-HpCvaSection([string] $Text, [string] $Section) {
    $pattern = '(?im)^\[' + [regex]::Escape($Section) + '\]\s*$(?<body>(?:\r?\n(?!\[)[^\r\n]*)*)'
    $body = [regex]::Match($Text, $pattern).Groups['body'].Value
    $values = @{}
    foreach ($line in ($body -split '\r?\n')) {
        if ($line -match '^\s*([^=]+?)\s*=\s*(.+?)\s*$') { $values[$Matches[1]] = $Matches[2] }
    }
    return $values
}

function Get-HpComponentPackages($Computer, [string] $Release, $Targets) {
    if ($Computer.Manufacturer -notmatch '^(HP|Hewlett-Packard)(\s|$)') { return }
    $board = (Get-CimInstance Win32_BaseBoard -Property Product | Select-Object -First 1).Product
    if ($board -notmatch '^[A-F0-9]{4}$') { return }
    # HP publishes many hardware variants as one SoftPaq. VendorVersion alone is not the Wi-Fi INF version.
    $entries = @(
        @{ Number=172908; Category='Wi-Fi'; Id='PCI\VEN_14C3&DEV_7925'; Version=[version]'5.7.0.5659' }
        @{ Number=172783; Category='Ethernet'; Id='PCI\VEN_10EC&DEV_8125' }
        @{ Number=165566; Category='Audio'; Id='HDAUDIO\FUNC_01&VEN_10EC&DEV_0245' }
        @{ Number=171697; Category='Chipset'; Id='PCI\VEN_1022&DEV_17F0' }
    )
    foreach ($entry in $entries) {
        $devices = @($Targets | Where-Object { $_.Category -eq $entry.Category -and
            $_.Id -match ('^' + [regex]::Escape($entry.Id) + '(?:&|$)') })
        if (-not $devices.Count) { continue }
        $origin = [int]([math]::Floor(($entry.Number - 1) / 500) * 500)
        $url = 'https://ftp.hp.com/pub/softpaq/sp{0}-{1}/sp{2}' -f ($origin+1),($origin+500),$entry.Number
        $page = Invoke-WebRequest -UseBasicParsing -Uri ($url + '.cva') -TimeoutSec 12 -MaximumRedirection 0
        $text = $page.Content
        if ($text -is [byte[]]) { $text = [Text.Encoding]::UTF8.GetString($text) }
        $systems = Read-HpCvaSection $text 'System Information'
        if (-not @($systems.Keys | Where-Object { $_ -match '^SysId\d+$' -and $systems[$_] -eq ('0x' + $board) }).Count) { continue }
        $general = Read-HpCvaSection $text 'General'
        $supported = Read-HpCvaSection $text 'Operating Systems'
        $hardware = Read-HpCvaSection $text 'Devices'
        $meta = Read-HpCvaSection $text 'Softpaq'
        if ($general.Type -ne 'Driver' -or $general.Category -notin 'Driver-Network','Driver-Audio','Driver-Chipset' -or
            $meta.SoftpaqNumber -ne ('sp' + $entry.Number) -or $meta.SoftPaqSHA256 -notmatch '^[0-9A-F]{64}$') { continue }
        $version = $entry.Version
        if (-not $version -and -not [version]::TryParse($general.VendorVersion, [ref]$version)) { continue }
        foreach ($target in $devices) {
            $id = (@($target.Device.HardwareID) + @($target.Id,$entry.Id) | Where-Object {
                $_ -and $hardware.ContainsKey($_) -and ($target.Device.HardwareID -contains $_ -or $target.Device.CompatibleID -contains $_)
            } | Select-Object -First 1)
            if (-not $id) { continue }
            $match = $supported.ContainsKey('W11_' + $Release)
            $status = if ($match) { 'compatibile' } else { 'versione di Windows non indicata da HP' }
            Write-Host ('HP SoftPaq {0} · {1}: {2} ({3}).' -f $entry.Number,$target.Device.Name,$version,$status)
            if (-not $match -or ($target.Version -and $version -le $target.Version)) { continue }
            $driver = $target.PSObject.Copy()
            $driver.Id = $id
            [pscustomobject]@{ Target=$driver; Package=@{ Version=$version; Url=($url + '.exe'); Hash=$meta.SoftPaqSHA256 } }
        }
    }
}

function Find-ComponentInf([string] $Folder, $Target, [version] $Version, [string] $HardwareId = $Target.Id) {
    $classes = @{ Net='4d36e972-e325-11ce-bfc1-08002be10318'; MEDIA='4d36e96c-e325-11ce-bfc1-08002be10318'
        System='4d36e97d-e325-11ce-bfc1-08002be10318'; ComputeAccelerator='f01a9d53-3ff6-48d2-9f97-c8a7004be10c' }
    $hardware = '(?im)^[ \t]*[^=;\r\n]+?=[ \t]*[^;,\r\n]+,[ \t]*' + [regex]::Escape($HardwareId) + '[ \t]*(?:;[^\r\n]*)?\r?$'
    $class = '(?im)^\s*ClassGuid\s*=\s*\{' + $classes[$Target.Class] + '\}\s*$'
    $files = @(foreach ($inf in Get-ChildItem -LiteralPath $Folder -Filter '*.inf' -Recurse -File) {
        $content = Get-Content -LiteralPath $inf.FullName -Raw
        if ($content -notmatch $class -or $content -notmatch $hardware -or
            $content -notmatch '(?im)^\s*DriverVer\s*=\s*[^,\r\n]+,\s*(\d+(?:\.\d+){1,3})' -or
            [version]$Matches[1] -ne $Version) { continue }
        $cat = [regex]::Match($content, '(?im)^\s*CatalogFile(?:\.NTAMD64)?\s*=\s*([A-Za-z0-9_.-]+\.cat)\s*$')
        if ($cat.Success -and (Test-OemSignature (Join-Path $inf.DirectoryName $cat.Groups[1].Value) @('Microsoft Windows Hardware Compatibility Publisher'))) {
            $inf.FullName
        }
    })
    if ($files.Count -eq 1) { return $files[0] }
}

function Get-ActiveDeviceDriverVersion([string] $DeviceId) {
    $property = Get-PnpDeviceProperty -InstanceId $DeviceId -KeyName 'DEVPKEY_Device_DriverVersion' -ErrorAction SilentlyContinue
    return [string]$property.Data
}

function Install-ComponentPackage($Target, $Package) {
    $stage = New-DriverReportFolder
    try {
        $folder = $stage
        if ($Package.Url) {
            $archive = Join-Path $stage 'driver.exe'
            Write-Stage ('HP: download del driver · ' + $Target.Device.Name)
            Invoke-WebRequest -UseBasicParsing -Uri $Package.Url -OutFile $archive -TimeoutSec 600 -MaximumRedirection 0
            if ((Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash -ne $Package.Hash -or
                -not (Test-OemSignature $archive @('HP Inc.', 'HP Inc', 'HP Development Company, L.P.'))) {
                throw 'Firma o impronta del pacchetto HP non verificata.'
            }
            $folder = Join-Path $stage 'HP'
            $code = Invoke-OemTool $archive ('/s /e /f "{0}"' -f $folder) 'HP: estrazione del driver'
            if ($code -notin 0,1168 -or -not (Test-Path -LiteralPath $folder -PathType Container)) {
                throw ('Estrazione del driver non riuscita (codice {0}).' -f $code)
            }
        } else {
            $archive = Join-Path $stage 'driver.cab'
            Write-Stage ('Catalogo Microsoft: download del driver · ' + $Target.Device.Name)
            Invoke-WebRequest -UseBasicParsing -Uri (Get-ComponentPackageLink $Package.Id) -OutFile $archive -TimeoutSec 120 -MaximumRedirection 0
            $code = Invoke-OemTool (Join-Path $native 'tar.exe') ('-xf "{0}" -C "{1}"' -f $archive,$stage) 'Windows: verifica del pacchetto driver'
            if ($code -ne 0) { throw ('Estrazione del driver non riuscita (codice {0}).' -f $code) }
        }
        $bindings = if ($Package.Url) {
            # A SoftPaq can advertise a family ID while the INF targets a particular revision.
            @($Target.Device.HardwareID) + @($Target.Device.CompatibleID | Where-Object {
                $_ -eq $Target.Id -or $_.StartsWith(($Target.Id + '&REV_'), [StringComparison]::OrdinalIgnoreCase)
            })
        } else { $Package.HardwareId }
        $inf = $null
        foreach ($hardwareId in $bindings | Where-Object { $_ } | Select-Object -Unique) {
            $inf = Find-ComponentInf $folder $Target $Package.Version $hardwareId
            if ($inf) { break }
        }
        if (-not $inf) { Write-Host ('Pacchetto scartato: compatibilità o firma non verificata - {0}' -f $Target.Device.Name); return $false }
        if ((Get-PowerStatus).PowerLineStatus -ne 'Online' -or (Test-RebootPending)) { return $false }
        $filter = "DeviceID='" + $Target.Device.DeviceID.Replace('\','\\').Replace("'","\'") + "'"
        $current = Get-CimInstance Win32_PnPSignedDriver -Filter $filter | Select-Object -First 1
        if ([string]$current.DriverVersion -ne [string]$Target.Version) {
            Write-Host ('Il driver è cambiato durante la ricerca - {0}' -f $Target.Device.Name)
            return $false
        }
        $result = Invoke-OemTool (Join-Path $native 'pnputil.exe') ('/add-driver "{0}" /install' -f $inf) ('Windows: installazione del driver · ' + $Target.Device.Name)
        if ($result -eq 3010) { Write-Host ('Riavvio richiesto - {0}' -f $Target.Device.Name); return $true }
        if ($result -ne 0) { throw ('Installazione del driver non riuscita (codice {0}).' -f $result) }
        $after = Get-ActiveDeviceDriverVersion $Target.Device.DeviceID
        if ($after -eq [string]$Package.Version) {
            Write-Host ('Driver aggiornato - {0} · {1}' -f $Target.Device.Name,$Package.Version)
        } else { Write-Host ('Windows non ha confermato il nuovo driver - {0}' -f $Target.Device.Name) }
        return $false
    } finally {
        $resolvedStage = (Resolve-Path -LiteralPath $stage).ProviderPath
        if ($resolvedStage -eq $stage -and (Split-Path -Leaf $stage) -match '^Driver-[a-f0-9]{32}$') {
            Remove-Item -LiteralPath $stage -Recurse -Force -ErrorAction SilentlyContinue
        }
    }
}

function Invoke-ComponentCatalog([bool] $Install, $Inventory, $Computer) {
    $os = Get-CimInstance Win32_OperatingSystem -Property BuildNumber,ProductType
    $cpu = Get-CimInstance Win32_Processor -Property Architecture | Select-Object -First 1
    $release = (Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion' -Name DisplayVersion -ErrorAction SilentlyContinue).DisplayVersion
    if ($os.ProductType -ne 1 -or [int]$os.BuildNumber -lt 22000 -or $cpu.Architecture -ne 9 -or $release -notmatch '^\d{2}H[12]$') { return $false }
    $targets = @(Get-ComponentDriverTargets $Inventory | Group-Object Id,Version | ForEach-Object { $_.Group[0] })
    $hp = @()
    try { $hp = @(Get-HpComponentPackages $Computer $release $targets) }
    catch { Write-Host ('Catalogo HP SoftPaq non disponibile. ' + $_.Exception.Message) }
    $policy = Get-ItemProperty 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate' -ErrorAction SilentlyContinue
    $canUseCatalog = $policy.DoNotConnectToWindowsUpdateInternetLocations -ne 1 -and $policy.ExcludeWUDriversInQualityUpdate -ne 1
    if (-not $canUseCatalog) { Write-Host 'Catalogo Microsoft diretto disattivato dalle impostazioni di Windows Update.' }
    $updates = @(foreach ($target in $targets) {
        $oem = $hp | Where-Object { $_.Target.Device.DeviceID -eq $target.Device.DeviceID } | Select-Object -First 1
        if (-not $canUseCatalog) { if ($oem) { $oem }; continue }
        Write-Stage ('Catalogo Microsoft: ricerca del driver · ' + $target.Device.Name)
        try {
            $package = Get-CatalogPackage $target $release
            $installed = if ($target.Version) { [string]$target.Version } else { '—' }
            if ($oem -and (-not $package -or $oem.Package.Version -ge $package.Version)) { $oem; continue }
            if (-not $package) {
                Write-Host ('{0} · {1}: versione {2}, nessun driver più recente nel catalogo Microsoft.' -f $target.Category,$target.Device.Name,$installed)
                continue
            }
            Write-Host ('{0} · {1}: versione {2}, candidato Microsoft {3}.' -f $target.Category,$target.Device.Name,$installed,$package.Version)
            [pscustomobject]@{ Target=$target; Package=$package }
        } catch {
            Write-Host ('Catalogo Microsoft non disponibile per {0}. {1}' -f $target.Device.Name,$_.Exception.Message)
            if ($oem) { $oem }
        }
    })
    if (-not $Install) { return $false }
    foreach ($update in $updates | Sort-Object { $_.Target.Class -eq 'Net' }) {
        if ((Get-PowerStatus).PowerLineStatus -ne 'Online' -or (Test-RebootPending)) { break }
        try {
            if (Install-ComponentPackage $update.Target $update.Package) { return $true }
        } catch { Write-Host ('Driver rimandato - {0}. {1}' -f $update.Target.Device.Name,$_.Exception.Message) }
    }
    return $false
}

function Get-NvidiaVersion([string] $WindowsVersion) {
    $version = $null
    if (-not [version]::TryParse($WindowsVersion, [ref]$version) -or $version.Revision -lt 0 -or $version.Revision -gt 9999) { return }
    return ([version]::new((($version.Build % 10) * 100 + [Math]::Floor($version.Revision / 100)), ($version.Revision % 100)))
}

function Get-NvidiaPackage($Model, [string] $OsId) {
    $url = 'https://gfwsl.geforce.com/services_toolkit/services/com/nvidia/services/AjaxDriverService.php?func=DriverManualLookup&psid={0}&pfid={1}&osID={2}&languageCode=1033&beta=0&isWHQL=1&dltype=-1&dch=1&upCRD=0&sort1=0&numberOfResults=1'
    $response = Invoke-RestMethod -UseBasicParsing -Uri ($url -f $Model.ParentID,$Model.Value,$OsId) -TimeoutSec 20 -MaximumRedirection 0
    if ($response.Success -ne '1') { return }
    $driver = @($response.IDS)[0].downloadInfo
    $version = [string]$driver.Version
    if ($driver.Success -ne '1' -or $driver.IsWHQL -ne '1' -or $version -notmatch '^\d{3}\.\d{2}$') { return }
    $type = if ($Model.Name -match '\b(Laptop GPU|Notebook)\b') { 'notebook' } else { 'desktop' }
    $fileVersion = [regex]::Escape($version)
    if ($driver.DownloadURL -cnotmatch ('^https://(?:us|international)\.download\.nvidia\.com/Windows/{0}/{0}-{1}-win10-win11-64bit-international-dch-whql\.exe$' -f $fileVersion,$type)) {
        return
    }
    return @{ Version = [version]$version; Url = [string]$driver.DownloadURL; Notebook = $type -eq 'notebook' }
}

function Find-NvidiaInf([string] $Folder, $Device, [version] $Version, [bool] $Notebook) {
    $ids = @($Device.HardwareID | Where-Object { $_ -match '^PCI\\VEN_10DE&DEV_[0-9A-F]{4}&SUBSYS_[0-9A-F]{8}(?:&REV_[0-9A-F]{2})?$' } |
        ForEach-Object { $_ -replace '&REV_[0-9A-F]{2}$', '' } | Select-Object -Unique)
    if (-not $Notebook) {
        $ids += @($Device.HardwareID | Where-Object { $_ -match '^PCI\\VEN_10DE&DEV_[0-9A-F]{4}$' })
    }
    foreach ($id in $ids) {
        $pattern = '(?im)^\s*%[^%\r\n]+%\s*=\s*[^,\r\n]+,\s*' + [regex]::Escape($id) + '\s*(?:;[^\r\n]*)?$'
        $matchesForId = @(foreach ($inf in Get-ChildItem -LiteralPath $Folder -Filter 'nv*.inf' -File) {
            $content = Get-Content -LiteralPath $inf.FullName -Raw
            if ($content -match '(?im)^\s*DriverVer\s*=\s*[^,\r\n]+,\s*([\d.]+)' -and
                (Get-NvidiaVersion $Matches[1]) -eq $Version -and $content -match $pattern) { $inf.FullName }
        })
        if ($matchesForId.Count -gt 1) { return }
        if ($matchesForId.Count -eq 1) { return $matchesForId[0] }
    }
}

function Install-NvidiaPackage($Package, $Device, [string] $DeviceId, [version] $Previous) {
    if ((Get-PowerStatus).PowerLineStatus -ne 'Online' -or (Test-RebootPending)) { return $false }
    $tar = Join-Path $native 'tar.exe'
    if (-not (Test-Path -LiteralPath $tar -PathType Leaf)) { throw 'Estrazione dei driver NVIDIA non disponibile su questa versione di Windows.' }
    $stage = New-DriverReportFolder
    try {
        if ([IO.DriveInfo]::new([IO.Path]::GetPathRoot($stage)).AvailableFreeSpace -lt 6GB) {
            throw 'Servono almeno 6 GB liberi per preparare il driver NVIDIA.'
        }
        $file = Join-Path $stage 'nvidia-driver.exe'
        Write-Stage 'NVIDIA: download del driver grafico verificato'
        Invoke-WebRequest -UseBasicParsing -Uri $Package.Url -OutFile $file -TimeoutSec 900 -MaximumRedirection 0
        if (-not (Test-OemSignature $file @('NVIDIA Corporation'))) { throw 'Firma del pacchetto NVIDIA non verificata.' }
        $code = Invoke-OemTool $tar ('-xf "{0}" -C "{1}" Display.Driver' -f $file,$stage) 'NVIDIA: estrazione e verifica del driver'
        if ($code -ne 0) { throw ('Estrazione NVIDIA non riuscita (codice {0}).' -f $code) }
        $inf = Find-NvidiaInf (Join-Path $stage 'Display.Driver') $Device $Package.Version $Package.Notebook
        if (-not $inf) { Write-Host 'Il pacchetto NVIDIA non contiene un driver univoco per questa periferica.'; return $false }
        $catalog = Select-String -LiteralPath $inf -Pattern '^\s*CatalogFile\s*=\s*([A-Za-z0-9_.-]+\.cat)\s*$' |
            Select-Object -First 1
        if (-not $catalog) { throw 'Firma del catalogo driver NVIDIA non verificata.' }
        $catalogPath = Join-Path (Split-Path -Parent $inf) $catalog.Matches[0].Groups[1].Value
        if (-not (Test-OemSignature $catalogPath @('Microsoft Windows Hardware Compatibility Publisher'))) {
            throw 'Firma del catalogo driver NVIDIA non verificata.'
        }
        if ((Get-PowerStatus).PowerLineStatus -ne 'Online' -or (Test-RebootPending)) { return $false }
        $current = Get-CimInstance -ClassName Win32_PnPSignedDriver -Filter "DeviceClass = 'DISPLAY'" |
            Where-Object DeviceID -eq $DeviceId | Select-Object -First 1
        if (-not $current -or (Get-NvidiaVersion $current.DriverVersion) -ne $Previous) { return $false }
        $code = Invoke-OemTool (Join-Path $native 'pnputil.exe') ('/add-driver "{0}" /install' -f $inf) 'NVIDIA: installazione del driver compatibile'
        if ($code -eq 3010) {
            Write-Host "Il driver NVIDIA richiede un riavvio per completare l’installazione."
            return $true
        }
        if ($code -ne 0) { throw ('Installazione NVIDIA non riuscita (codice {0}).' -f $code) }
        if ((Get-NvidiaVersion (Get-ActiveDeviceDriverVersion $DeviceId)) -eq $Package.Version) {
            Write-Host ('Driver grafico NVIDIA installato - {0}' -f $Package.Version)
        } else { Write-Host 'Windows non ha confermato il nuovo driver NVIDIA.' }
        return $false
    } finally {
        $resolvedStage = (Resolve-Path -LiteralPath $stage).ProviderPath
        if ($resolvedStage -eq $stage -and (Split-Path -Leaf $stage) -match '^Driver-[a-f0-9]{32}$') {
            Remove-Item -LiteralPath $stage -Recurse -Force -ErrorAction SilentlyContinue
        }
    }
}

function Invoke-NvidiaDrivers([bool] $Install, $Inventory) {
    if ($Inventory.Nvidia.Count -eq 0) { return $false }
    $os = Get-CimInstance -ClassName Win32_OperatingSystem -Property BuildNumber,ProductType
    $cpu = Get-CimInstance -ClassName Win32_Processor -Property Architecture | Select-Object -First 1
    if ($os.ProductType -ne 1 -or [int]$os.BuildNumber -lt 19041 -or $cpu.Architecture -ne 9) { return $false }
    $osId = if ([int]$os.BuildNumber -ge 22000) { '135' } else { '57' }
    Write-Stage 'NVIDIA: ricerca nel catalogo ufficiale GeForce'
    $models = Invoke-RestMethod -UseBasicParsing -Uri 'https://www.nvidia.com/Download/API/lookupValueSearch.aspx?TypeID=3' -TimeoutSec 20 -MaximumRedirection 0
    foreach ($device in $Inventory.Nvidia) {
        $name = $device.DeviceName -replace '^NVIDIA ', ''
        $model = @($models.LookupValueSearch.LookupValues.LookupValue | Where-Object {
            ($_.Name -replace '^NVIDIA ', '') -eq $name -and $_.ParentID -match '^\d{1,5}$' -and $_.Value -match '^\d{1,5}$'
        })
        $installed = Get-NvidiaVersion $device.DriverVersion
        if ($model.Count -ne 1 -or -not $installed) { continue }
        $package = Get-NvidiaPackage $model[0] $osId
        if (-not $package) { Write-Host ('Catalogo NVIDIA: nessun pacchetto verificato - {0}' -f $name); continue }
        Write-Host ('NVIDIA - {0}: installato {1}, catalogo {2}' -f $name,$installed,$package.Version)
        if ($Install -and $package.Version -gt $installed -and
            (Install-NvidiaPackage $package $Inventory.Present[$device.DeviceID] $device.DeviceID $installed)) { return $true }
    }
    return $false
}

function Get-HpAssistantDownload([string] $Page) {
    $pattern = '(?i)href\s*=\s*"(?<url>https://hpia\.hpcloud\.hp\.com/downloads/hpia/hp-hpia-\d+(?:\.\d+){2,3}\.exe)"'
    $links = @([regex]::Matches($Page, $pattern) | ForEach-Object { $_.Groups['url'].Value } | Select-Object -Unique)
    if ($links.Count -ne 1) { throw 'Collegamento HP Image Assistant non riconosciuto nella pagina ufficiale.' }
    return $links[0]
}

function Get-HpImageAssistant([string[]] $Signers) {
    $stage = New-DriverReportFolder
    $cache = Join-Path (Split-Path -Parent $stage) 'HP Image Assistant'
    $cached = Join-Path $cache 'HPImageAssistant.exe'
    if (Test-OemSignature $cached $Signers) { return $cached }
    if (Test-Path -LiteralPath $cache) { throw 'Copia locale di HP Image Assistant non verificata.' }
    Write-Stage 'HP: download di HP Image Assistant dal sito ufficiale'
    $page = Invoke-WebRequest -UseBasicParsing -Uri 'https://ftp.hp.com/pub/caps-softpaq/cmit/HPIA.html' -TimeoutSec 30 -MaximumRedirection 0
    $url = Get-HpAssistantDownload $page.Content
    $package = Join-Path $stage 'hp-image-assistant.exe'
    Invoke-WebRequest -UseBasicParsing -Uri $url -OutFile $package -TimeoutSec 60 -MaximumRedirection 0
    if (-not (Test-OemSignature $package $Signers)) { throw 'Firma del pacchetto HP Image Assistant non verificata.' }
    if ((Get-PowerStatus).PowerLineStatus -ne 'Online' -or (Test-RebootPending)) { return }
    $unpacked = Join-Path $stage 'HPIA'
    $code = Invoke-OemTool $package ('/s /e /f "{0}"' -f $unpacked) 'HP: preparazione di HP Image Assistant'
    if ($code -notin 0,1168 -or -not (Test-OemSignature (Join-Path $unpacked 'HPImageAssistant.exe') $Signers)) {
        throw ('Estrazione o firma di HP Image Assistant non verificata (codice {0}).' -f $code)
    }
    [IO.Directory]::Move($unpacked, $cache)
    if (-not (Test-OemSignature $cached $Signers)) { throw "Firma dello strumento HP non verificata dopo l’estrazione." }
    return $cached
}

function Invoke-OemDrivers([bool] $Install, $Computer) {
    if ($null -eq $computer) { return $false }
    Write-Host ('Produttore e modello - {0} {1}' -f $computer.Manufacturer, $computer.Model)
    if ($computer.Manufacturer -match '^Dell(\s|$)') {
        $tool = Find-SignedOemTool @('Dell\CommandUpdate\dcu-cli.exe') @('Dell Inc.', 'Dell Inc', 'Dell Technologies Inc.')
        $vendor = 'Dell Command | Update'
    } elseif ($computer.Manufacturer -match '^(HP|Hewlett-Packard)(\s|$)') {
        if ($computer.Model -match '(?i)\b(OMEN|Victus|Pavilion|ENVY|Spectre|Presario)\b') {
            Write-Host 'Per i driver specifici di questo modello HP, il pulsante Produttore apre HP Support Assistant.'
            return $false
        }
        $names = @('InfoAzi\Cleaner\HP Image Assistant\HPImageAssistant.exe', 'HP\HP Image Assistant\HPImageAssistant.exe',
            'HP\HPIA\HPImageAssistant.exe', 'HPImageAssistant\HPImageAssistant.exe')
        $hpSigners = @('HP Inc.', 'HP Inc', 'HP Development Company, L.P.', 'Hewlett-Packard Company')
        $tool = Find-SignedOemTool $names $hpSigners
        if (-not $tool -and $Install -and $computer.Model -match '(?i)\b(Elite\w*|Pro(Book|Desk|One|Mini|Tower|SFF|Studio)\w*|ZBook\w*|Z\d+\b.*Workstation|Z\d+\s+Tower)\b') {
            $tool = Get-HpImageAssistant $hpSigners
        }
        $vendor = 'HP Image Assistant'
    } elseif ($computer.Manufacturer -match '^Lenovo(\s|$)') {
        return $false
    } else {
        Write-Host 'Per questo modello la ricerca del produttore si avvia dal pulsante Produttore.'
        return $false
    }
    if (-not $tool) {
        Write-Host ('Strumento OEM non trovato - {0}. Apri il supporto ufficiale dal pulsante Produttore.' -f $vendor)
        return $false
    }
    $report = New-DriverReportFolder
    Write-Host ('Resoconto OEM - {0}' -f $report)
    if ($vendor -eq 'Dell Command | Update') {
        $scanArguments = '/scan -updateType=driver -silent -report="{0}" -outputLog="{0}\scan.log"' -f $report
        $scan = Invoke-OemTool $tool $scanArguments 'Dell: ricerca online e verifica di compatibilità'
        Write-Host ('Ricerca Dell terminata (codice {0}).' -f $scan)
        if ($scan -eq 500) { Write-Host 'Dell non offre driver applicabili per questo PC.'; return $false }
        if ($scan -eq 1 -or $scan -eq 5) { return $true }
        if (-not $Install -or $scan -ne 0) { return $false }
        if ((Get-PowerStatus).PowerLineStatus -ne 'Online' -or (Test-RebootPending)) { return $false }
        $arguments = '/applyUpdates -updateType=driver -silent -reboot=disable -outputLog="{0}\install.log"' -f $report
        $code = Invoke-OemTool $tool $arguments 'Dell: download e installazione dei driver'
        Write-Host ('Installazione Dell terminata (codice {0}).' -f $code)
        return ($code -eq 1 -or $code -eq 5)
    }

    $parameters = '/Operation:Analyze /Category:Drivers /Selection:All /Silent /ReportFolder:"{0}" /SoftPaqDownloadFolder:"{0}\SoftPaqs"' -f $report
    $scan = Invoke-OemTool $tool ($parameters + ' /Action:List') 'HP: ricerca online e verifica di compatibilità'
    Write-Host ('Ricerca HP terminata (codice {0}).' -f $scan)
    if ($scan -eq 256 -or $scan -eq 257) { Write-Host 'HP non offre driver applicabili per questo PC.'; return $false }
    if (-not $Install -or $scan -ne 0) { return $false }
    if ((Get-PowerStatus).PowerLineStatus -ne 'Online' -or (Test-RebootPending)) { return $false }
    $code = Invoke-OemTool $tool ($parameters + ' /Action:Install /AutoCleanup') 'HP: download e installazione dei driver'
    Write-Host ('Installazione HP terminata (codice {0}).' -f $code)
    if ($code -eq 3011) { Write-Host 'Alcuni driver HP richiedono installazione manuale.' }
    return ($code -eq 3010)
}

function Invoke-LenovoDrivers([bool] $Install) {
    $tool = Find-SignedOemTool @('Lenovo\SUHelper\SUHelper.exe') @('Lenovo', 'Lenovo Group Limited', 'Lenovo (Beijing) Limited')
    if (-not $tool) { Write-Host 'Per il catalogo Lenovo serve Commercial Vantage con SU Helper. Apri il pulsante Produttore.'; return }
    if (-not $Install) { Write-Host 'Il catalogo Lenovo può eseguire il controllo e il download nella sessione Aggiorna tutti i driver.'; return }
    if ((Get-PowerStatus).PowerLineStatus -ne 'Online' -or (Test-RebootPending)) { return }
    # The helper starts a separate session. Restrict its scope and report the handoff, not installation success.
    $result = Invoke-OemTool $tool '-autoupdate -packagetype 2 -reboottype 0' 'Lenovo: ricerca e installazione dei driver compatibili'
    if ($result -eq 0) { Write-Host 'Ricerca e installazione affidate a Lenovo Commercial Vantage. Il risultato è disponibile nella cronologia Lenovo.' }
    else { Write-Host ('Sessione driver Lenovo non avviata (codice {0}).' -f $result) }
}

function Invoke-DriverSources([bool] $Install, [bool] $AllDrivers = $true) {
    $inventory = Get-DriverInventory
    $computer = Get-ComputerManufacturer
    $restart = $false
    try { $restart = Invoke-OemDrivers $Install $computer }
    catch { Write-Host ('Canale del produttore non disponibile. ' + $_.Exception.Message) }
    if (-not ($Install -and ($restart -or (Test-RebootPending)))) {
        try { $restart = Invoke-ComponentCatalog $Install $inventory $computer }
        catch { Write-Host ('Controllo dei cataloghi dei componenti non disponibile. ' + $_.Exception.Message) }
    }
    if (-not ($Install -and ($restart -or (Test-RebootPending)))) {
        try { $restart = Invoke-NvidiaDrivers $Install $inventory }
        catch { Write-Host ('Canale NVIDIA non disponibile. ' + $_.Exception.Message) }
    }
    if ($Install -and ($restart -or (Test-RebootPending))) {
        Write-Host 'Riavvia Windows prima di proseguire con gli aggiornamenti dei driver.'
        return
    }
    if ($computer.Manufacturer -match '^Lenovo(\s|$)') {
        try { Invoke-DriverUpdates (-not $Install) ($Install -and $AllDrivers) $inventory.Hardware }
        finally { Invoke-LenovoDrivers $Install }
    } else {
        Invoke-DriverUpdates (-not $Install) ($Install -and $AllDrivers) $inventory.Hardware
    }
}

function Accept-DriverTerms($Update) {
    if (-not $Update.EulaAccepted) { $null = $Update.AcceptEula() }
    return $Update.EulaAccepted
}

function Install-Updates($Session, $Updates, [bool] $IsFirmware, [bool] $AcceptTerms = $false) {
    if ($Updates.Count -eq 0) { return }
    if ((Get-PowerStatus).PowerLineStatus -ne 'Online' -or (Test-RebootPending)) {
        Write-Host 'Aggiornamento rimandato. Controlla alimentazione e riavvio in Windows Update.'
        return
    }
    if ($IsFirmware) {
        $hold = Get-FirmwareHold
        if ($hold) { Write-Host ('Firmware rimandato - ' + $hold); return }
    }
    if ($AcceptTerms -and -not $IsFirmware) {
        Write-Stage 'Windows Update: approvazione delle condizioni dei driver'
        $approved = New-Object -ComObject Microsoft.Update.UpdateColl
        foreach ($update in $Updates) {
            try {
                if (-not (Accept-DriverTerms $update)) { throw "Windows Update non ha confermato l’accettazione." }
                [void]$approved.Add($update)
            } catch { Write-Host ('Driver saltato - {0} ({1})' -f $update.Title, $_.Exception.Message) }
        }
        if ($approved.Count -eq 0) { return }
        $Updates = $approved
    }
    $downloader = $Session.CreateUpdateDownloader()
    $downloader.Updates = $Updates
    Write-Stage 'Windows Update: download degli aggiornamenti'
    $download = $downloader.Download()
    $ready = New-Object -ComObject Microsoft.Update.UpdateColl
    for ($index = 0; $index -lt $Updates.Count; $index++) {
        $update = $Updates.Item($index)
        if ($update.IsDownloaded) { [void]$ready.Add($update); continue }
        Write-Host ('Download non completato - {0} (codice {1})' -f $update.Title, $download.GetUpdateResult($index).HResult)
    }
    if ($ready.Count -eq 0) { return }
    if ((Get-PowerStatus).PowerLineStatus -ne 'Online' -or (Test-RebootPending)) {
        Write-Host 'Installazione rimandata dopo il download.'
        return
    }
    if ($IsFirmware) {
        $hold = Get-FirmwareHold
        if ($hold) { Write-Host ('Firmware rimandato - ' + $hold); return }
    }
    $installer = $Session.CreateUpdateInstaller()
    $installer.Updates = $ready
    $installer.AllowSourcePrompts = $false
    $installer.ForceQuiet = $true
    if ($installer.IsBusy -or $installer.RebootRequiredBeforeInstallation) {
        Write-Host 'Windows Update è occupato o in attesa di riavvio.'
        return
    }
    Write-Stage 'Windows Update: installazione degli aggiornamenti'
    $result = $installer.Install()
    for ($index = 0; $index -lt $ready.Count; $index++) {
        $item = $result.GetUpdateResult($index)
        $title = $ready.Item($index).Title
        if ($item.ResultCode -eq 2) { Write-Host ('Installato tramite Windows Update - ' + $title) }
        else { Write-Host ('Completamento da verificare in Windows Update - {0} (codice {1}, HRESULT {2})' -f $title, $item.ResultCode, $item.HResult) }
    }
    if ($result.RebootRequired) {
        Write-Host 'Windows Update richiede un riavvio per completare gli aggiornamenti.'
        return $true
    }
}

if ($Modo -eq 'Definizioni') { return }
$mutex = [Threading.Mutex]::new($false, 'Global\InfoAziCleanerManutenzioneWindows')
$owned = $false
try {
    try { $owned = $mutex.WaitOne(0) } catch [Threading.AbandonedMutexException] { $owned = $true }
    if (-not $owned) { Write-Host 'Una manutenzione InfoAzi è già in corso.'; return }
    if ($Modo -eq 'Controlla') { Invoke-DriverSources $false; return }
    if ($Modo -in @('AggiornaDriver', 'DriverAutomatici')) {
        if ((Get-PowerStatus).PowerLineStatus -ne 'Online') { Write-Host 'Collega il PC alla corrente per aggiornare i driver.'; return }
        if (Test-RebootPending) { Write-Host 'Riavvia Windows prima di aggiornare i driver.'; return }
        Write-Stage 'Protezione sistema: verifica del punto di ripristino'
        try { $null = Confirm-RestorePoint }
        catch { Write-Host ('Driver rimandati. Punto di ripristino non verificato. ' + $_.Exception.Message); return }
        Invoke-DriverSources $true
        return
    }
    $manual = $Modo -in @('Manutenzione', 'AggiornamentiOneClick')
    $restoreReady = $false
    Write-Stage 'Protezione sistema: verifica del punto di ripristino'
    try { $restoreReady = Confirm-RestorePoint } catch { Write-Host ('Ripristino - ' + $_.Exception.Message) }
    if (-not $manual) { return }
    $driverInterval = if ($manual) { 1.0 / 6 } else { 24 }
    $scanDrivers = Test-Due 'RicercaDriver' $driverInterval
    if ((Get-PowerStatus).PowerLineStatus -ne 'Online') {
        Write-Host 'Manutenzione e installazione rimandate. Collega il PC alla corrente.'
        return
    }
    if (Test-RebootPending) { Write-Host 'Riavvia Windows prima di eseguire la manutenzione.'; return }
    if (-not $restoreReady) {
        Write-Host 'Riparazione e installazione tramite Windows Update rinviate. Serve un punto di ripristino verificato.'
        if ($manual -or (Test-Due 'ControlloSoloLetturaDriver' 24)) {
            Invoke-DriverSources $false
            Set-Completed 'ControlloSoloLetturaDriver'
        }
        return
    }
    try { Invoke-WindowsMaintenance $manual ($Modo -ne 'AggiornamentiOneClick') } catch { Write-Host ('Manutenzione Windows - ' + $_.Exception.Message) }
    if ($scanDrivers -and -not (Test-RebootPending)) { Invoke-DriverSources $true $false }
    elseif ($manual -and -not $scanDrivers) { Write-Host 'La ricerca driver è già stata completata negli ultimi dieci minuti.' }
} finally {
    if ($owned) { $mutex.ReleaseMutex() }
    $mutex.Dispose()
}
