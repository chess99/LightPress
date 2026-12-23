# Run with pwsh. No network, credentials or tag creation required.
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/../.github/scripts/release-notes.ps1"

function Assert-ReleaseTest($Condition, $Message) {
    if (!$Condition) { throw "FAILED $Message" }
    Write-Host "PASS $Message"
}

Assert-ReleaseTest ((Get-LightPressVersion 'v1.10.2') -ceq '1.10.2') 'tag supplies the exact product version'
Assert-ReleaseTest (Test-LightPressTag 'v0.1.65534') 'supported .NET version boundary'
foreach ($tag in @('', 'v0.0.0', '1.2.3', 'V1.2.3', 'v1.2', 'v1.2.3.0', 'v01.2.3', 'v1.00.3',
                   'v1.2.3-rc1', 'v1.2.3+abc', 'v1.2.3/extra', 'v65535.0.0', 'v1.65535.0', 'v0.1.65535')) {
    if (Test-LightPressTag $tag) { throw "Unexpectedly accepted '$tag'" }
}
Assert-ReleaseTest (!(Get-PreviousReleaseTag 'v1.0.0' @())) 'first release has no comparison base'
$published = @('v1.9.0', 'v1.10.0', 'v2.0.0-beta', 'nightly')
Assert-ReleaseTest ((Get-PreviousReleaseTag 'v1.10.1' $published) -eq 'v1.10.0') 'numeric comparison ignores prereleases'
foreach ($tag in 'v1.9.9','v1.10.0') {
    $failed = $false
    try { Get-PreviousReleaseTag $tag $published } catch { $failed = $true }
    Assert-ReleaseTest $failed "reject duplicate or older release $tag"
}

$params = @{
    Tag = 'v1.10.1'; Previous = 'v1.10.0'; Repository = 'owner/LightPress'
    Commits = @('sha1','sha2','sha3')
    Subjects = @('feat(preview): 新增图片预览', '新增图片预览', '修复缩略图', 'perf: 加速扫描',
                 'docs: 更新说明', 'chore(release): bump version to 1.10.1', 'fix: avoid @unverified')
    Merged = @("sha1`talice", "sha2`talice", "sha3`towner", "other`tbob", "sha3`tbot[bot]")
}
$notes = Format-LightPressNotes @params
Assert-ReleaseTest ($notes.Contains('LightPress-v1.10.1-windows-x64.zip') -and
    $notes.Contains('https://github.com/owner/LightPress/compare/v1.10.0...v1.10.1')) 'archive and comparison link'
Assert-ReleaseTest ($notes -match '(?s)新增功能.*新增图片预览.*改进.*加速扫描.*问题修复.*修复缩略图.*文档与维护' -and
    [regex]::Matches($notes,'新增图片预览').Count -eq 1 -and $notes -notmatch 'bump version') 'group and deduplicate changes'
Assert-ReleaseTest ([regex]::Matches($notes,'@alice').Count -eq 1 -and $notes -notmatch '@(owner|bob|bot|unverified)') 'credit only verified PR authors in range'
$custom = Format-LightPressNotes @params -Custom '特别感谢 @alice'
Assert-ReleaseTest ($custom.StartsWith('特别感谢 @alice') -and $custom -notmatch '缩略图|为本版本贡献代码') 'custom notes and existing credit'
$first = Format-LightPressNotes 'v1.0.0' 'owner/LightPress' $null @() @() @() ''
Assert-ReleaseTest ($first -notmatch 'compare/|感谢') 'no empty credits or comparison section'
