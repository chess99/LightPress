# Run with pwsh. Keep the notes readable in both GitHub and the plain-text update dialog.
. "$PSScriptRoot/../../scripts/version.ps1"

function Get-PreviousReleaseTag([string]$Tag, [string[]]$Published) {
    $current = [version](Get-LightPressVersion $Tag)
    $previous = $Published | Where-Object { Test-LightPressTag $_ } |
        Sort-Object { [version]$_.Substring(1) } -Descending | Select-Object -First 1
    if ($previous -and [version]$previous.Substring(1) -ge $current) {
        throw "$Tag must be newer than the published release $previous."
    }
    return $previous
}

function Format-LightPressChanges([string[]]$Subjects) {
    $groups = [ordered]@{ '新增功能' = @(); '改进' = @(); '问题修复' = @(); '文档与维护' = @() }
    $seen = [Collections.Generic.HashSet[string]]::new()
    foreach ($subject in $Subjects) {
        if ($subject -match '^(chore\(release\):\s*bump version\b|发布轻压\s*v?\d+\.\d+\.\d+)') { continue }
        # Only account names verified through GitHub should trigger mentions.
        $text = $subject.Trim().Replace('@', '＠')
        $type = ''
        if ($text -match '^([a-z]+)(?:\([^)]+\))?!?:\s*(.+)$') {
            $type = $Matches[1]
            $text = $Matches[2]
        }
        if (!$text -or !$seen.Add($text)) { continue }
        $group = if ($type -in 'fix','revert' -or $text -match '^(修复|修正|解决|纠正)') { '问题修复' }
          elseif ($type -in 'docs','test','ci','build','chore' -or $text -match '^(文档|测试|维护)|README') { '文档与维护' }
          elseif ($type -eq 'feat' -or $text -match '^(新增|添加|加入|引入|支持|轻压支持)') { '新增功能' }
          else { '改进' }
        $groups[$group] += "- $text"
    }
    foreach ($entry in $groups.GetEnumerator()) {
        if ($entry.Value.Count) { $entry.Key; ''; $entry.Value; '' }
    }
}

function Format-LightPressNotes($Tag, $Repository, $Previous, $Commits, $Subjects, $Merged, [string]$Custom) {
    $body = ([string]$Custom).Trim()
    if (!$body) {
        $lines = @(
            "Windows 10 / 11 x64 · .NET Framework 4.8"
            "下载 LightPress-$Tag-windows-x64.zip，解压后运行 LightPress.exe。视频压缩需另装 FFmpeg 和 FFprobe。"
            ''
            Format-LightPressChanges $Subjects
        )
        $body = ($lines -join [Environment]::NewLine).Trim()
    }
    # Match merge SHAs, including squash/rebase results, rather than guessing accounts from commit names.
    $authors = foreach ($row in $Merged) {
        $sha, $login = $row.Split([char]9)
        if ($sha -in $Commits -and $login -match '^[a-z0-9-]+$' -and $login -ne $Repository.Split('/')[0]) {
            "@$login"
        }
    }
    $credits = @($authors | Sort-Object -Unique | Where-Object { $body -notmatch ([regex]::Escape($_) + '(?![a-z0-9-])') })
    $sections = @($body)
    if ($credits.Count) { $sections += "感谢 $($credits -join '、') 为本版本贡献代码。" }
    if ($Previous) { $sections += "完整变更 https://github.com/$Repository/compare/$Previous...$Tag" }
    return $sections -join ([Environment]::NewLine * 2)
}

function New-LightPressReleaseNotes([string]$Tag, [string]$Repository, [string]$OutputPath) {
    $ErrorActionPreference = 'Stop'
    $published = gh api --paginate "repos/$Repository/releases?per_page=100" --jq '.[] | select(.draft == false and .prerelease == false) | .tag_name'
    if ($LASTEXITCODE) { throw 'Cannot read published releases.' }
    $previous = Get-PreviousReleaseTag $Tag $published
    $range = if ($previous) { "$previous..HEAD" } else { 'HEAD' }
    $commits = @(git rev-list $range)
    if ($LASTEXITCODE) { throw 'Cannot read the release range. Fetch the full history and tags.' }
    $subjects = git log $range --no-merges --format=%s
    if ($LASTEXITCODE) { throw 'Cannot read commit subjects.' }
    $merged = gh api --paginate "repos/$Repository/pulls?state=closed&base=main&per_page=100" --jq '.[] | select(.merged_at and .user.type == "User") | [.merge_commit_sha, .user.login] | @tsv'
    if ($LASTEXITCODE) { throw 'Cannot read merged pull requests.' }
    $file = "docs/releases/$Tag.md"
    $custom = if (Test-Path -LiteralPath $file -PathType Leaf) { Get-Content -LiteralPath $file -Raw -Encoding utf8 }
    Format-LightPressNotes $Tag $Repository $previous $commits $subjects $merged $custom |
        Set-Content -LiteralPath $OutputPath -Encoding utf8NoBOM
}
