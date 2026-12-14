param(
    [switch]$NoLaunch,
    [switch]$DisableAutoStart
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$candidates = @(
    (Join-Path $root 'dist\BatteryBar'),
    (Join-Path $root 'app')
)
$source = $null
foreach ($candidate in $candidates) {
    if (Test-Path (Join-Path $candidate 'BatteryBar.exe')) {
        $source = $candidate
        break
    }
}
if ($null -eq $source) {
    throw 'BatteryBar.exe was not found. Run build.ps1 first, or extract the release zip completely.'
}

$installDir = Join-Path $env:LOCALAPPDATA 'Programs\BatteryBar'
$runKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
$runName = 'BatteryBar'
$shortcutDir = Join-Path $env:APPDATA 'Microsoft\Windows\Start Menu\Programs'
$shortcutPath = Join-Path $shortcutDir 'Battery Bar.lnk'
$configPath = Join-Path $env:APPDATA 'BatteryBar\config.json'

Write-Host 'Stopping a running BatteryBar instance (if any) ...'
$running = @(Get-Process BatteryBar -ErrorAction SilentlyContinue)
foreach ($proc in $running) {
    try {
        if ($proc.Path -and (Test-Path -LiteralPath $proc.Path)) {
            Start-Process -FilePath $proc.Path -ArgumentList '--shutdown' -WindowStyle Hidden -Wait -ErrorAction SilentlyContinue
        }
    } catch {}
}
if ($running.Count -gt 0) {
    Start-Sleep -Milliseconds 1500
    Get-Process BatteryBar -ErrorAction SilentlyContinue | ForEach-Object {
        try { Stop-Process -Id $_.Id -Force -ErrorAction SilentlyContinue } catch {}
    }
    Start-Sleep -Milliseconds 500
}

if (Test-Path -LiteralPath $installDir) {
    Write-Host "Updating $installDir ..."
    Remove-Item -LiteralPath $installDir -Recurse -Force
}
New-Item -ItemType Directory -Force -Path $installDir | Out-Null
Copy-Item -Path (Join-Path $source '*') -Destination $installDir -Recurse -Force

$exePath = Join-Path $installDir 'BatteryBar.exe'
if (-not (Test-Path -LiteralPath $exePath)) {
    throw 'Installation did not produce BatteryBar.exe.'
}

# Preserve an explicit user choice from a previous install. On a fresh install
# autostart is enabled by default, matching the requirements.
$autoStart = $true
if (Test-Path -LiteralPath $configPath) {
    try {
        $existing = Get-Content -LiteralPath $configPath -Raw -Encoding UTF8 | ConvertFrom-Json
        if ($null -ne $existing.AutoStart) { $autoStart = [bool]$existing.AutoStart }
    } catch {}
}
if ($DisableAutoStart) { $autoStart = $false }

if ($autoStart) {
    Set-ItemProperty -Path $runKey -Name $runName -Value ('"' + $exePath + '" --autostart') -Type String
} else {
    Remove-ItemProperty -Path $runKey -Name $runName -ErrorAction SilentlyContinue
}

New-Item -ItemType Directory -Force -Path $shortcutDir | Out-Null
$shell = New-Object -ComObject WScript.Shell
$shortcut = $shell.CreateShortcut($shortcutPath)
$shortcut.TargetPath = $exePath
$shortcut.WorkingDirectory = $installDir
$shortcut.IconLocation = ($exePath + ',0')
$shortcut.Description = 'Battery sidebar for keyboard and mouse'
$shortcut.Save()

Write-Host ''
Write-Host 'BatteryBar installed:'
Write-Host "  App:        $exePath"
Write-Host "  Autostart:  $autoStart  ($runKey\$runName)"
Write-Host "  Shortcut:   $shortcutPath"
Write-Host ''

if (-not $NoLaunch) {
    Start-Process -FilePath $exePath
    Write-Host 'BatteryBar started. Look for the two battery indicators at the left of the taskbar, next to the weather widget.'
}
