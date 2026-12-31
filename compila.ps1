# Compila il programma e mette il programma pronto in .\app
# I dati dell'utente (app\dati) non vengono mai toccati.
param([switch]$Prove)

$ErrorActionPreference = 'Stop'
$radice = $PSScriptRoot
. (Join-Path $radice 'strumenti.ps1')
$intermedi = Join-Path $radice 'strumenti\compilazione'

if ($Prove) {
    & $dotnet run --project (Join-Path $radice 'src\Saetta.Collaudo') -c Release --artifacts-path $intermedi
    if ($LASTEXITCODE -ne 0) { throw 'Alcune prove sono fallite: il programma non viene aggiornato.' }
}

$app = Join-Path $radice 'app'
$nome = (Get-Content (Join-Path $radice 'nome-app.txt') -Raw -Encoding utf8).Trim()
$aperta = Get-Process -Name 'Downloader' -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq (Join-Path $app 'Downloader.exe') }
if ($aperta) { throw "$nome e' aperto: chiudilo dall'area di notifica (Esci) e riprova." }

# Stesso nome anche nelle estensioni. Si scrive solo se e' davvero cambiato.
foreach ($testi in Get-ChildItem (Join-Path $radice 'estensioni\*\_locales\it\messages.json')) {
    $voci = Get-Content $testi -Raw -Encoding utf8 | ConvertFrom-Json
    if ($voci.nomeApp.message -ne $nome) {
        $voci.nomeApp.message = $nome
        [IO.File]::WriteAllText($testi.FullName, ($voci | ConvertTo-Json -Depth 5))
        "Nome aggiornato nell'estensione '$($testi.Directory.Parent.Parent.Name)': ricaricala nel browser (quella firmata va firmata di nuovo)."
    }
}

& $dotnet publish (Join-Path $radice 'src\Saetta.App') -c Release --no-self-contained -o $app --artifacts-path $intermedi -p:DebugType=none
if ($LASTEXITCODE -ne 0) { throw 'Compilazione fallita.' }
"$nome pronto: $(Join-Path $app 'Downloader.exe')"
