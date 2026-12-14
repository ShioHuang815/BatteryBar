$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$csc = Join-Path $framework 'csc.exe'
$wpf = Join-Path $framework 'WPF'
$dist = Join-Path $root 'dist\BatteryBar'
$probeDir = Join-Path $root 'tools\bin'
$source = Join-Path $root 'src\BatteryBar'

if (-not (Test-Path $csc)) { throw "Cannot find the .NET Framework 4.8 C# compiler: $csc" }

Write-Host 'Cleaning dist ...'
if (Test-Path $dist) { Remove-Item -LiteralPath $dist -Recurse -Force }
New-Item -ItemType Directory -Force -Path $dist, $probeDir | Out-Null

Write-Host 'Copying app resources ...'
Copy-Item -LiteralPath (Join-Path $source 'Resources\app.ico') -Destination (Join-Path $dist 'app.ico')
Copy-Item -LiteralPath (Join-Path $source 'Resources\app-icon.png') -Destination (Join-Path $dist 'app-icon.png')
Copy-Item -LiteralPath (Join-Path $source 'BatteryBar.exe.config') -Destination (Join-Path $dist 'BatteryBar.exe.config')

$refs = @(
    'System.dll',
    'System.Core.dll',
    'System.Drawing.dll',
    'System.Windows.Forms.dll',
    'System.Web.Extensions.dll',
    'System.Xml.dll',
    (Join-Path $wpf 'UIAutomationClient.dll'),
    (Join-Path $wpf 'UIAutomationTypes.dll'),
    (Join-Path $wpf 'WindowsBase.dll')
)
$refArgs = @()
foreach ($r in $refs) { $refArgs += "-r:$r" }

$appSources = @(
    (Join-Path $source 'Program.cs'),
    (Join-Path $source 'MainForm.cs'),
    (Join-Path $source 'MiniStripForm.cs'),
    (Join-Path $source 'AppConfig.cs'),
    (Join-Path $source 'HidNative.cs'),
    (Join-Path $source 'HidProviders.cs'),
    (Join-Path $source 'BatteryService.cs'),
    (Join-Path $source 'AssemblyInfo.cs')
)

Write-Host 'Compiling BatteryBar.exe ...'
& $csc /nologo /target:winexe /platform:x64 /optimize+ /debug- `
    "/win32manifest:$(Join-Path $source 'app.manifest')" `
    "/win32icon:$(Join-Path $source 'Resources\app.ico')" `
    "/out:$(Join-Path $dist 'BatteryBar.exe')" `
    @refArgs @appSources
if ($LASTEXITCODE -ne 0) { throw "Main build failed (csc exit code $LASTEXITCODE)" }

Write-Host 'Compiling the read-only battery probe ...'
$probeRefs = @(
    'System.dll',
    'System.Core.dll',
    'System.Web.Extensions.dll',
    'System.Xml.dll'
)
$probeRefArgs = @()
foreach ($r in $probeRefs) { $probeRefArgs += "-r:$r" }
$probeSources = @(
    (Join-Path $root 'tools\ProbeProgram.cs'),
    (Join-Path $source 'AppConfig.cs'),
    (Join-Path $source 'HidNative.cs'),
    (Join-Path $source 'HidProviders.cs'),
    (Join-Path $source 'BatteryService.cs')
)
& $csc /nologo /target:exe /platform:x64 /optimize+ /debug- `
    "/out:$(Join-Path $probeDir 'BatteryBarProbe.exe')" `
    @probeRefArgs @probeSources
if ($LASTEXITCODE -ne 0) { throw "Probe build failed (csc exit code $LASTEXITCODE)" }

Write-Host 'Build complete:'
Get-ChildItem -LiteralPath $dist -Recurse -File | Select-Object @{n='File';e={$_.FullName.Substring($dist.Length + 1)}}, Length | Format-Table -AutoSize
