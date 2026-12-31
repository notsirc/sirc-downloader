# Crea in .\pacchetti lo zip dell'estensione da far firmare (quella con Manifest V2).
# Va rilanciato solo se cambiano l'estensione o il nome dell'app. Ogni nuova firma richiede un numero di versione
# piu' alto:   .\prepara-pacchetto.ps1 -Versione 1.0.1
param([ValidatePattern('^\d{1,4}(\.\d{1,4}){1,3}$')][string]$Versione)

$ErrorActionPreference = 'Stop'
$radice = $PSScriptRoot
$uscita = Join-Path $radice 'pacchetti'
Add-Type -AssemblyName System.IO.Compression.FileSystem

foreach ($cartella in Get-ChildItem -Directory (Join-Path $radice 'estensioni')) {
    $manifest = Join-Path $cartella.FullName 'manifest.json'
    if (-not (Test-Path $manifest)) { continue }
    $testo = [IO.File]::ReadAllText($manifest)
    $dati = $testo | ConvertFrom-Json
    if ($dati.manifest_version -ne 2) { continue }

    if ($Versione) {
        if ([version]$Versione -le [version]$dati.version) { throw "La versione $Versione deve essere piu' alta di $($dati.version)." }
        # Si cambia solo quel campo: riscrivere tutto il JSON ne altererebbe la forma.
        $testo = $testo -replace '("version"\s*:\s*")[^"]+(")', "`${1}$Versione`${2}"
        [IO.File]::WriteAllText($manifest, $testo)
        $dati = $testo | ConvertFrom-Json
    }

    New-Item -ItemType Directory -Force $uscita | Out-Null
    $zip = Join-Path $uscita "estensione-da-firmare-$($dati.version).zip"
    if (Test-Path $zip) { Remove-Item $zip }
    # Il manifest deve stare in cima allo zip, non dentro una sottocartella.
    [IO.Compression.ZipFile]::CreateFromDirectory($cartella.FullName, $zip)
    "Pronto da caricare: $zip"
}
