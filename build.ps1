$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$csc = Join-Path $framework 'csc.exe'
$sdk = Join-Path $root 'tools\vendor\webview2-sdk'
$dist = Join-Path $root 'dist\BatteryBar'
$probeDir = Join-Path $root 'tools\bin'
$source = Join-Path $root 'src\BatteryBar'
$web = Join-Path $root 'src\wwwroot'

if (-not (Test-Path $csc)) { throw "Cannot find the .NET Framework 4.8 C# compiler: $csc" }
if (-not (Test-Path (Join-Path $sdk 'lib\net462\Microsoft.Web.WebView2.Core.dll'))) { throw 'WebView2 SDK is missing. Extract it to tools\vendor\webview2-sdk first.' }

Write-Host 'Cleaning dist ...'
if (Test-Path $dist) { Remove-Item -LiteralPath $dist -Recurse -Force }
New-Item -ItemType Directory -Force -Path $dist, (Join-Path $dist 'wwwroot'), (Join-Path $dist 'wwwroot\assets'), $probeDir | Out-Null

Write-Host 'Copying frontend and runtime files ...'
Copy-Item -LiteralPath (Join-Path $web 'index.html'), (Join-Path $web 'styles.css'), (Join-Path $web 'app.js'), (Join-Path $web 'mock.js') -Destination (Join-Path $dist 'wwwroot')
Copy-Item -LiteralPath (Join-Path $web 'assets\app-icon.png'), (Join-Path $web 'assets\grain.png') -Destination (Join-Path $dist 'wwwroot\assets')
Copy-Item -LiteralPath (Join-Path $sdk 'lib\net462\Microsoft.Web.WebView2.Core.dll'), (Join-Path $sdk 'lib\net462\Microsoft.Web.WebView2.WinForms.dll') -Destination $dist
Copy-Item -LiteralPath (Join-Path $sdk 'runtimes\win-x64\native\WebView2Loader.dll') -Destination $dist
Copy-Item -LiteralPath (Join-Path $source 'Resources\app.ico') -Destination (Join-Path $dist 'app.ico')
Copy-Item -LiteralPath (Join-Path $source 'BatteryBar.exe.config') -Destination (Join-Path $dist 'BatteryBar.exe.config')

$refs = @(
    'System.dll',
    'System.Core.dll',
    'System.Drawing.dll',
    'System.Windows.Forms.dll',
    'System.Web.Extensions.dll',
    'System.Xml.dll',
    (Join-Path $sdk 'lib\net462\Microsoft.Web.WebView2.Core.dll'),
    (Join-Path $sdk 'lib\net462\Microsoft.Web.WebView2.WinForms.dll')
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
