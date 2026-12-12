# SPDX-License-Identifier: MPL-2.0

[CmdletBinding(SupportsShouldProcess)]
param(
    [ValidateSet('Stato', 'Applica')][string]$Azione = 'Stato',
    [switch]$English
)

$ErrorActionPreference = 'Stop'
$journal = 'HKLM:\SOFTWARE\InfoAzi\Cleaner\EthernetPreference'

function Get-WifiMetric([long]$WiredCost, [long]$RouteMetric, [long]$OriginalMetric) {
    # Windows compares the sum of the route and interface metrics for the same prefix.
    if ($OriginalMetric + $RouteMetric -le $WiredCost) {
        return [uint32][Math]::Min([uint32]::MaxValue, $WiredCost - $RouteMetric + 10)
    }
}

function Restore-Metric($Row, $Record) {
    $prior = @{
        InterfaceIndex = $Row.Index
        AddressFamily = $Row.Family
    }
    if ($Record.PSObject.Properties['AppliedMetric']) { $prior.PolicyStore = 'ActiveStore' }
    if ($Record.AutomaticMetric -eq 'Enabled') { Set-NetIPInterface @prior -AutomaticMetric Enabled }
    else { Set-NetIPInterface @prior -InterfaceMetric $Record.InterfaceMetric }
}

$adapters = @(Get-NetAdapter -Physical | Where-Object {
    $_.InterfaceType -in 6, 71 -and $_.Status -notin 'Not Present', 'Disabled'
})
$rows = @()
if ($adapters.Count -gt 0) {
    $indices = @($adapters.InterfaceIndex)
    $byIndex = @{}
    foreach ($adapter in $adapters) { $byIndex[[int]$adapter.InterfaceIndex] = $adapter }
    $profiles = @{}
    foreach ($profile in @(Get-NetConnectionProfile -ErrorAction SilentlyContinue)) {
        $profiles[[int]$profile.InterfaceIndex] = $profile
    }
    $defaultRoutes = @{}
    foreach ($route in @(Get-NetRoute -PolicyStore ActiveStore -DestinationPrefix @('0.0.0.0/0', '::/0') -ErrorAction SilentlyContinue)) {
        if ($route.State -ne 'Alive') { continue }
        $key = "$($route.InterfaceIndex)-$($route.AddressFamily)"
        if (!$defaultRoutes.ContainsKey($key) -or $route.RouteMetric -lt $defaultRoutes[$key]) {
            $defaultRoutes[$key] = [long]$route.RouteMetric
        }
    }
    foreach ($ip in @(Get-NetIPInterface -PolicyStore ActiveStore -InterfaceIndex $indices)) {
        $index = [int]$ip.InterfaceIndex
        $family = [string]$ip.AddressFamily
        if ($family -notin 'IPv4', 'IPv6') { continue }
        $adapter = $byIndex[$index]
        $guid = [guid]$adapter.InterfaceGuid
        $record = Join-Path $journal "$guid-$family"
        $routeMetric = $defaultRoutes["$index-$family"]
        $ready = $adapter.Status -eq 'Up' -and $ip.ConnectionState -eq 'Connected' -and $null -ne $routeMetric
        $internet = $profiles[$index]."${family}Connectivity" -eq 'Internet'
        $rows += [pscustomobject]@{
            Index = $index; Name = $adapter.Name; Family = $family; Wired = $adapter.InterfaceType -eq 6
            Ready = $ready; Internet = $internet; RouteMetric = $routeMetric
            Metric = [long]$ip.InterfaceMetric; Automatic = [string]$ip.AutomaticMetric
            Record = $record; Original = Get-ItemProperty -LiteralPath $record -ErrorAction SilentlyContinue
        }
    }
}

$failures = 0
if ($Azione -eq 'Applica') {
    # Undo the fixed metrics from older releases before comparing the current default routes.
    foreach ($row in $rows) {
        $original = $row.Original
        if (!$original -or $original.PSObject.Properties['AppliedMetric']) { continue }
        if (!$PSCmdlet.ShouldProcess("$($row.Name) $($row.Family)", 'Restore previous interface metric')) { continue }
        try {
            $legacyMetric = if ($row.Wired) { 10 } else { 300 }
            if ($row.Automatic -eq 'Disabled' -and $row.Metric -eq $legacyMetric) {
                Restore-Metric $row $original
                $current = Get-NetIPInterface -PolicyStore ActiveStore -InterfaceIndex $row.Index -AddressFamily $row.Family
                $row.Metric = [long]$current.InterfaceMetric
                $row.Automatic = [string]$current.AutomaticMetric
            }
            Remove-Item -LiteralPath $row.Record
            $row.Original = $null
        } catch { $failures++; Write-Output $_.Exception.Message }
    }

    foreach ($row in @($rows | Where-Object { !$_.Wired })) {
        try {
            $original = $row.Original
            if ($original -and !$original.PSObject.Properties['AppliedMetric']) { continue }
            $owned = $original -and $row.Automatic -eq 'Disabled' -and
                ($row.Metric -eq $original.AppliedMetric -or
                    ($original.PSObject.Properties['PendingMetric'] -and $row.Metric -eq $original.PendingMetric))
            $baseline = if ($owned) { [long]$original.InterfaceMetric } else { $row.Metric }
            $best = $null
            if ($row.Ready) {
                $best = $rows | Where-Object {
                    $_.Wired -and $_.Family -eq $row.Family -and $_.Ready -and ($_.Internet -or !$row.Internet)
                } | Sort-Object { $_.RouteMetric + $_.Metric } | Select-Object -First 1
            }
            $target = if ($best) { Get-WifiMetric ($best.RouteMetric + $best.Metric) $row.RouteMetric $baseline }
            if ($null -eq $target) {
                if (!$original -or !$PSCmdlet.ShouldProcess("$($row.Name) $($row.Family)", 'Restore Wi-Fi preference')) { continue }
                if ($owned) { Restore-Metric $row $original }
                Remove-Item -LiteralPath $row.Record
                continue
            }
            if ($owned -and $row.Metric -eq $target -and $original.AppliedMetric -eq $target) { continue }
            if (!$PSCmdlet.ShouldProcess("$($row.Name) $($row.Family)", "Set Wi-Fi interface metric to $target")) { continue }
            if (!$owned) {
                New-Item -Path $row.Record -Force | Out-Null
                New-ItemProperty -LiteralPath $row.Record -Name AutomaticMetric -Value $row.Automatic -Force | Out-Null
                New-ItemProperty -LiteralPath $row.Record -Name InterfaceMetric -Value $baseline -PropertyType DWord -Force | Out-Null
                New-ItemProperty -LiteralPath $row.Record -Name AppliedMetric -Value $target -PropertyType DWord -Force | Out-Null
            }
            New-ItemProperty -LiteralPath $row.Record -Name PendingMetric -Value $target -PropertyType DWord -Force | Out-Null
            Set-NetIPInterface -PolicyStore ActiveStore -InterfaceIndex $row.Index -AddressFamily $row.Family -InterfaceMetric $target
            New-ItemProperty -LiteralPath $row.Record -Name AppliedMetric -Value $target -PropertyType DWord -Force | Out-Null
            Remove-ItemProperty -LiteralPath $row.Record -Name PendingMetric
        } catch { $failures++; Write-Output "$($row.Name) $($row.Family) · $($_.Exception.Message)" }
    }
}

if ($Azione -eq 'Stato') {
    $ready = @($rows | Where-Object Ready)
    if ($ready.Count -eq 0) {
        if ($English) { 'No Ethernet or Wi-Fi default route is available.' }
        else { 'Nessuna rotta predefinita disponibile su Ethernet o Wi-Fi.' }
    }
    foreach ($row in $ready | Sort-Object Family, @{Expression = { $_.RouteMetric + $_.Metric }}) {
        $kind = if ($row.Wired) { 'Ethernet' } else { 'Wi-Fi' }
        $metricLabel = if ($English) { 'route cost' } else { 'costo rotta' }
        "$kind · $($row.Name) · $($row.Family) · $metricLabel $($row.RouteMetric + $row.Metric)"
    }
    try {
        if ((Get-SmbClientConfiguration).EnableMultiChannel) {
            $connections = @(Get-SmbMultichannelConnection -ErrorAction Stop | Where-Object Selected)
            if ($English) { "SMB Multichannel · active channels: $($connections.Count)" }
            else { "SMB Multichannel · canali attivi: $($connections.Count)" }
        }
    } catch { }
}
if ($failures -ne 0) { exit 1 }
