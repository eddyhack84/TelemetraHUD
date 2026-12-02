<#
.SYNOPSIS
  Genera e valida i manifest winget di una release già pubblicata su GitHub.

.DESCRIPTION
  Scarica lo zip della release, ne calcola lo SHA256 e scrive i manifest in
  winget\manifests\e\eddyhack84\TelemetraHUD\<versione>\, copiando i testi dalla versione
  precedente. Poi esegue "winget validate". I file vanno poi inviati a microsoft/winget-pkgs
  (vedi PUBBLICAZIONE-E-FIRMA.md).

.EXAMPLE
  .\tools\winget-manifest.ps1 -Version 0.1.1
#>
param(
    [Parameter(Mandatory)]
    [ValidatePattern('^\d+\.\d+\.\d+$')]
    [string]$Version,
    [string]$Repo = 'eddyhack84/TelemetraHUD'
)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$id = 'eddyhack84.TelemetraHUD'
$base = Join-Path $root 'winget\manifests\e\eddyhack84\TelemetraHUD'

# Zip della release: firmato (senza suffisso) se c'è, altrimenti quello non firmato.
$release = Invoke-RestMethod "https://api.github.com/repos/$Repo/releases/tags/v$Version"
$asset = $release.assets | Where-Object name -like "TelemetraHUD-$Version-win-x64*.zip" |
    Sort-Object { $_.name -like '*non-firmato*' } | Select-Object -First 1
if (-not $asset) { throw "Nessuno zip trovato nella release v$Version." }

$tmp = Join-Path ([IO.Path]::GetTempPath()) $asset.name
Write-Host "Scarico $($asset.browser_download_url)"
Invoke-WebRequest $asset.browser_download_url -OutFile $tmp -UseBasicParsing
$sha = (Get-FileHash $tmp -Algorithm SHA256).Hash
Remove-Item $tmp
$date = ([datetime]$release.published_at).ToString('yyyy-MM-dd')

# Versione precedente come modello.
$prev = Get-ChildItem $base -Directory | Where-Object Name -ne $Version |
    Sort-Object { [version]$_.Name } | Select-Object -Last 1
if (-not $prev) { throw "Nessuna versione precedente in $base da usare come modello." }

$dest = Join-Path $base $Version
New-Item -ItemType Directory -Force $dest | Out-Null

foreach ($file in Get-ChildItem $prev.FullName -Filter '*.yaml') {
    $text = Get-Content $file.FullName -Raw -Encoding UTF8
    $text = $text -replace '(?m)^PackageVersion: .*$', "PackageVersion: $Version"
    $text = $text -replace "releases/tag/v$([regex]::Escape($prev.Name))", "releases/tag/v$Version"
    $text = $text -replace '(?m)^(\s*InstallerUrl: ).*$', "`${1}$($asset.browser_download_url)"
    $text = $text -replace '(?m)^(\s*InstallerSha256: ).*$', "`${1}$sha"
    $text = $text -replace '(?m)^ReleaseDate: .*$', "ReleaseDate: $date"
    [IO.File]::WriteAllText((Join-Path $dest $file.Name), $text, [Text.UTF8Encoding]::new($false))
}

Write-Host "Manifest scritti in $dest (SHA256 $sha)"
winget validate --manifest $dest
if ($LASTEXITCODE -ne 0) { throw 'Validazione winget fallita.' }
