param(
    [string]$Version = '1.0.0'
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)
$dist = Join-Path $root 'dist\BatteryBar'
$releaseRoot = Join-Path $root 'release'
$stage = Join-Path $releaseRoot ("BatteryBar-$Version")
$zip = Join-Path $releaseRoot ("BatteryBar-$Version.zip")

if (-not (Test-Path (Join-Path $dist 'BatteryBar.exe'))) {
    throw 'dist\BatteryBar\BatteryBar.exe is missing. Run build.ps1 first.'
}
if (Test-Path -LiteralPath $stage) { Remove-Item -LiteralPath $stage -Recurse -Force }
if (Test-Path -LiteralPath $zip) { Remove-Item -LiteralPath $zip -Force }
New-Item -ItemType Directory -Force -Path (Join-Path $stage 'app'), (Join-Path $stage 'design') | Out-Null

Copy-Item -Path (Join-Path $dist '*') -Destination (Join-Path $stage 'app') -Recurse -Force
Copy-Item -LiteralPath (Join-Path $root 'install.ps1'), (Join-Path $root 'uninstall.ps1'), (Join-Path $root 'README.md'), (Join-Path $root 'LICENSE'), (Join-Path $root 'THIRD-PARTY-NOTICES.md') -Destination $stage
foreach ($image in 'taskbar-strip.png', 'taskbar-hover.png', 'panel-expanded.png', 'preview-expanded.png', 'preview-critical.png') {
    $src = Join-Path $root ("design\" + $image)
    if (Test-Path -LiteralPath $src) { Copy-Item -LiteralPath $src -Destination (Join-Path $stage 'design') }
}

Add-Type -AssemblyName System.IO.Compression.FileSystem
[System.IO.Compression.ZipFile]::CreateFromDirectory($stage, $zip, [System.IO.Compression.CompressionLevel]::Optimal, $true)
Write-Host "Release folder: $stage"
Write-Host "Release zip:    $zip"
