# Crea i file da allegare a un rilascio su GitHub: installer e firma, in .\rilascio\<versione>
# Non pubblica nulla: i file si caricano a mano nella pagina "Releases" del progetto.
#
#   .\crea-rilascio.ps1                          crea il rilascio della versione scritta in src\Directory.Build.props
#   .\crea-rilascio.ps1 -CopiaChiave F:\chiave   salva una copia della chiave di firma, protetta da una password
#   .\crea-rilascio.ps1 -RipristinaChiave F:\chiave
param(
    [string]$CopiaChiave,
    [string]$RipristinaChiave,
    [switch]$Prova,          # Chiave usa e getta e progetto finto: serve solo a provare lo script.
    [string]$Versione,       # Solo con -Prova.
    [string]$Uscita
)
$ErrorActionPreference = 'Stop'
$radice = $PSScriptRoot
. (Join-Path $radice 'strumenti.ps1')
$filePrivata = Join-Path $radice 'chiavi\firma-aggiornamenti.dpapi'
$filePubblica = Join-Path $radice 'chiave-pubblica.txt'

# ---- Chiave di firma ----
# Il programma installa un aggiornamento solo se e' firmato con questa chiave. La parte privata resta qui, cifrata da Windows
# per questo utente, e git la ignora. Se si perde, chi ha gia' il programma dovra' installare a mano la versione successiva.
function SalvaPrivata([byte[]]$Pkcs8) {
    $null = New-Item -ItemType Directory (Split-Path $filePrivata) -Force
    [IO.File]::WriteAllBytes($filePrivata, [Security.Cryptography.ProtectedData]::Protect($Pkcs8, $null, 'CurrentUser'))
}
function CaricaPrivata {
    $k = [Security.Cryptography.ECDsa]::Create()
    $letti = 0
    $k.ImportPkcs8PrivateKey([Security.Cryptography.ProtectedData]::Unprotect([IO.File]::ReadAllBytes($filePrivata), $null, 'CurrentUser'), [ref]$letti)
    $k
}
function ChiediPassword([string]$Testo) { ConvertFrom-SecureString (Read-Host $Testo -AsSecureString) -AsPlainText }

if ($CopiaChiave) {
    if (Test-Path $CopiaChiave) { throw "Esiste gia': $CopiaChiave" }
    $password = ChiediPassword 'Password per la copia (almeno 12 caratteri)'
    if ($password.Length -lt 12) { throw 'Password troppo corta.' }
    $modo = [Security.Cryptography.PbeParameters]::new('Aes256Cbc', 'SHA256', 600000)
    [IO.File]::WriteAllText($CopiaChiave, (CaricaPrivata).ExportEncryptedPkcs8PrivateKeyPem($password.ToCharArray(), $modo))
    "Copia salvata: $CopiaChiave. Tienila fuori da questo PC e non pubblicarla."
    return
}
if ($RipristinaChiave) {
    if (Test-Path $filePrivata) { throw "C'e' gia' una chiave: $filePrivata" }
    $k = [Security.Cryptography.ECDsa]::Create()
    $k.ImportFromEncryptedPem((Get-Content $RipristinaChiave -Raw), (ChiediPassword 'Password della copia').ToCharArray())
    if ((Test-Path $filePubblica) -and [Convert]::ToBase64String($k.ExportSubjectPublicKeyInfo()) -ne (Get-Content $filePubblica -Raw).Trim()) { throw 'Questa non e'' la chiave del progetto.' }
    SalvaPrivata $k.ExportPkcs8PrivateKey()
    'Chiave ripristinata.'
    return
}

$repository = (Get-Content (Join-Path $radice 'github.txt') -Raw).Trim()
$nome = (Get-Content (Join-Path $radice 'nome-app.txt') -Raw -Encoding utf8).Trim()
if ($Prova) {
    $repository = 'esempio/progetto'
    $chiave = [Security.Cryptography.ECDsa]::Create([Security.Cryptography.ECCurve]::CreateFromFriendlyName('nistP256'))
}
else {
    if ($repository -notmatch '^[A-Za-z0-9-]+/[A-Za-z0-9._-]+$' -or $repository -match '^DA-DEFINIRE') { throw 'Scrivi prima "utente/progetto" in github.txt.' }
    if (Select-String -Path (Join-Path $radice 'NOTICE.md'), (Join-Path $radice 'README.md') -Pattern 'DA-DEFINIRE' -Quiet) { throw 'In README.md o NOTICE.md manca ancora il nome dell''autore (DA-DEFINIRE).' }
    if (Test-Path $filePrivata) { $chiave = CaricaPrivata }
    elseif (Test-Path $filePubblica) { throw 'Manca la chiave di firma di questo progetto. Rimettila con -RipristinaChiave.' }
    else {
        $chiave = [Security.Cryptography.ECDsa]::Create([Security.Cryptography.ECCurve]::CreateFromFriendlyName('nistP256'))
        SalvaPrivata $chiave.ExportPkcs8PrivateKey()
        [IO.File]::WriteAllText($filePubblica, [Convert]::ToBase64String($chiave.ExportSubjectPublicKeyInfo()) + "`n")
        "Creata la chiave di firma. Fanne subito una copia: .\crea-rilascio.ps1 -CopiaChiave <file>"
    }
}
$pubblica = [Convert]::ToBase64String($chiave.ExportSubjectPublicKeyInfo())
if (-not $Prova -and $pubblica -ne (Get-Content $filePubblica -Raw).Trim()) { throw 'chiave-pubblica.txt non corrisponde alla chiave di firma.' }

# ---- Contenuto ----
if (-not $Versione) { $Versione = ([xml](Get-Content (Join-Path $radice 'src\Directory.Build.props') -Raw)).Project.PropertyGroup.Version }
if ($Versione -notmatch '^\d+\.\d+\.\d+$') { throw "Versione non valida: $Versione" }
if (-not $Uscita) { $Uscita = Join-Path $radice "rilascio\$Versione" }
$null = New-Item -ItemType Directory $Uscita -Force
$installer = Join-Path $Uscita "Installa-$($nome -replace '[^A-Za-z0-9]+', '-')-$Versione.exe"
if (Test-Path $installer) { throw "Esiste gia': $installer. Cambia la versione o togli la cartella." }

$contenuto = Join-Path ([IO.Path]::GetTempPath()) "rilascio-$([guid]::NewGuid().ToString('N'))"
try {
    $esito = & $dotnet publish (Join-Path $radice 'src\Saetta.App') -c Release --no-self-contained -o $contenuto --artifacts-path (Join-Path $radice 'strumenti\compilazione-rilascio') `
        -p:DebugType=none "-p:Version=$Versione" "-p:RepositoryGitHub=$repository" "-p:ChiavePubblica=$pubblica"
    if ($LASTEXITCODE -ne 0) { $esito; throw 'Compilazione fallita.' }

    # .NET nella cartella "runtime", cosi' il programma parte anche dove non e' installato.
    $sdk = Split-Path $dotnet
    $net = (Get-ChildItem (Join-Path $sdk 'shared\Microsoft.WindowsDesktop.App') -Directory | Where-Object Name -like '10.0.*' | Sort-Object { [version]$_.Name } | Select-Object -Last 1).Name
    foreach ($parte in "host\fxr\$net", "shared\Microsoft.NETCore.App\$net", "shared\Microsoft.WindowsDesktop.App\$net") {
        $dove = Join-Path $contenuto "runtime\$parte"
        $null = New-Item -ItemType Directory (Split-Path $dove) -Force
        Copy-Item (Join-Path $sdk $parte) $dove -Recurse
    }
    Copy-Item (Join-Path $sdk 'LICENSE.txt'), (Join-Path $sdk 'ThirdPartyNotices.txt') (Join-Path $contenuto 'runtime')
    $null = New-Item -ItemType Directory (Join-Path $contenuto 'estensioni')
    Copy-Item (Join-Path $radice 'estensioni\chrome') (Join-Path $contenuto 'estensioni\chrome') -Recurse
    Copy-Item (Join-Path $radice 'LICENSE'), (Join-Path $radice 'NOTICE.md'), (Join-Path $radice 'GUIDA.md'), (Join-Path $radice 'GUIDE.md') $contenuto

    & (Join-Path $radice 'src\Saetta.Installatore\compila-installer.ps1') -Contenuto $contenuto -Uscita $installer -Versione $Versione -Nome $nome -Dotnet $dotnet `
        -Autore $repository.Split('/')[0] -Pagina "https://github.com/$repository"
}
finally { if (Test-Path $contenuto) { Remove-Item $contenuto -Recurse -Force } }

# ---- Firma ----
$dati = [IO.File]::ReadAllBytes($installer)
$firma = $chiave.SignData($dati, [Security.Cryptography.HashAlgorithmName]::SHA256)
if (-not $chiave.VerifyData($dati, $firma, [Security.Cryptography.HashAlgorithmName]::SHA256)) { throw 'La firma non torna.' }
[IO.File]::WriteAllText("$installer.firma", [Convert]::ToBase64String($firma))

# ---- Estensione per Chrome ed Edge ----
# Non e' nello store: si allega come zip, con le istruzioni accanto alla cartella da caricare.
$pacco = Join-Path ([IO.Path]::GetTempPath()) "estensione-$([guid]::NewGuid().ToString('N'))"
try {
    $null = New-Item -ItemType Directory $pacco
    Copy-Item (Join-Path $radice 'estensioni\chrome') (Join-Path $pacco 'estensione') -Recurse
    Copy-Item (Join-Path $radice 'estensioni\INSTALLA-CHROME.txt') (Join-Path $pacco 'LEGGIMI - come installare.txt')
    Copy-Item (Join-Path $radice 'LICENSE'), (Join-Path $radice 'NOTICE.md') $pacco
    $zip = Join-Path $Uscita "Estensione-Chrome-Edge-$Versione.zip"
    if (Test-Path $zip) { Remove-Item $zip }
    [IO.Compression.ZipFile]::CreateFromDirectory($pacco, $zip)
}
finally { if (Test-Path $pacco) { Remove-Item $pacco -Recurse -Force } }

"Rilascio pronto, .NET ${net}: $Uscita"
"Da allegare al rilascio con etichetta v${Versione}:"
Get-ChildItem $Uscita -File | ForEach-Object { '  {0}  ({1:N1} MB)' -f $_.Name, ($_.Length / 1MB) }
"SHA-256 dell'installer: $((Get-FileHash $installer -Algorithm SHA256).Hash)"
