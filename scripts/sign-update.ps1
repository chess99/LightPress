param([Parameter(Mandatory)][string]$Tag)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
. "$PSScriptRoot\version.ps1"
$version = Get-LightPressVersion $Tag
$out = "$root\dist\release\v$version"
$asset = "LightPress-v$version-windows-x64.zip"
if (!$env:LIGHTPRESS_UPDATE_PUBLIC_KEY -or !$env:LIGHTPRESS_UPDATE_PRIVATE_KEY) {
    throw 'Both LightPress update signing keys are required.'
}
$hash = (Get-FileHash -LiteralPath "$out\$asset" -Algorithm SHA256).Hash.ToLowerInvariant()
if ((Get-Content -LiteralPath "$out\$asset.sha256" -Raw).Trim() -cne "$hash  $asset") {
    throw 'Release archive changed after packaging.'
}
# Inspect the packaged client without executing it. Only sign a build that can verify its next update.
Add-Type -AssemblyName System.IO.Compression
$archive = [IO.File]::ReadAllBytes("$out\$asset")
$zip = [IO.Compression.ZipArchive]::new([IO.MemoryStream]::new($archive))
try {
    $entry = $zip.GetEntry('LightPress.exe')
    $reader = [IO.BinaryReader]::new($entry.Open())
    try { $client = [Reflection.Assembly]::ReflectionOnlyLoad($reader.ReadBytes($entry.Length)) }
    finally { $reader.Dispose() }
} finally { $zip.Dispose() }
if ($client.GetName().Name -cne 'LightPress' -or $client.GetName().Version.ToString() -cne "$version.0") {
    throw 'Packaged executable does not match the release tag.'
}
$product = $client.GetCustomAttributesData() | Where-Object { $_.AttributeType.Name -eq 'AssemblyInformationalVersionAttribute' }
if ($product.ConstructorArguments.Value -cne $version) {
    throw 'Packaged product version does not match the release tag.'
}
$embedded = $client.GetManifestResourceStream('update.pub')
if (!$embedded) { throw 'Packaged executable has no update public key.' }
$reader = [IO.BinaryReader]::new($embedded)
try { $expected = [Convert]::ToBase64String($reader.ReadBytes($embedded.Length)) }
finally { $reader.Dispose() }
$key = [Security.Cryptography.RSACryptoServiceProvider]::new()
try {
    $key.PersistKeyInCsp = $false
    $key.ImportCspBlob([Convert]::FromBase64String($env:LIGHTPRESS_UPDATE_PRIVATE_KEY))
    $public = [Convert]::ToBase64String($key.ExportCspBlob($false))
    if ($key.PublicOnly -or $key.KeySize -lt 2048 -or $public -cne $expected -or $public -cne $env:LIGHTPRESS_UPDATE_PUBLIC_KEY.Trim()) {
        throw 'Update signing keys do not match.'
    }
    $signature = $key.SignData($archive, 'SHA256')
    $manifest = [ordered]@{
        version = $version
        asset = $asset
        signature = [Convert]::ToBase64String($signature)
    }
    $manifest | ConvertTo-Json | Set-Content -LiteralPath "$out\latest.json" -Encoding Ascii
} finally { $key.Dispose() }
