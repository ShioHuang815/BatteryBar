param(
    [switch]$PurgeData
)

$ErrorActionPreference = 'Stop'
$installDir = Join-Path $env:LOCALAPPDATA 'Programs\BatteryBar'
$exePath = Join-Path $installDir 'BatteryBar.exe'
$runKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
$runName = 'BatteryBar'
$shortcutDir = Join-Path $env:APPDATA 'Microsoft\Windows\Start Menu\Programs'
$shortcutPath = Join-Path $shortcutDir 'Battery Bar.lnk'

if (Test-Path -LiteralPath $exePath) {
    Write-Host 'Asking BatteryBar to exit ...'
    try { Start-Process -FilePath $exePath -ArgumentList '--shutdown' -WindowStyle Hidden -Wait -ErrorAction SilentlyContinue } catch {}
    for ($i = 0; $i -lt 20; $i++) {
        if (-not (Get-Process BatteryBar -ErrorAction SilentlyContinue)) { break }
        Start-Sleep -Milliseconds 250
    }
}
Get-Process BatteryBar -ErrorAction SilentlyContinue | ForEach-Object {
    try { Stop-Process -Id $_.Id -Force -ErrorAction SilentlyContinue } catch {}
}
Start-Sleep -Milliseconds 600

Remove-ItemProperty -Path $runKey -Name $runName -ErrorAction SilentlyContinue
if (Test-Path -LiteralPath $shortcutPath) {
    Remove-Item -LiteralPath $shortcutPath -Force
}

$expected = [System.IO.Path]::GetFullPath((Join-Path $env:LOCALAPPDATA 'Programs\BatteryBar'))
if (Test-Path -LiteralPath $installDir) {
    $resolved = [System.IO.Path]::GetFullPath((Resolve-Path -LiteralPath $installDir).Path)
    if (-not [string]::Equals($resolved, $expected, [System.StringComparison]::OrdinalIgnoreCase)) {
        throw "Refusing to remove unexpected path: $resolved"
    }
    Remove-Item -LiteralPath $resolved -Recurse -Force
    Write-Host "Removed $resolved"
}

if ($PurgeData) {
    $data = Join-Path $env:APPDATA 'BatteryBar'
    $cache = Join-Path $env:LOCALAPPDATA 'BatteryBar'
    if (Test-Path -LiteralPath $data) { Remove-Item -LiteralPath $data -Recurse -Force }
    if (Test-Path -LiteralPath $cache) { Remove-Item -LiteralPath $cache -Recurse -Force }
    Write-Host 'Removed preferences, logs and WebView2 data.'
}

Write-Host 'BatteryBar uninstalled. Autostart entry and Start Menu shortcut were removed.'
