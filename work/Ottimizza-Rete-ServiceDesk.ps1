# SPDX-License-Identifier: MPL-2.0

[CmdletBinding(SupportsShouldProcess)]
param([ValidateSet('Stato','Applica','Ripristina')][string] $Azione = 'Stato')

$ErrorActionPreference = 'Stop'
$journal = 'HKLM:\SOFTWARE\InfoAzi\Cleaner\PrestazioniRete'
$wifiGroup = '19cbb8fa-5279-450e-9fac-8a3d5fedd0c1'
$wifiSetting = '12bbebe6-58d6-4636-95bb-3217ef867c1a'
$power = Join-Path ([Environment]::SystemDirectory) 'powercfg.exe'
$tcpLevels = @('Disabled','HighlyRestricted','Restricted','Normal','Experimental')

function Write-Stage([string] $Message) {
    [Console]::WriteLine('INFOAZI-FASE ' + $Message)
}

function Save-Baseline([string] $Path, [hashtable] $Values) {
    if (Test-Path -LiteralPath $Path) { return }
    [void](New-Item -Path $Path -Force)
    foreach ($pair in $Values.GetEnumerator()) { Set-ItemProperty -LiteralPath $Path -Name $pair.Key -Value $pair.Value }
}

function Read-WifiPower {
    $scheme = [regex]::Match((& $power /getactivescheme | Out-String), '(?i)\b[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12}\b')
    if ($LASTEXITCODE -ne 0 -or -not $scheme.Success) { return }
    $query = & $power /query $scheme.Value $wifiGroup $wifiSetting | Out-String
    if ($LASTEXITCODE -ne 0) { return }
    $indices = [regex]::Matches($query, '(?im):\s*0x([0-9a-f]{8})[ \t]*\r?$')
    if ($indices.Count -ne 2) { return }
    $ac = [Convert]::ToInt32($indices[0].Groups[1].Value,16)
    $dc = [Convert]::ToInt32($indices[1].Groups[1].Value,16)
    if ($ac -in 0..3 -and $dc -in 0..3) { return @{ Scheme=$scheme.Value; Ac=$ac; Dc=$dc } }
}

function Set-WifiPower($Current, [int] $Ac, [int] $Dc) {
    $observed = Read-WifiPower
    if (-not $observed -or $observed.Scheme -ne $Current.Scheme) { throw 'Il profilo energetico attivo è cambiato.' }
    foreach ($item in @(@{ Flag='/setacvalueindex'; Value=$Ac }, @{ Flag='/setdcvalueindex'; Value=$Dc })) {
        & $power $item.Flag $Current.Scheme $wifiGroup $wifiSetting $item.Value | Out-Null
        if ($LASTEXITCODE -ne 0) { throw 'Windows non ha accettato il profilo Wi-Fi.' }
    }
    if ((Read-WifiPower).Scheme -eq $Current.Scheme) {
        & $power /setactive $Current.Scheme | Out-Null
        if ($LASTEXITCODE -ne 0) { throw 'Windows non ha applicato il profilo Wi-Fi.' }
    }
}

function Sync-Tcp {
    Write-Stage 'Rete: controllo della ricezione TCP'
    $setting = Get-NetTCPSetting -SettingName Internet
    $current = [string]$setting.AutoTuningLevelLocal
    $path = Join-Path $journal 'TcpInternet'
    $saved = Get-ItemProperty -LiteralPath $path -ErrorAction SilentlyContinue
    if ($setting.AutoTuningLevelGroupPolicy -ne 'NotConfigured' -or $current -notin $tcpLevels) {
        Write-Output 'Ricezione TCP: impostazione gestita da Windows o non disponibile.'
        return
    }
    if ($Azione -eq 'Applica' -and $current -ne 'Normal' -and $PSCmdlet.ShouldProcess('Internet TCP', 'Set receive window autotuning to Normal')) {
        Save-Baseline $path @{ Previous=$current }
        Set-NetTCPSetting -SettingName Internet -AutoTuningLevelLocal Normal
    } elseif ($Azione -eq 'Ripristina' -and $saved -and $saved.Previous -in $tcpLevels -and
        $PSCmdlet.ShouldProcess('Internet TCP', 'Restore receive window autotuning')) {
        if ($current -eq 'Normal') { Set-NetTCPSetting -SettingName Internet -AutoTuningLevelLocal $saved.Previous }
        Remove-Item -LiteralPath $path
    }
    Write-Output ('Adattamento ricezione TCP: {0}.' -f (Get-NetTCPSetting -SettingName Internet).AutoTuningLevelLocal)
}

function Sync-Ethernet($Adapter) {
    Write-Stage ('Rete: controllo Ethernet · ' + $Adapter.Name)
    $rss = Get-NetAdapterRss -ErrorAction SilentlyContinue | Where-Object Name -eq $Adapter.Name | Select-Object -First 1
    if (-not $rss) { Write-Output ('{0}: distribuzione del carico RSS non disponibile.' -f $Adapter.Name); return }
    $path = Join-Path $journal ('Rss-' + ([guid]$Adapter.InterfaceGuid).ToString('D'))
    $saved = Get-ItemProperty -LiteralPath $path -ErrorAction SilentlyContinue
    if ($Azione -eq 'Applica' -and -not $rss.Enabled -and $PSCmdlet.ShouldProcess($Adapter.Name, 'Enable RSS without restarting the adapter')) {
        Save-Baseline $path @{ Enabled=0 }
        Enable-NetAdapterRss -InputObject $rss -NoRestart
    } elseif ($Azione -eq 'Ripristina' -and $saved -and $saved.Enabled -eq 0 -and
        $PSCmdlet.ShouldProcess($Adapter.Name, 'Restore RSS without restarting the adapter')) {
        if ($rss.Enabled) { Disable-NetAdapterRss -InputObject $rss -NoRestart }
        Remove-Item -LiteralPath $path
    }
    $after = Get-NetAdapterRss -ErrorAction SilentlyContinue | Where-Object Name -eq $Adapter.Name | Select-Object -First 1
    if ($after) { Write-Output ('{0}: RSS {1}.' -f $Adapter.Name,$after.Enabled) }
}

function Sync-Wifi {
    Write-Stage 'Rete: profilo prestazioni Wi-Fi'
    $policy = Get-ItemProperty -LiteralPath ('HKLM:\SOFTWARE\Policies\Microsoft\Power\PowerSettings\' + $wifiSetting) -ErrorAction SilentlyContinue
    if ($policy -and ($policy.PSObject.Properties['ACSettingIndex'] -or $policy.PSObject.Properties['DCSettingIndex'])) {
        Write-Output 'Prestazioni Wi-Fi: profilo gestito da un criterio di Windows.'
        return
    }
    $current = Read-WifiPower
    if (-not $current) { Write-Output 'Prestazioni Wi-Fi: regolazione non esposta dal profilo attivo.'; return }
    $path = Join-Path $journal ('Wifi-' + $current.Scheme)
    $saved = Get-ItemProperty -LiteralPath $path -ErrorAction SilentlyContinue
    if ($Azione -eq 'Applica' -and ($current.Ac -ne 0 -or $current.Dc -ne 0) -and
        $PSCmdlet.ShouldProcess($current.Scheme, 'Apply maximum Wi-Fi performance')) {
        Save-Baseline $path @{ Ac=$current.Ac; Dc=$current.Dc }
        try { Set-WifiPower $current 0 0 }
        catch {
            $failure = $_
            try { Set-WifiPower $current $current.Ac $current.Dc } catch { }
            throw $failure
        }
    } elseif ($Azione -eq 'Ripristina' -and $saved -and $saved.Ac -in 0..3 -and $saved.Dc -in 0..3 -and
        $PSCmdlet.ShouldProcess($current.Scheme, 'Restore the previous Wi-Fi power settings')) {
        $ac = if ($current.Ac -eq 0) { $saved.Ac } else { $current.Ac }
        $dc = if ($current.Dc -eq 0) { $saved.Dc } else { $current.Dc }
        if ($ac -ne $current.Ac -or $dc -ne $current.Dc) { Set-WifiPower $current $ac $dc }
        Remove-Item -LiteralPath $path
    }
    $observed = Read-WifiPower
    if ($observed -and $observed.Scheme -eq $current.Scheme) {
        $labels = @('prestazioni massime','risparmio minimo','risparmio medio','risparmio massimo')
        Write-Output ('Wi-Fi: {0} con alimentatore, {1} a batteria.' -f $labels[$observed.Ac],$labels[$observed.Dc])
    }
}

$mutex = [Threading.Mutex]::new($false,'Global\InfoAziNetworkPerformance')
$owned = $false
try {
    try { $owned = $mutex.WaitOne(0) } catch [Threading.AbandonedMutexException] { $owned = $true }
    if (-not $owned) { Write-Output "Un’ottimizzazione di rete è già in corso."; return }
    $adapters = @(Get-NetAdapter -Physical | Where-Object { $_.InterfaceType -in 6,71 -and $_.Status -notin 'Disabled','Not Present' })
    if (-not $adapters.Count) { Write-Output 'Nessuna scheda Ethernet o Wi-Fi rilevata.'; return }
    foreach ($adapter in $adapters) {
        $kind = if ($adapter.InterfaceType -eq 6) { 'Ethernet' } else { 'Wi-Fi' }
        $link = if ($adapter.Status -eq 'Up') { $adapter.LinkSpeed } else { 'scollegata' }
        Write-Output ('{0} · {1}: {2}.' -f $kind,$adapter.Name,$link)
    }
    try { Sync-Tcp } catch { Write-Output ('Ricezione TCP non configurabile. ' + $_.Exception.Message) }
    foreach ($adapter in $adapters | Where-Object InterfaceType -eq 6) {
        try { Sync-Ethernet $adapter } catch { Write-Output ('RSS non configurabile per {0}. {1}' -f $adapter.Name,$_.Exception.Message) }
    }
    if ($adapters.InterfaceType -contains 71) {
        try { Sync-Wifi } catch { Write-Output ('Prestazioni Wi-Fi non configurabili. ' + $_.Exception.Message) }
    }
} finally {
    if ($owned) { $mutex.ReleaseMutex() }
    $mutex.Dispose()
}
