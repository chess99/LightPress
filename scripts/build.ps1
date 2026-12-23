param([switch]$Test, [switch]$Package)
$ErrorActionPreference = 'Stop'
Set-Location -LiteralPath (Split-Path -Parent $PSScriptRoot)
$net = Join-Path $env:windir 'Microsoft.NET\Framework64\v4.0.30319'
$compiler = Join-Path $net 'csc.exe'
if (-not (Test-Path -LiteralPath $compiler)) { throw '.NET Framework 4.8 x64 required' }
$common = @('/nologo', '/optimize+', '/platform:x64', '/codepage:65001', '/warnaserror+',
    "/r:$net\WPF\WindowsBase.dll", "/r:$net\WPF\PresentationCore.dll", "/r:$net\WPF\PresentationFramework.dll",
    '/r:System.Xaml.dll,System.Web.Extensions.dll,System.Windows.Forms.dll,System.Drawing.dll')
New-Item -ItemType Directory -Force -Path build, dist, artifacts | Out-Null
& $compiler @common /out:build\Icon.exe scripts\Icon.cs
if ($LASTEXITCODE) { throw 'Icon compilation failed' }
& .\build\Icon.exe build\app.ico
if ($LASTEXITCODE) { throw 'Icon drawing failed' }
$resources = @('/win32manifest:src\app.manifest', '/win32icon:build\app.ico', '/res:build\app.ico,app.ico',
    '/res:src\Main.xaml,Main.xaml')
& $compiler @common @resources /target:winexe /out:dist\LightPress.exe src\*.cs
if ($LASTEXITCODE) { throw 'Compilation failed' }
if ($Test) {
    & $compiler @common @resources /target:exe /main:LightPress.Tests /out:build\Tests.exe src\*.cs tests\*.cs
    if ($LASTEXITCODE) { throw 'Test compilation failed' }
    & .\build\Tests.exe
    if ($LASTEXITCODE) { throw 'Tests failed' }
}
if ($Package) {
    & "$PSScriptRoot\package.ps1"
    if ($Test) { & "$PSScriptRoot\verify-package.ps1" }
}
