$ErrorActionPreference = 'Stop'

& {
    . (Join-Path $PSScriptRoot 'upload-github.ps1')
    $changelog = Read-ReleaseChangelog
    $entry = $changelog.Releases['0.5.28']
    $notes = Get-Notes '0.5.28' $entry
    if ($entry.Lines.Count -ne 2 -or $notes -notmatch '(?m)^#### ' -or $notes -match '\{changes\}|\{no-changes\}') {
        throw 'GitHub notes did not render the two entries in the dated 0.5.28 section.'
    }
    if ($changelog.Releases['0.5.27'].Lines.Count -ne 1 -or $changelog.FirstPublished -ne [version]'0.5.27') {
        throw 'The first fork release should use its Markdown entry.'
    }
    if (-not ($changelog.Releases['0.4.143'].Lines | Where-Object { $_ -match '0\.4\.143.*0\.4\.148' }) -or
        -not ($changelog.Releases['0.4.148'].Lines | Where-Object { $_ -match '0\.4\.143.*0\.4\.148' })) {
        throw 'Both older versions should retain the entry archived under two versions.'
    }
    $fixture = New-TemporaryFile
    try {
        $markdown = @'
# Changelog

## [Unreleased]

### Changed

- Example note. [#38](https://github.com/JadeWithinInk/SSMP/pull/38)

## [1.0.0] - 2026-12-01

### Fixed

- Previous release note.
'@
        [IO.File]::WriteAllText($fixture.FullName, $markdown, [Text.Encoding]::UTF8)
        $draft = Read-ReleaseChangelog -MarkdownPath $fixture.FullName
        try {
            Assert-PublishedChangelog $draft '1.0.1'
            throw 'An Unreleased entry was accepted as a dated release.'
        } catch {
            if ($_.Exception.Message -notlike '*has no dated section for 1.0.1*') { throw }
        }

        $markdown = $markdown.Replace('## [Unreleased]', '## [1.0.1] - 2026-12-04')
        [IO.File]::WriteAllText($fixture.FullName, $markdown, [Text.Encoding]::UTF8)
        $release = Read-ReleaseChangelog -MarkdownPath $fixture.FullName
        Assert-PublishedChangelog $release '1.0.1'
        $entry = $release.Releases['1.0.1']
        $notes = Get-Notes '1.0.1' $entry
        if ($notes -notmatch '\[#38\]\(https://github\.com/' -or $entry.Lines[0] -match 'https://|\[#' -or
            $entry.Lines[0] -notmatch '#38' -or $notes -match 'Previous release note') {
            throw 'GitHub should keep PR links and Nexus should receive their labels as text.'
        }
    } finally {
        Remove-Item -LiteralPath $fixture.FullName
    }
}

& {
    . (Join-Path $PSScriptRoot 'upload-nexus.ps1')
    $changelog = Read-ReleaseChangelog
    function Get-PageChangelogVersions { return , @('0.5.27') }
    $versions = @([version]'0.5.27', [version]'0.5.28')
    $plan = Get-ChangelogPlan @{} '' $versions[0] '0.5.28' $null $true $versions $changelog
    if ($plan.Entries.Count -ne 1 -or $plan.Entries[0].Version -ne '0.5.28') {
        throw 'Nexus should only fill the missing version.'
    }

    function Get-PageChangelogVersions { throw 'Fixture: changelog unavailable.' }
    $plan = Get-ChangelogPlan @{} '' $versions[0] '0.5.28' $null $true $versions $changelog
    if ($null -ne $plan) { throw 'Nexus must skip backfill when the page could not be read.' }

    $plan = Get-ChangelogPlan @{} '' $versions[0] '0.5.28' $versions[0] $false $versions $changelog
    if ($plan.Entries.Count -ne 1 -or $plan.Entries[0].Version -ne '0.5.28') {
        throw 'Nexus fallback should only plan versions newer than the newest file.'
    }
}

Write-Output 'Release changelog checks passed.'
