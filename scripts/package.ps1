param([string]$FFmpegBin)
$ErrorActionPreference = 'Stop'
Set-Location -LiteralPath (Split-Path -Parent $PSScriptRoot)
if (-not $FFmpegBin) { $FFmpegBin = Split-Path -Parent (Get-Command ffmpeg.exe -CommandType Application).Source }
$bundle = Split-Path -Parent $FFmpegBin
$ffmpeg = Join-Path $FFmpegBin 'ffmpeg.exe'
$ffprobe = Join-Path $FFmpegBin 'ffprobe.exe'
$license = Join-Path $bundle 'LICENSE'
$info = Join-Path $bundle 'README.txt'
foreach ($path in @($ffmpeg, $ffprobe, $license, $info, 'dist\LightPress.exe', 'Usage.txt')) {
    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { throw "Missing file: $path" }
}
if (-not (Select-String -LiteralPath $info -Pattern 'gyan.dev' -Quiet)) { throw 'Expected a static Gyan Windows build.' }
$tools = New-Item -ItemType Directory -Force -Path 'dist\tools'
Copy-Item -LiteralPath $ffmpeg,$ffprobe,$license,$info -Destination $tools.FullName -Force
$guide = [IO.File]::ReadAllText((Resolve-Path -LiteralPath 'Usage.txt'))
[IO.File]::WriteAllText((Join-Path (Resolve-Path -LiteralPath dist) 'Usage.txt'), $guide, [Text.UTF8Encoding]::new($true))
Add-Type -AssemblyName System.IO.Compression.FileSystem
Add-Type -AssemblyName System.IO.Compression
$archive = 'dist\LightPress-1.0-win-x64.zip'
$files = @('LightPress.exe', 'Usage.txt', 'tools\ffmpeg.exe', 'tools\ffprobe.exe', 'tools\LICENSE', 'tools\README.txt')
$stream = [IO.File]::Open((Join-Path (Get-Location) $archive), [IO.FileMode]::Create, [IO.FileAccess]::Write)
try {
    $zip = [IO.Compression.ZipArchive]::new($stream, [IO.Compression.ZipArchiveMode]::Create)
    try {
        foreach ($rel in $files) {
            $path = Join-Path (Resolve-Path -LiteralPath dist) $rel
            [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $path, 'LightPress/' + $rel.Replace('\','/'),
                [IO.Compression.CompressionLevel]::Optimal) | Out-Null
        }
    } finally { $zip.Dispose() }
} finally { $stream.Dispose() }
Get-Item -LiteralPath $archive | Select-Object FullName,Length
