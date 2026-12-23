param([Parameter(Mandatory)][string]$Directory)
$ErrorActionPreference = 'Stop'
$path = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Directory)
$repo = Split-Path -Parent $PSScriptRoot
if (($path + '\').StartsWith($repo + '\', [StringComparison]::OrdinalIgnoreCase)) {
    throw 'Choose a private directory outside the repository.'
}
$null = New-Item -ItemType Directory -Path $path
$key = [Security.Cryptography.RSACryptoServiceProvider]::new(3072)
try {
    $key.PersistKeyInCsp = $false
    [IO.File]::WriteAllText("$path\lightpress.key", [Convert]::ToBase64String($key.ExportCspBlob($true)))
    [IO.File]::WriteAllText("$path\lightpress.pub", [Convert]::ToBase64String($key.ExportCspBlob($false)))
} finally { $key.Dispose() }
