# SPDX-License-Identifier: MPL-2.0

#Requires -Version 5.1
<#
.SYNOPSIS
    Configura un piano dinamico per l'uso quotidiano, a batteria o con alimentatore.
.DESCRIPTION
    Crea un piano a partire da quello attivo e calibra i valori a batteria.
    Windows seleziona i valori appropriati quando cambia l'alimentazione.
    Dal 49% in giù il Risparmio energia limita le attività in background.
    Nel profilo CPU Constrained, Windows può parcheggiare i core inattivi.
    Anteprima mostra i valori attuali e quelli proposti.
    Ripristina riattiva il piano precedente ed elimina la copia.
.EXAMPLE
    .\Risparmio-Batteria.ps1 -Azione Anteprima
.EXAMPLE
    .\Risparmio-Batteria.ps1 -Azione Applica
.EXAMPLE
    .\Risparmio-Batteria.ps1 -Azione Ripristina
#>
[CmdletBinding()]
param(
    [ValidateSet('Applica', 'Anteprima', 'Ripristina')]
    [string]$Azione = 'Applica',
    [switch]$ComputerFisso,
    [switch]$PrestazioniMassime,
    [ValidateSet('Predefinito', 'Ufficio', 'Gaming', 'Lettura', 'MassimoRisparmio', 'Adattivo')]
    [string]$Profilo = 'Predefinito',
    [switch]$English
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$powerCfg = Join-Path $env:SystemRoot 'System32\powercfg.exe'
$stateDir = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'RisparmioBatteriaDinamico'
$statePath = Join-Path $stateDir 'piani.json'
$guidPattern = '[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12}'
$processorSettingsKey = 'HKLM:\SYSTEM\CurrentControlSet\Control\Power\PowerSettings\54533251-82be-4824-96c1-47b60b740d00'
$constrainedProfileId = 'ee1e4f72-e368-46b1-b3c6-5048b11c2dbd'
$constrainedSettings = @{
    CPMINCORES = '0cc5b647-c1df-4637-891a-dec35c318583'
    CPMINCORES1 = '0cc5b647-c1df-4637-891a-dec35c318584'
    PERFEPP = '36687f9e-e3a5-4dbf-b1dc-15eb381c6863'
    PERFEPP1 = '36687f9e-e3a5-4dbf-b1dc-15eb381c6864'
}

$englishSettings = @{
    'Limite CPU (%)' = 'CPU limit (%)'
    'Limite CPU classe 1 (%)' = 'CPU class 1 limit (%)'
    'Limite CPU classe 2 (%)' = 'CPU class 2 limit (%)'
    'Preferenza CPU per il risparmio' = 'CPU power saving preference'
    'Preferenza CPU classe 1' = 'CPU class 1 preference'
    'Preferenza CPU classe 2' = 'CPU class 2 preference'
    'Boost CPU (3 = efficiente)' = 'CPU boost (3 = efficient)'
    'Soglia risparmio energia (%)' = 'Battery saving threshold (%)'
    'Luminosità schermo interno (%)' = 'Internal display brightness (%)'
    'Preferenza GPU (1 = basso consumo)' = 'GPU preference (1 = low power)'
    'Core sempre attivi in risparmio (%)' = 'Active cores during power saving (%)'
    'Core classe 1 sempre attivi (%)' = 'Always-active class 1 cores (%)'
    'Efficienza CPU in risparmio' = 'CPU efficiency during power saving'
    'Efficienza CPU classe 1 in risparmio' = 'CPU class 1 efficiency during power saving'
    'Preferenza CPU (0 = prestazioni)' = 'CPU preference (0 = performance)'
    'Boost CPU (2 = prestazioni)' = 'CPU boost (2 = performance)'
    'Spegnimento schermo inattivo (secondi)' = 'Idle display timeout (seconds)'
    'Boost CPU (0 = disattivo)' = 'CPU boost (0 = off)'
    'Preferenza GPU (0 = automatica, 1 = basso consumo)' = 'GPU preference (0 = automatic, 1 = low power)'
    'Wi-Fi (prestazioni massime)' = 'Wi-Fi (maximum performance)'
}

# Valori a batteria. I GUID identificano impostazioni senza alias PowerCfg.
$batteria = @'
Nome,Gruppo,Impostazione,Valore,Principale,Regola
Limite CPU (%),SUB_PROCESSOR,PROCTHROTTLEMAX,90,1,AlMassimo
Limite CPU classe 1 (%),SUB_PROCESSOR,PROCTHROTTLEMAX1,90,0,AlMassimo
Limite CPU classe 2 (%),SUB_PROCESSOR,PROCTHROTTLEMAX2,90,0,AlMassimo
Preferenza CPU per il risparmio,SUB_PROCESSOR,PERFEPP,90,0,Almeno
Preferenza CPU classe 1,SUB_PROCESSOR,PERFEPP1,90,0,Almeno
Preferenza CPU classe 2,SUB_PROCESSOR,PERFEPP2,90,0,Almeno
Boost CPU (3 = efficiente),SUB_PROCESSOR,PERFBOOSTMODE,3,0,MantieniSpento
Soglia risparmio energia (%),SUB_ENERGYSAVER,ESBATTTHRESHOLD,49,1,Fissa
Luminosità schermo interno (%),SUB_VIDEO,VIDEONORMALLEVEL,45,0,AlMassimo
Preferenza GPU (1 = basso consumo),SUB_GRAPHICS,GPUPREFERENCEPOLICY,1,0,Fissa
Core sempre attivi in risparmio (%),PROFILE_CONSTRAINED,CPMINCORES,0,0,Fissa
Core classe 1 sempre attivi (%),PROFILE_CONSTRAINED,CPMINCORES1,0,0,Fissa
Efficienza CPU in risparmio,PROFILE_CONSTRAINED,PERFEPP,100,0,Fissa
Efficienza CPU classe 1 in risparmio,PROFILE_CONSTRAINED,PERFEPP1,100,0,Fissa
'@ | ConvertFrom-Csv

$corrente = @'
Nome,Gruppo,Impostazione,Risparmio,RegolaRisparmio,Massime,RegolaMassime,Principale
Limite CPU (%),SUB_PROCESSOR,PROCTHROTTLEMAX,90,AlMassimo,100,Fissa,1
Limite CPU classe 1 (%),SUB_PROCESSOR,PROCTHROTTLEMAX1,90,AlMassimo,100,Fissa,0
Limite CPU classe 2 (%),SUB_PROCESSOR,PROCTHROTTLEMAX2,90,AlMassimo,100,Fissa,0
Preferenza CPU (0 = prestazioni),SUB_PROCESSOR,PERFEPP,70,Almeno,0,Fissa,0
Preferenza CPU classe 1,SUB_PROCESSOR,PERFEPP1,70,Almeno,0,Fissa,0
Preferenza CPU classe 2,SUB_PROCESSOR,PERFEPP2,70,Almeno,0,Fissa,0
Boost CPU (2 = prestazioni),SUB_PROCESSOR,PERFBOOSTMODE,3,MantieniSpento,2,Fissa,0
Spegnimento schermo inattivo (secondi),SUB_VIDEO,VIDEOIDLE,600,Timeout,,Originale,1
"Preferenza GPU (0 = automatica, 1 = basso consumo)",SUB_GRAPHICS,GPUPREFERENCEPOLICY,1,Fissa,,Originale,0
'@ | ConvertFrom-Csv
$impostazioniBase = @(
    foreach ($voce in $corrente) {
        $regola = if ($PrestazioniMassime) { $voce.RegolaMassime } else { $voce.RegolaRisparmio }
        [pscustomobject]@{
            Nome = $voce.Nome; Gruppo = $voce.Gruppo; Impostazione = $voce.Impostazione
            Valore = if ($PrestazioniMassime) { $voce.Massime } else { $voce.Risparmio }
            Principale = if ($regola -eq 'Originale') { '0' } else { $voce.Principale }
            Regola = $regola; Indice = 'Corrente'
        }
    }
    if (-not $ComputerFisso) {
        $batteria | Select-Object *, @{Name='Indice'; Expression={ 'Batteria' }}
    }
)
if ($PrestazioniMassime) {
    $nomeProfilo = 'InfoAzi - Prestazioni massime'
} elseif ($ComputerFisso) {
    $nomeProfilo = 'InfoAzi - Risparmio energetico desktop'
} else {
    $nomeProfilo = 'Risparmio batteria dinamico'
}

if ($Profilo -eq 'Adattivo') {
    $nomeProfilo = if ($English) { 'InfoAzi - Adaptive' } else { 'InfoAzi - Adattivo' }
}
if ($Profilo -in @('Predefinito', 'Adattivo')) {
    $impostazioni = $impostazioniBase
} else {
    $nomi = @{
        Ufficio = @('Ufficio', 'Office')
        Gaming = @('Gaming', 'Gaming')
        Lettura = @('Lettura', 'Reading')
        MassimoRisparmio = @('Massimo risparmio', 'Maximum power saving')
    }
    $nomeProfilo = 'InfoAzi PC Sprint - ' + $nomi[$Profilo][[int][bool]$English]
    # Each pair is the plugged-in value followed by the battery value. A dash keeps the original.
    $profili = @'
Nome,Gruppo,Impostazione,Principale,Regola,Ufficio,Gaming,Lettura,MassimoRisparmio
Limite CPU (%),SUB_PROCESSOR,PROCTHROTTLEMAX,1,Fissa,95/80,100/90,65/55,55/40
Limite CPU classe 1 (%),SUB_PROCESSOR,PROCTHROTTLEMAX1,0,Fissa,95/80,100/90,65/55,55/40
Limite CPU classe 2 (%),SUB_PROCESSOR,PROCTHROTTLEMAX2,0,Fissa,95/80,100/90,65/55,55/40
Preferenza CPU (0 = prestazioni),SUB_PROCESSOR,PERFEPP,0,Fissa,50/80,0/62,80/95,100/100
Preferenza CPU classe 1,SUB_PROCESSOR,PERFEPP1,0,Fissa,50/80,0/62,80/95,100/100
Preferenza CPU classe 2,SUB_PROCESSOR,PERFEPP2,0,Fissa,50/80,0/62,80/95,100/100
Boost CPU (0 = disattivo),SUB_PROCESSOR,PERFBOOSTMODE,0,Fissa,3/3,2/3,0/0,0/0
Spegnimento schermo inattivo (secondi),SUB_VIDEO,VIDEOIDLE,1,Fissa,600/300,1800/600,900/900,180/90
Luminosità schermo interno (%),SUB_VIDEO,VIDEONORMALLEVEL,0,AlMassimo,-/45,-/-,45/38,35/25
"Preferenza GPU (0 = automatica, 1 = basso consumo)",SUB_GRAPHICS,GPUPREFERENCEPOLICY,0,Fissa,-/1,0/0,1/1,1/1
Soglia risparmio energia (%),SUB_ENERGYSAVER,ESBATTTHRESHOLD,0,Fissa,-/49,-/49,-/65,-/100
Core sempre attivi in risparmio (%),PROFILE_CONSTRAINED,CPMINCORES,0,Fissa,-/0,-/0,-/0,-/0
Core classe 1 sempre attivi (%),PROFILE_CONSTRAINED,CPMINCORES1,0,Fissa,-/0,-/0,-/0,-/0
Efficienza CPU in risparmio,PROFILE_CONSTRAINED,PERFEPP,0,Fissa,-/100,-/100,-/100,-/100
Efficienza CPU classe 1 in risparmio,PROFILE_CONSTRAINED,PERFEPP1,0,Fissa,-/100,-/100,-/100,-/100
'@ | ConvertFrom-Csv
    $fonti = @('Corrente')
    if (!$ComputerFisso) { $fonti += 'Batteria' }
    $impostazioni = @(
        foreach ($voce in $profili) {
            $valori = ($voce.$Profilo).Split('/')
            for ($i = 0; $i -lt $fonti.Count; $i++) {
                if ($valori[$i] -eq '-') { continue }
                [pscustomobject]@{
                    Nome = $voce.Nome; Gruppo = $voce.Gruppo; Impostazione = $voce.Impostazione
                    Valore = $valori[$i]; Regola = $voce.Regola
                    Principale = $voce.Principale; Indice = $fonti[$i]
                }
            }
        }
    )
}

foreach ($fonteRete in @('Corrente', 'Batteria')) {
    $impostazioni += [pscustomobject]@{
        Nome = 'Wi-Fi (prestazioni massime)'
        Gruppo = '19cbb8fa-5279-450e-9fac-8a3d5fedd0c1'
        Impostazione = '12bbebe6-58d6-4636-95bb-3217ef867c1a'
        Valore = '0'; Principale = '0'; Regola = 'Fissa'; Indice = $fonteRete
    }
}

function Invoke-PowerCfg {
    param([Parameter(Mandatory)][string[]]$Argomenti)

    # Gestisce il codice d'uscita allo stesso modo in Windows PowerShell e PowerShell 7.
    $ErrorActionPreference = 'Continue'
    $PSNativeCommandUseErrorActionPreference = $false
    $output = & $powerCfg @Argomenti 2>&1
    $codice = $LASTEXITCODE
    $testo = ($output | Out-String).Trim()
    if ($codice -ne 0) {
        throw "powercfg $($Argomenti -join ' ') (codice $codice). $testo"
    }
    return $testo
}

function Get-PianoAttivo {
    $risultato = Invoke-PowerCfg @('/getactivescheme')
    $id = [regex]::Match($risultato, $guidPattern, 'IgnoreCase')
    if (!$id.Success) {
        throw "Impossibile identificare il piano attivo. $risultato"
    }
    return [guid]$id.Value
}

function Get-IndiciEnergia {
    param([guid]$Piano, $Voce)

    $comando = '/qh'
    if ($Voce.Gruppo -eq 'PROFILE_CONSTRAINED') {
        # PowerCfg può omettere le voci che contengono un override del piano.
        # Legge gli override salvati da PowerCfg prima di cercare i valori ereditati.
        $id = $constrainedSettings[$Voce.Impostazione]
        $chiave = "$processorSettingsKey\$id\$constrainedProfileId\$Piano"
        $override = Get-ItemProperty -LiteralPath $chiave -ErrorAction SilentlyContinue
        if ($null -ne $override -and $override.PSObject.Properties['OverrideDCSettingIndex']) {
            $ca = $override.PSObject.Properties['OverrideACSettingIndex']
            $corrente = if ($ca) { [uint32]$ca.Value } else { $null }
            return [pscustomobject]@{
                Corrente = $corrente
                Batteria = [uint32]$override.OverrideDCSettingIndex
            }
        }
        $comando = '/queryprofile'
    }
    $risultato = Invoke-PowerCfg @($comando, "$Piano", $Voce.Gruppo, $Voce.Impostazione)
    # Per una singola impostazione PowerCfg stampa gli indici CA e CC per ultimi,
    # in quest'ordine. I valori esadecimali non dipendono dalla lingua di Windows.
    $indici = [regex]::Matches($risultato, '(?im)[:：][ \t]*0x([0-9a-f]{1,8})[ \t]*\r?$')
    if ($indici.Count -lt 2) {
        throw 'PowerCfg non ha restituito entrambi gli indici di alimentazione.'
    }
    return [pscustomobject]@{
        Corrente = [Convert]::ToUInt32($indici[$indici.Count - 2].Groups[1].Value, 16)
        Batteria = [Convert]::ToUInt32($indici[$indici.Count - 1].Groups[1].Value, 16)
    }
}

function Get-ValoreProposto {
    param($Voce, [int]$ValoreAttuale, [guid]$Originale)

    if ($Voce.Indice -eq 'Corrente' -and $Voce.Regola -ne 'Fissa') {
        $ValoreAttuale = (Get-IndiciEnergia $Originale $Voce).Corrente
    }
    $proposto = [int]$Voce.Valore
    switch ($Voce.Regola) {
        'Originale' { return $ValoreAttuale }
        'AlMassimo' { return [Math]::Min($ValoreAttuale, $proposto) }
        'Almeno' { return [Math]::Max($ValoreAttuale, $proposto) }
        'Timeout' { if ($ValoreAttuale -gt 0) { return [Math]::Min($ValoreAttuale, $proposto) } }
        'MantieniSpento' { if ($ValoreAttuale -eq 0) { return 0 } }
    }
    return $proposto
}

function Set-PianoAttivo {
    param([guid]$Piano)

    $null = Invoke-PowerCfg @('/setactive', "$Piano")
    if ((Get-PianoAttivo) -ne $Piano) {
        throw "Windows non ha attivato il piano $Piano."
    }
}

function Assert-PercorsoDiretto {
    param([string]$Percorso)

    for ($voce = $Percorso; $voce; $voce = [IO.Path]::GetDirectoryName($voce)) {
        $item = Get-Item -LiteralPath $voce -Force -ErrorAction SilentlyContinue
        if ($null -ne $item -and ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw "Il percorso per il ripristino del piano contiene un collegamento: $voce"
        }
    }
}

function Salva-StatoPiani {
    param([guid]$Originale, [guid]$Gestito, [guid]$Temporaneo = [guid]::Empty)

    $dati = @{ Originale = "$Originale"; Risparmio = "$Gestito" }
    if ($Temporaneo -ne [guid]::Empty) { $dati.Temporaneo = "$Temporaneo" }
    $percorso = Join-Path $stateDir "$([guid]::NewGuid()).tmp"
    [IO.File]::WriteAllText($percorso, ($dati | ConvertTo-Json))
    if (Test-Path -LiteralPath $statePath) { [IO.File]::Replace($percorso, $statePath, [NullString]::Value) }
    else { [IO.File]::Move($percorso, $statePath) }
}

function Test-PianoPresente {
    param([string]$Elenco, [guid]$Piano)
    return $Elenco -match "(?im)^[^:：\r\n]+[:：][ \t]*$Piano\b"
}

if ($Azione -eq 'Anteprima') {
    $attivo = Get-PianoAttivo
    $baseAnteprima = $attivo
    Assert-PercorsoDiretto $statePath
    if (Test-Path -LiteralPath $statePath) {
        $salvato = Get-Content -LiteralPath $statePath -Raw | ConvertFrom-Json
        $baseAnteprima = [guid]$salvato.Originale
    }
    foreach ($voce in $impostazioni) {
        $indice = $voce.Indice
        $attuale = '—'
        $proposto = 'Non disponibile'
        try {
            $attuale = (Get-IndiciEnergia $attivo $voce).$indice
            $proposto = Get-ValoreProposto $voce $attuale $baseAnteprima
        } catch { }
        if ($English) {
            $label = $englishSettings[$voce.Nome]
            if (-not $label) { $label = $voce.Nome }
            [pscustomobject]@{
                Setting = $label
                Power = if ($indice -eq 'Corrente') { 'AC' } else { 'Battery' }
                Current = $attuale
                Proposed = if ($proposto -eq 'Non disponibile') { 'Unavailable' } else { $proposto }
            }
        } else {
            [pscustomobject]@{
                Impostazione = $voce.Nome; Alimentazione = $indice
                ValoreAttuale = $attuale; ValoreProposto = $proposto
            }
        }
    }
    return
}

Assert-PercorsoDiretto $statePath
$lockPath = Join-Path $stateDir 'piani.lock'
Assert-PercorsoDiretto $lockPath
$null = New-Item -Path $stateDir -ItemType Directory -Force
try {
    $lock = [IO.File]::Open($lockPath, 'OpenOrCreate', 'ReadWrite', 'None')
} catch {
    throw "Impossibile aprire il blocco del profilo. Se lo script è già in esecuzione, attendi che finisca. $($_.Exception.Message)"
}

try {
    $attivo = Get-PianoAttivo
    $piani = Invoke-PowerCfg @('/list')
    if (Test-Path -LiteralPath $statePath) {
        $stato = Get-Content -LiteralPath $statePath -Raw | ConvertFrom-Json
        $originale = [guid]$stato.Originale
        $risparmio = [guid]$stato.Risparmio
        if ($originale -eq [guid]::Empty -or $risparmio -eq [guid]::Empty -or $originale -eq $risparmio) {
            throw "Il file di ripristino contiene identificativi non validi. $statePath"
        }
        if ($stato.PSObject.Properties['Temporaneo']) {
            [guid]$temporaneo = $stato.Temporaneo
            if ($temporaneo -eq [guid]::Empty -or $temporaneo -eq $originale -or $temporaneo -eq $risparmio) {
                throw "Il file di ripristino contiene identificativi non validi. $statePath"
            }
            if ($temporaneo -eq $attivo) {
                $risparmio, $temporaneo = $temporaneo, $risparmio
                Salva-StatoPiani $originale $risparmio $temporaneo
            }
            if (Test-PianoPresente $piani $temporaneo) { $null = Invoke-PowerCfg @('/delete', "$temporaneo") }
            Salva-StatoPiani $originale $risparmio
        }
    } elseif ($Azione -eq 'Ripristina') {
        Write-Host 'Nessun profilo di risparmio creato da questo script da ripristinare.'
        return
    } else {
        $originale = $attivo
        $risparmio = [guid]::NewGuid()
        # Registra entrambi i piani prima di modificare Windows, anche se lo script viene interrotto.
        Salva-StatoPiani $originale $risparmio
    }

    $originaleEsiste = Test-PianoPresente $piani $originale
    $copiaEsiste = Test-PianoPresente $piani $risparmio
    $backupPath = Join-Path $stateDir "$originale.pow"
    Assert-PercorsoDiretto $backupPath
    if ($Azione -eq 'Ripristina') {
        if (!$originaleEsiste -and (Test-Path -LiteralPath $backupPath)) {
            $null = Invoke-PowerCfg @('/import', $backupPath, "$originale")
        }
        if ($attivo -ne $originale) {
            Set-PianoAttivo $originale
        }
        if ($copiaEsiste) {
            $null = Invoke-PowerCfg @('/delete', "$risparmio")
        }
        Remove-Item -LiteralPath $statePath
        if (Test-Path -LiteralPath $backupPath) {
            Remove-Item -LiteralPath $backupPath
        }
        Write-Host 'Piano energetico precedente ripristinato.'
        return
    }

    if (!$originaleEsiste -and (Test-Path -LiteralPath $backupPath)) {
        $null = Invoke-PowerCfg @('/import', $backupPath, "$originale")
        $originaleEsiste = $true
    }
    if (!$originaleEsiste) {
        throw 'Il piano originale non è disponibile. Impossibile configurare il profilo.'
    }
    if (!(Test-Path -LiteralPath $backupPath)) {
        $backupTemporaneo = Join-Path $stateDir "$([guid]::NewGuid()).tmp.pow"
        try {
            $null = Invoke-PowerCfg @('/export', $backupTemporaneo, "$originale")
            [IO.File]::Move($backupTemporaneo, $backupPath)
        } catch {
            Write-Warning 'Esportazione di sicurezza non riuscita. Il piano precedente è ancora disponibile in Windows.'
        }
    }

    # Build each profile from the original so settings from another preset cannot carry over.
    $destinazione = if ($copiaEsiste) { [guid]::NewGuid() } else { $risparmio }
    if ($copiaEsiste) { Salva-StatoPiani $originale $risparmio $destinazione }
    $impostazioniPrincipali = 0
    $impostazioniVerificate = 0
    try {
        $null = Invoke-PowerCfg @('/duplicatescheme', "$originale", "$destinazione")
        $null = Invoke-PowerCfg @('/changename', "$destinazione", $nomeProfilo)
        foreach ($voce in $impostazioni) {
            try {
                $indice = $voce.Indice
                $corrente = Get-IndiciEnergia $destinazione $voce
                $proposto = Get-ValoreProposto $voce $corrente.$indice $originale
                if ($corrente.$indice -ne $proposto) {
                    $comando = if ($indice -eq 'Corrente') { '/setacvalueindex' } else { '/setdcvalueindex' }
                    if ($voce.Gruppo -eq 'PROFILE_CONSTRAINED') {
                        if ($null -ne $corrente.Corrente) {
                            $null = Invoke-PowerCfg @('/setacprofileindex', "$destinazione", $voce.Gruppo, $voce.Impostazione, [string]$corrente.Corrente)
                        }
                        $comando = '/setdcprofileindex'
                    }
                    $null = Invoke-PowerCfg @($comando, "$destinazione", $voce.Gruppo, $voce.Impostazione, [string]$proposto)
                    if ((Get-IndiciEnergia $destinazione $voce).$indice -ne $proposto) {
                        throw 'Windows non ha confermato il valore richiesto.'
                    }
                }
                $impostazioniVerificate++
                if ($voce.Principale -eq '1') { $impostazioniPrincipali++ }
            } catch {
                Write-Warning "$($voce.Nome) — $($_.Exception.Message)"
            }
        }
        if ($impostazioniPrincipali -eq 0) {
            throw 'Windows non ha accettato le impostazioni di base. Impossibile attivare il profilo.'
        }
        Set-PianoAttivo $destinazione
    } catch {
        $errore = $_
        try {
            if ((Get-PianoAttivo) -ne $destinazione) {
                if (Test-PianoPresente (Invoke-PowerCfg @('/list')) $destinazione) {
                    $null = Invoke-PowerCfg @('/delete', "$destinazione")
                }
                if ($copiaEsiste) { Salva-StatoPiani $originale $risparmio }
            }
        } catch {
            Write-Warning 'La copia temporanea sarà ricontrollata alla prossima operazione.'
        }
        throw $errore
    }

    if ($copiaEsiste) {
        Salva-StatoPiani $originale $destinazione $risparmio
        try {
            $null = Invoke-PowerCfg @('/delete', "$risparmio")
            Salva-StatoPiani $originale $destinazione
        } catch { Write-Warning 'La copia temporanea sarà ricontrollata alla prossima operazione.' }
    }
    Write-Host "Profilo attivo - $nomeProfilo."
    if (!$ComputerFisso) { Write-Host 'Windows applica automaticamente il risparmio quando passi a batteria.' }
    Write-Host "Impostazioni verificate: $impostazioniVerificate su $($impostazioni.Count). Il piano precedente è disponibile con Ripristina."
} finally {
    $lock.Dispose()
}
