# Shared by Windows PowerShell 5.1 (build/sign) and pwsh (release notes).
function Test-LightPressTag([string]$Tag) {
    if ($Tag -cnotmatch '\Av(0|[1-9][0-9]{0,4})(\.(0|[1-9][0-9]{0,4})){2}\z' -or $Tag -eq 'v0.0.0') {
        return $false
    }
    foreach ($part in $Tag.Substring(1).Split('.')) {
        if ([int]$part -gt 65534) { return $false }
    }
    return $true
}

function Get-LightPressVersion([string]$Tag) {
    if (!(Test-LightPressTag $Tag)) { throw 'Expected a stable vX.Y.Z tag (0-65534 per component, v0.0.0 reserved).' }
    return $Tag.Substring(1)
}

function Get-LightPressLocalVersion {
    # Source archives and LightPress.cmd must also work without Git.
    $root = Split-Path -Parent $PSScriptRoot
    if ((Test-Path -LiteralPath "$root\.git") -and (Get-Command git -CommandType Application -ErrorAction SilentlyContinue)) {
        $tags = git -C $root tag --merged HEAD --sort=-version:refname --list 'v*'
        foreach ($ref in $tags) {
            if (!(Test-LightPressTag $ref)) { continue }
            $version = Get-LightPressVersion $ref
            if ((git -C $root tag --points-at HEAD --list $ref) -ceq $ref) { return $version }
            return "$version-dev"
        }
    }
    return '0.0.0-dev'
}
