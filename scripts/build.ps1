param([switch]$Test, [switch]$Package, [string]$Tag)
$ErrorActionPreference = 'Stop'
Set-Location -LiteralPath (Split-Path -Parent $PSScriptRoot)
$version = (Get-Content -LiteralPath VERSION -Raw).Trim()
if ($version -notmatch '^(0|[1-9][0-9]{0,4})(\.(0|[1-9][0-9]{0,4})){2}$' -or
    ($version.Split('.') | Where-Object { [int]$_ -gt 65534 })) {
    throw 'VERSION must be a three-part release version (0-65534 per component)'
}
if ($Tag -and $Tag -cne "v$version") { throw "Tag must match VERSION (v$version)" }
$net = Join-Path $env:windir 'Microsoft.NET\Framework64\v4.0.30319'
$compiler = Join-Path $net 'csc.exe'
if (-not (Test-Path -LiteralPath $compiler)) { throw '.NET Framework 4.8 x64 required' }
$common = @('/nologo', '/optimize+', '/platform:x64', '/codepage:65001', '/warnaserror+',
    "/r:$net\WPF\WindowsBase.dll", "/r:$net\WPF\PresentationCore.dll", "/r:$net\WPF\PresentationFramework.dll",
    '/r:System.Xaml.dll,System.Web.Extensions.dll,System.Security.dll,System.Net.Http.dll,System.IO.Compression.dll')
New-Item -ItemType Directory -Force -Path build, dist, artifacts | Out-Null
@"
[assembly: System.Reflection.AssemblyVersion("$version.0")]
[assembly: System.Reflection.AssemblyInformationalVersion("$version")]
"@ | Set-Content -LiteralPath build\Version.cs -Encoding Ascii
(Get-Content -LiteralPath src\app.manifest -Raw -Encoding UTF8).Replace('@VERSION@', $version) |
    Set-Content -LiteralPath build\app.manifest -Encoding UTF8
& $compiler @common /out:build\Icon.exe scripts\Icon.cs
if ($LASTEXITCODE) { throw 'Icon compilation failed' }
& .\build\Icon.exe build\app.ico
if ($LASTEXITCODE) { throw 'Icon drawing failed' }
$resources = @('/win32manifest:build\app.manifest', '/win32icon:build\app.ico', '/res:build\app.ico,app.ico',
    '/res:src\Styles.xaml,Styles.xaml',
    '/res:src\Information.xaml,Information.xaml', '/res:src\Help.xaml,Help.xaml', '/res:src\FileDetails.xaml,FileDetails.xaml',
    '/res:src\Main.xaml,Main.xaml', '/res:src\Review.xaml,Review.xaml', '/res:LICENSE,LICENSE',
    '/res:src\Updates.xaml,Updates.xaml',
    '/res:src\Rules.xaml,Rules.xaml', '/res:src\Viewer.xaml,Viewer.xaml')
if ($env:LIGHTPRESS_UPDATE_PUBLIC_KEY) {
    $key = [Security.Cryptography.RSACryptoServiceProvider]::new()
    try {
        $key.PersistKeyInCsp = $false
        $key.ImportCspBlob([Convert]::FromBase64String($env:LIGHTPRESS_UPDATE_PUBLIC_KEY))
        if (!$key.PublicOnly -or $key.KeySize -lt 2048) { throw 'Expected an RSA public key (2048+ bits)' }
        [IO.File]::WriteAllBytes("$PWD\build\update.pub", $key.ExportCspBlob($false))
    } finally { $key.Dispose() }
    $resources += '/res:build\update.pub,update.pub'
}
& $compiler @common @resources /target:winexe /out:dist\LightPress.exe build\Version.cs src\*.cs
if ($LASTEXITCODE) { throw 'Compilation failed' }
if ($Test) {
    & $compiler @common @resources /target:exe /main:LightPress.Tests /out:build\Tests.exe build\Version.cs src\*.cs tests\*.cs
    if ($LASTEXITCODE) { throw 'Test compilation failed' }
    & .\build\Tests.exe
    if ($LASTEXITCODE) { throw 'Tests failed' }
}
Get-Item -LiteralPath 'dist\LightPress.exe' | Select-Object FullName,Length
if ($Package) {
    $name = "LightPress-v$version-windows-x64.zip"
    $out = New-Item -ItemType Directory -Force -Path "dist\release\v$version"
    $archive = Join-Path $out.FullName $name
    Compress-Archive -LiteralPath 'dist\LightPress.exe','Usage.txt','LICENSE','THIRD_PARTY_NOTICES.md' -DestinationPath $archive -Force
    # An earlier signature for the same version cannot be reused after a rebuild.
    $manifest = Join-Path $out.FullName 'latest.json'
    if (Test-Path -LiteralPath $manifest -PathType Leaf) { Remove-Item -LiteralPath $manifest }
    $digest = (Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash.ToLowerInvariant()
    "$digest  $name" | Set-Content -LiteralPath "$archive.sha256" -Encoding Ascii
    Get-Item -LiteralPath $archive, "$archive.sha256" | Select-Object FullName,Length
}
