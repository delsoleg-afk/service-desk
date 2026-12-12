# SPDX-License-Identifier: MPL-2.0

param([string] $WixDirectory)

$ErrorActionPreference = 'Stop'
Push-Location -LiteralPath $PSScriptRoot
try {
    $build = New-Item -ItemType Directory -Force -Path 'artifacts'
    if (-not $WixDirectory) {
        $archive = Join-Path $build.FullName 'wix314-binaries.zip'
        if (-not (Test-Path -LiteralPath $archive)) {
            Invoke-WebRequest -UseBasicParsing -Uri 'https://github.com/wixtoolset/wix3/releases/download/wix3141rtm/wix314-binaries.zip' `
                -OutFile $archive -TimeoutSec 120
        }
        $expectedHash = '6AC824E1642D6F7277D0ED7EA09411A508F6116BA6FAE0AA5F2C7DAA2FF43D31'
        if ((Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash -ne $expectedHash) {
            throw 'The downloaded WiX archive failed integrity verification.'
        }
        $WixDirectory = Join-Path $build.FullName 'wix314'
        Expand-Archive -LiteralPath $archive -DestinationPath $WixDirectory -Force
    }
    $wix = (Resolve-Path -LiteralPath $WixDirectory).Path
    [xml] $definition = Get-Content -LiteralPath 'work/infoazi-cleaner.wxs' -Raw
    $version = $definition.Wix.Product.Version
    $payload = (Resolve-Path -LiteralPath 'work').Path
    $obj = Join-Path $build.FullName 'Service-Desk.wixobj'
    $msi = Join-Path $build.FullName "Service-Desk-Setup-$version-unsigned.msi"

    & './work/build-admin-tools.ps1'
    foreach ($file in "InfoAzi-Cleaner-$version.exe", 'InfoAzi-Backup-Worker.exe', 'InfoAzi-Maintenance-Service.exe') {
        $metadata = (Get-Item -LiteralPath (Join-Path $payload $file)).VersionInfo
        if ($metadata.ProductName -ne 'Service Desk' -or $metadata.FileVersion -ne "$version.0") {
            throw "Incorrect release metadata on $file."
        }
    }

    & (Join-Path $wix 'candle.exe') -nologo "-dPayloadDirectory=$payload" -out $obj 'work/infoazi-cleaner.wxs'
    if ($LASTEXITCODE -ne 0) { throw 'WiX compilation failed.' }
    & (Join-Path $wix 'light.exe') -nologo -ext (Join-Path $wix 'WixUIExtension.dll') '-cultures:it-IT' -out $msi $obj
    if ($LASTEXITCODE -ne 0) { throw 'WiX linking or validation failed.' }
    Get-FileHash -LiteralPath $msi -Algorithm SHA256
} finally {
    Pop-Location
}
