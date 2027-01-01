# Prove dell'installer con un programma finto, in una cartella temporanea.
# Sempre in modo portatile e con un identificativo finto: registro, menu Start e programma vero non vengono toccati.
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot '..\..\strumenti.ps1')
$base = Join-Path ([IO.Path]::GetTempPath()) "prove-installer-$([guid]::NewGuid().ToString('N'))"
$null = New-Item -ItemType Directory $base
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$csc = Join-Path (Split-Path $Dotnet) "sdk\$(& $Dotnet --version)\Roslyn\bincore\csc.dll"
$script:fallite = 0; $script:riuscite = 0

function Verifica([string]$Che, [bool]$Bene, $Dettaglio = '') {
    if ($Bene) { $script:riuscite++; "ok       $Che" } else { $script:fallite++; "FALLITA  $Che  [$Dettaglio]" }
}

# ---- Installer di prova, costruiti insieme ----
$versioni = @(
    @{ N = 'v11'; V = '1.1.0'; Altro = 'vecchio-modulo.dll' }
    @{ N = 'v12'; V = '1.2.0'; Altro = 'nuovo-modulo.dll' }
    @{ N = 'v10'; V = '1.0.0'; Altro = 'x.dll'; CapisceEsci = 'false' }
    @{ N = 'nonparte'; V = '1.3.0'; Altro = 'y.dll'; Controllo = 5 }
    @{ N = 'cade'; V = '1.4.0'; Altro = 'z.dll'; Avvio = 7 }
    @{ N = 'rovinato'; V = '1.5.0'; Altro = 'w.dll'; Rovinato = $true }
)
$versioni | ForEach-Object -ThrottleLimit 6 -Parallel {
    $ErrorActionPreference = 'Stop'
    $v = $_; $dir = Join-Path $using:base "contenuto-$($v.N)"
    $null = New-Item -ItemType Directory "$dir\estensioni\chrome" -Force
    "modulo $($v.V)" | Set-Content "$dir\$($v.Altro)"
    "manifest $($v.V)" | Set-Content "$dir\estensioni\chrome\manifest.json"
    $dati = Join-Path $using:base "Guasti-$($v.N).cs"
    @"
[assembly: System.Reflection.AssemblyFileVersion("$($v.V).0")]
static class Guasti { public static readonly string Versione = "$($v.V)"; public static readonly int Controllo = $($v.Controllo ?? 0), Avvio = $($v.Avvio ?? 0); public static readonly bool CapisceEsci = $($v.CapisceEsci ?? 'true'); }
"@ | Set-Content $dati
    & $using:Dotnet $using:csc -nologo -noconfig -nostdlib -target:winexe "-r:$using:framework\mscorlib.dll" "-r:$using:framework\System.dll" "-r:$using:framework\System.Core.dll" "-out:$dir\Downloader.exe" "$using:PSScriptRoot\ProgrammaFinto.cs" $dati
    if ($LASTEXITCODE) { throw 'Programma finto non compilato.' }
    & "$using:PSScriptRoot\compila-installer.ps1" -Contenuto $dir -Uscita (Join-Path $using:base "Installa-$($v.N).exe") -Versione $v.V -Nome 'Prova Installer' -IdTecnico 'SaettaProva' -Dotnet $using:Dotnet -Rovinato:([bool]$v.Rovinato)
}

function Esegui([string]$Quale, [string]$Dove, [string[]]$Altro = @(), [string]$Lingua = 'it') {
    $esito = Join-Path $base "esito-$([guid]::NewGuid().ToString('N')).txt"
    $p = Start-Process (Join-Path $base "Installa-$Quale.exe") -ArgumentList (@('/silenzioso', '/portatile', "/lingua:$Lingua", "`"/cartella:$Dove`"", "`"/registro:$esito`"") + $Altro) -PassThru
    if (-not $p.WaitForExit(120000)) { throw "L'installer $Quale non finisce." }
    [pscustomobject]@{ Codice = $p.ExitCode; Testo = (Test-Path $esito) ? (Get-Content $esito -Raw) : '' }
}
function Impronte([string]$Dove) { (Get-ChildItem $Dove -Recurse -File -Force | Where-Object Name -ne 'avvii.txt' | Sort-Object FullName | ForEach-Object { "$($_.FullName.Substring($Dove.Length)) $((Get-FileHash $_).Hash)" }) -join "`n" }
function Aperti([string]$Dove) { @(Get-Process Downloader -ErrorAction SilentlyContinue | Where-Object Path -eq (Join-Path $Dove 'Downloader.exe')) }
function Avvii([string]$Dove) { (Get-Content (Join-Path $Dove 'dati\avvii.txt') -ErrorAction SilentlyContinue) -join ',' }
function Pulita([string]$Dove) { -not (Test-Path "$Dove\.nuovo") -and -not (Test-Path "$Dove\.precedente") }
function Prepara([string]$Nome, [string]$Quale = 'v11', [switch]$Aperto) {
    $d = Join-Path $base $Nome
    $r = Esegui $Quale $d @('/non-aprire')
    if ($r.Codice) { throw "Preparazione di $Nome fallita: $($r.Testo)" }
    $null = New-Item -ItemType Directory "$d\dati\download" -Force
    '{"prova":true}' | Set-Content "$d\dati\download\uno.json"
    if ($Aperto) { $null = Start-Process "$d\Downloader.exe" -PassThru; Start-Sleep -Milliseconds 700 }
    $d
}

try {
    $d = Join-Path $base 'Nuova cartella è qui'
    $r = Esegui 'v11' $d
    Verifica 'prima installazione: file al loro posto e programma aperto' ($r.Codice -eq 0 -and (Test-Path "$d\estensioni\chrome\manifest.json") -and (Aperti $d).Count -eq 1 -and (Pulita $d)) $r.Testo
    $r = Esegui 'v12' $d @('/aggiorna')
    Verifica 'aggiornamento con il programma aperto: lo chiude, sostituisce e riapre' ($r.Codice -eq 0 -and (Avvii $d) -eq '1.1.0,1.2.0' -and (Aperti $d).Count -eq 1) "$($r.Testo) $(Avvii $d)"
    Verifica 'il modulo che non serve piu'' sparisce, quello nuovo c''e''' (-not (Test-Path "$d\vecchio-modulo.dll") -and (Test-Path "$d\nuovo-modulo.dll") -and (Pulita $d))
    $menu = Join-Path ([Environment]::GetFolderPath('Programs')) 'Prova Installer.lnk'
    Verifica 'portatile: niente registro ne'' menu Start' (-not (Test-Path $menu) -and -not (Test-Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\SaettaProva'))

    $d = Prepara 'non-parte' -Aperto; $prima = Impronte $d
    $r = Esegui 'nonparte' $d @('/aggiorna')
    Verifica 'versione nuova che non si avvia: non cambia nulla' ($r.Codice -eq 1 -and (Impronte $d) -eq $prima -and (Pulita $d) -and $r.Testo -match 'codice 5') $r.Testo
    Verifica 'e il programma aperto non viene disturbato' ((Aperti $d).Count -eq 1 -and (Avvii $d) -eq '1.1.0') (Avvii $d)

    $r = Esegui 'nonparte' $d @('/aggiorna') 'en'
    Verifica 'in inglese: stesso rifiuto, detto in inglese' ($r.Codice -eq 1 -and $r.Testo -match 'does not start on this PC \(code 5\)' -and (Impronte $d) -eq $prima) $r.Testo

    $d = Prepara 'cade'; $prima = Impronte $d
    $r = Esegui 'cade' $d @('/aggiorna')
    Verifica 'versione nuova che cade subito: torna quella di prima e si riapre' ($r.Codice -eq 1 -and (Impronte $d) -eq $prima -and (Avvii $d) -eq '1.4.0,1.1.0' -and (Pulita $d)) "$($r.Testo) $(Avvii $d)"

    $d = Prepara 'rovinato'; $prima = Impronte $d
    $r = Esegui 'rovinato' $d
    Verifica 'installer rovinato: rifiutato prima di toccare i file' ($r.Codice -eq 1 -and (Impronte $d) -eq $prima -and $r.Testo -match 'rovinato') $r.Testo

    $d = Prepara 'bloccato'; $prima = Impronte $d
    $blocco = [IO.File]::Open("$d\vecchio-modulo.dll", 'Open', 'Read', 'Read')
    try { $r = Esegui 'v12' $d } finally { $blocco.Dispose() }
    Verifica 'file bloccato a meta'' sostituzione: torna tutto com''era' ($r.Codice -eq 1 -and (Impronte $d) -eq $prima -and (Pulita $d)) $r.Testo

    $d = Prepara 'interrotta'
    $null = New-Item -ItemType Directory "$d\.precedente"
    Move-Item "$d\Downloader.exe", "$d\estensioni" "$d\.precedente"
    Copy-Item (Join-Path $base 'contenuto-v12\Downloader.exe') $d   # Come se la corrente fosse mancata a meta'.
    $r = Esegui 'v12' $d @('/non-aprire')
    $nuovi = Get-ChildItem (Join-Path $base 'contenuto-v12') -Recurse -File | ForEach-Object { (Get-FileHash $_).Hash } | Sort-Object
    $avuti = Get-ChildItem $d -Recurse -File | Where-Object FullName -notmatch '\\dati\\' | ForEach-Object { (Get-FileHash $_).Hash } | Sort-Object
    Verifica 'installazione interrotta: la volta dopo si completa' ($r.Codice -eq 0 -and (-join $nuovi) -eq (-join $avuti) -and (Pulita $d) -and (Test-Path "$d\dati\download\uno.json")) $r.Testo

    $d = Prepara 'vecchio' 'v10' -Aperto; $prima = Impronte $d
    $r = Esegui 'v12' $d
    Verifica 'versione 1.0 aperta: chiede di chiuderla, non la termina' ($r.Codice -eq 1 -and $r.Testo -match 'ancora aperto' -and (Aperti $d).Count -eq 1 -and (Impronte $d) -eq $prima) $r.Testo

    $d = Join-Path $base 'altri-file'; $null = New-Item -ItemType Directory $d; 'mio' | Set-Content "$d\tesi.txt"; $prima = Impronte $d
    $r = Esegui 'v11' $d
    Verifica 'cartella con altri file: rifiutata e intatta' ($r.Codice -eq 1 -and (Impronte $d) -eq $prima) $r.Testo

    function Togli([string]$Dove, [string[]]$Altro = @()) {
        $esito = "$Dove-esito.txt"
        $null = Start-Process "$Dove\Disinstalla.exe" -ArgumentList (@('/silenzioso', "`"/registro:$esito`"") + $Altro) -PassThru
        for ($n = 0; $n -lt 200 -and -not (Test-Path $esito); $n++) { Start-Sleep -Milliseconds 100 }
        Get-Content $esito -Raw
    }
    $d = Prepara 'togli' -Aperto; 'mio' | Set-Content "$d\appunti.txt"
    $t = Togli $d
    $resta = (Get-ChildItem $d -Recurse -File -Force).Name | Sort-Object
    Verifica 'disinstalla: via il programma, restano i dati e i file di altri' ($t -match 'Fatto' -and (-join $resta) -eq 'appunti.txtavvii.txtuno.json' -and (Aperti $d).Count -eq 0) "$t $resta"
    $r = Esegui 'v12' (Prepara 'reinstalla') @('/non-aprire')
    $d = Prepara 'togli-tutto'
    $t = Togli $d @('/elimina-dati')
    Verifica 'disinstalla con i dati: la cartella sparisce' ($t -match 'Fatto' -and -not (Test-Path $d)) $t
    $d = Join-Path $base 'solo-dati'; $null = New-Item -ItemType Directory "$d\dati"; 'x' | Set-Content "$d\dati\a.json"
    $r = Esegui 'v11' $d @('/non-aprire')
    Verifica 'reinstallare dove erano rimasti i dati: li ritrova' ($r.Codice -eq 0 -and (Get-Content "$d\dati\a.json") -eq 'x') $r.Testo
}
finally {
    # Solo i programmi finti avviati qui dentro.
    Get-Process Downloader -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$base\*" } | Stop-Process -Force
    Start-Sleep -Milliseconds 500
    Remove-Item $base -Recurse -Force -ErrorAction SilentlyContinue
}
"Riuscite: $script:riuscite. Fallite: $script:fallite."
if ($script:fallite) { exit 1 }
