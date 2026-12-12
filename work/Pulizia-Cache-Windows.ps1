# SPDX-License-Identifier: MPL-2.0

param([switch]$Clean)

$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSHOME 'Modules\DeliveryOptimization\DeliveryOptimization.psd1') -ErrorAction Stop

function Get-CacheBytes {
    $snapshot = Get-DeliveryOptimizationPerfSnap -ErrorAction Stop
    if ($null -eq $snapshot.CacheSizeBytes) { throw 'Windows Delivery Optimization cache size unavailable.' }
    [long]$snapshot.CacheSizeBytes
}

if ($Clean) {
    Delete-DeliveryOptimizationCache -Force -ErrorAction Stop | Out-Null
}
Get-CacheBytes
