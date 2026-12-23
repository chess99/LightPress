$ErrorActionPreference = 'Stop'
Set-Location -LiteralPath (Split-Path -Parent $PSScriptRoot)
Add-Type -AssemblyName System.IO.Compression.FileSystem
$build = (Resolve-Path -LiteralPath 'build').Path
$folder = Join-Path $build ('verify-' + [Guid]::NewGuid().ToString('N'))
$archive = (Resolve-Path -LiteralPath 'dist\LightPress-1.0-win-x64.zip').Path
$oldPath = $env:Path
try {
    [IO.Compression.ZipFile]::ExtractToDirectory($archive, $folder)
    $app = Join-Path $folder 'LightPress'
    foreach ($rel in @('LightPress.exe','Usage.txt','tools\ffmpeg.exe','tools\ffprobe.exe','tools\LICENSE','tools\README.txt')) {
        $expected = Get-FileHash -LiteralPath (Join-Path 'dist' $rel)
        $actual = Get-FileHash -LiteralPath (Join-Path $app $rel)
        if ($expected.Hash -ne $actual.Hash) { throw "Bad archive entry: $rel" }
    }
    Write-Host 'PASS extracted file checksums'
    New-Item -ItemType Directory -Path (Join-Path $folder 'artifacts') | Out-Null
    Copy-Item -LiteralPath 'build\Tests.exe' -Destination $app
    $env:Path = "$env:SystemRoot\System32;$env:SystemRoot"
    & (Join-Path $app 'Tests.exe')
    if ($LASTEXITCODE) { throw 'Portable test failed' }
} finally {
    $env:Path = $oldPath
    if (Test-Path -LiteralPath $folder) {
        $resolved = (Resolve-Path -LiteralPath $folder).Path
        if ((Split-Path -Parent $resolved) -ne $build -or (Split-Path -Leaf $resolved) -notmatch '^verify-[a-f0-9]{32}$') {
            throw 'Unexpected test folder'
        }
        Remove-Item -LiteralPath $resolved -Force -Recurse
    }
}
