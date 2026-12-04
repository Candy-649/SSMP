$ReleaseChangelogPath = Join-Path (Split-Path -Parent $PSScriptRoot) 'CHANGELOG.md'
$LegacyChangelogPath = Join-Path $PSScriptRoot 'CHANGES.txt'

function Read-ReleaseChangelog(
    [string] $MarkdownPath = $ReleaseChangelogPath,
    [string] $ArchivePath = $LegacyChangelogPath
) {
    $markdown = [IO.File]::ReadAllText($MarkdownPath, [Text.Encoding]::UTF8).Replace("`r`n", "`n")
    $heading = '(?ms)^## \[(?<version>[0-9]+\.[0-9]+\.[0-9]+)\] - [0-9]{4}-[0-9]{2}-[0-9]{2}[ \t]*\n(?<body>.*?)(?=^## |\z)'
    $releases = @{}
    foreach ($section in [regex]::Matches($markdown, $heading)) {
        $version = $section.Groups['version'].Value
        if ($releases.ContainsKey($version)) { throw "CHANGELOG.md lists $version more than once." }

        $body = $section.Groups['body'].Value.Trim()
        $lines = @(
            foreach ($bullet in [regex]::Matches($body, '(?m)^- [ \t]*(?<text>\S[^\n]*)$')) {
                $text = [regex]::Replace($bullet.Groups['text'].Value, '\[([^\]]+)\]\([^)]+\)', '$1')
                $text.Replace('`', '').Trim()
            }
        )
        if (-not $lines.Count) { throw "CHANGELOG.md has no entries for $version." }
        $releases[$version] = @{ Markdown = $body; Lines = $lines }
    }

    $publishedVersions = @($releases.Keys | ForEach-Object { [version]$_ } | Sort-Object)
    if (-not $publishedVersions.Count) { throw 'CHANGELOG.md has no dated release sections.' }
    $firstPublished = $publishedVersions[0]

    $archive = [IO.File]::ReadAllText($ArchivePath, [Text.Encoding]::UTF8)
    $legacyLine = '(?m)^\* \u3010(?<title>.+?)\u3011\uFF08(?<note>[^\uFF09\r\n]*)\uFF09[ \t]*\r?$'
    $legacyVersion = '(?<![0-9.])[0-9]+\.[0-9]+\.[0-9]+(?![0-9.])'
    foreach ($entry in [regex]::Matches($archive, $legacyLine)) {
        $title = $entry.Groups['title'].Value
        $note = $entry.Groups['note'].Value
        $versions = [regex]::Matches($note, $legacyVersion).Value | Select-Object -Unique
        foreach ($version in $versions) {
            $number = $null
            if (-not [version]::TryParse($version, [ref]$number) -or $number -ge $firstPublished) { continue }
            if (-not $releases.ContainsKey($version)) {
                $releases[$version] = @{ Markdown = $null; Lines = [Collections.Generic.List[string]]::new() }
            }
            $line = if ($note -eq $version) { $title } else { $title + [char]0xFF08 + $note + [char]0xFF09 }
            $releases[$version].Lines.Add($line)
        }
    }

    return @{ Releases = $releases; FirstPublished = $firstPublished }
}

function Assert-PublishedChangelog($Changelog, [string] $Version) {
    $number = $null
    if ([version]::TryParse($Version, [ref]$number) -and $number -ge $Changelog.FirstPublished -and
        -not $Changelog.Releases.ContainsKey($Version)) {
        throw "CHANGELOG.md has no dated section for $Version. Move the release entries from Unreleased first."
    }
}
