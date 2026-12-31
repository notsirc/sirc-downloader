# Usato dagli altri script: trova l'SDK di .NET 10, prima quello in .\strumenti e poi quello installato nel PC.
$dotnet = Join-Path $PSScriptRoot 'strumenti\dotnet\dotnet.exe'
if (Test-Path $dotnet) {
    $env:DOTNET_ROOT = Split-Path $dotnet
    $env:DOTNET_CLI_HOME = Join-Path $PSScriptRoot 'strumenti\dotnet-home'
}
else {
    $dotnet = (Get-Command dotnet -ErrorAction SilentlyContinue).Source
    if (-not $dotnet -or -not (& $dotnet --list-sdks | Select-String '^10\.')) { throw 'Serve l''SDK di .NET 10: https://dotnet.microsoft.com/download/dotnet/10.0' }
}
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_NOLOGO = '1'
