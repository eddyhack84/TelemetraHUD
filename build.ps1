<#
.SYNOPSIS
  Compila Telemetra HUD.

.PARAMETER Mode
  fd     = framework-dependent (richiede .NET 8 Desktop Runtime installato; output più piccolo)
  sc     = self-contained in cartella (nessun runtime richiesto)
  single = self-contained in un unico TelemetraHUD.exe
#>
param(
    [ValidateSet('fd', 'sc', 'single')]
    [string]$Mode = 'fd'
)

$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot

if (-not (dotnet --list-sdks | Select-String '^8\.|^9\.|^10\.')) {
    Write-Error "Serve il .NET SDK 8 o superiore: winget install Microsoft.DotNet.SDK.8"
}

$common = @('publish', 'TelemetraHUD.csproj', '-c', 'Release', '-r', 'win-x64')

switch ($Mode) {
    'fd'     { dotnet @common --self-contained false -o publish\fd }
    # Niente ReadyToRun: cancellerebbe la firma Microsoft delle DLL dei pacchetti NuGet.
    'sc'     { dotnet @common --self-contained true -o publish\sc }
    'single' { dotnet @common --self-contained true -p:PublishSingleFile=true `
                   -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true `
                   -o publish\single }
}

if ($LASTEXITCODE -eq 0) { Write-Host "`nOK -> $PSScriptRoot\publish\$Mode\TelemetraHUD.exe" -ForegroundColor Green }
