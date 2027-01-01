# Impacchetta una cartella pronta in un solo file: installer con il programma dentro.
# Usa il compilatore dell'SDK e le librerie .NET Framework 4 gia' presenti in ogni Windows 10 e 11:
# cosi' l'installer parte ovunque senza installare nulla prima. Lo chiamano crea-rilascio.ps1 e prove.ps1.
param(
    [Parameter(Mandatory)][string]$Contenuto,
    [Parameter(Mandatory)][string]$Uscita,
    [Parameter(Mandatory)][string]$Versione,
    [Parameter(Mandatory)][string]$Nome,
    [Parameter(Mandatory)][string]$Dotnet,
    [string]$Autore = '',
    [string]$Pagina = '',
    # Come Marchio.IdTecnico: la voce dell'avvio automatico deve essere la stessa. Le prove ne usano uno finto.
    [string]$IdTecnico = 'Saetta',
    [switch]$Rovinato  # Solo per le prove: impronta sbagliata.
)
$ErrorActionPreference = 'Stop'
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$compilatore = Join-Path (Split-Path $Dotnet) "sdk\$(& $Dotnet --version)\Roslyn\bincore\csc.dll"
$icona = Join-Path $PSScriptRoot '..\Saetta.App\Risorse\Icona.ico'
$lavoro = Join-Path ([IO.Path]::GetTempPath()) "installer-$([guid]::NewGuid().ToString('N'))"
$null = New-Item -ItemType Directory $lavoro

function Compila([string]$File, [string]$Impronta, [string[]]$Altro) {
    function Testo([string]$t) { '"' + $t.Replace('\', '\\').Replace('"', '\"') + '"' }
    @"
using System.Reflection;
[assembly: AssemblyTitle($(Testo $Nome))]
[assembly: AssemblyProduct($(Testo $Nome))]
[assembly: AssemblyVersion("$Versione.0")]
[assembly: AssemblyFileVersion("$Versione.0")]
[assembly: AssemblyInformationalVersion("$Versione")]
static class Dati
{
    // Non const: in un testo da tradurre il compilatore li fonderebbe con la frase.
    public static readonly string Nome = $(Testo $Nome), Versione = "$Versione", Autore = $(Testo $Autore), Pagina = $(Testo $Pagina);
    public const string IdTecnico = "$IdTecnico";
    public const string Impronta = "$Impronta";
}
"@ | Set-Content (Join-Path $lavoro 'Dati.cs') -Encoding utf8
    $riferimenti = 'mscorlib', 'System', 'System.Core', 'System.Xaml', 'System.IO.Compression', 'System.IO.Compression.FileSystem', 'Microsoft.CSharp', 'WPF\WindowsBase', 'WPF\PresentationCore', 'WPF\PresentationFramework', 'WPF\UIAutomationTypes' |
        ForEach-Object { "-r:$(Join-Path $framework "$_.dll")" }
    & $Dotnet $compilatore -nologo -noconfig -nostdlib -target:winexe -platform:x64 -optimize -deterministic -langversion:latest -warnaserror `
        "-pathmap:$PSScriptRoot=/src/installatore,$lavoro=/src/installatore" "-win32icon:$icona" "-resource:$icona,icona.ico" "-resource:$(Join-Path $PSScriptRoot 'inglese.txt'),inglese.txt" "-out:$File" @riferimenti @Altro `
        (Join-Path $PSScriptRoot 'Installazione.cs') (Join-Path $PSScriptRoot 'Programma.cs') (Join-Path $PSScriptRoot '..\Saetta.App\Servizi\Lingua.cs') (Join-Path $lavoro 'Dati.cs')
    if ($LASTEXITCODE -ne 0) { throw 'Compilazione dell''installer fallita.' }
}

try {
    Compila (Join-Path $Contenuto 'Disinstalla.exe') '' @()
    # L'elenco dice che cosa appartiene al programma: aggiornando e disinstallando si tocca solo questo.
    @((Get-ChildItem $Contenuto -Force).Name) + 'file-installati.txt' | Sort-Object -Unique | Set-Content (Join-Path $Contenuto 'file-installati.txt') -Encoding utf8NoBOM
    $zip = Join-Path $lavoro 'contenuto.zip'
    [IO.Compression.ZipFile]::CreateFromDirectory($Contenuto, $zip, 'Optimal', $false)
    $impronta = if ($Rovinato) { '0' * 64 } else { (Get-FileHash $zip -Algorithm SHA256).Hash }
    Compila $Uscita $impronta @("-resource:$zip,contenuto.zip")
}
finally { Remove-Item $lavoro -Recurse -Force }
