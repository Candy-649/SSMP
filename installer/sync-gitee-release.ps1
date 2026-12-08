#Requires -Version 7.0

[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [ValidatePattern('^[a-zA-Z0-9][a-zA-Z0-9_-]*/[a-zA-Z0-9][a-zA-Z0-9_.-]*$')]
    [string] $GiteeRepo
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$githubRepo = 'JadeWithinInk/SSMP'
$giteeUrl = "https://gitee.com/$GiteeRepo"
$repoPath = "/repos/$GiteeRepo"

if ([string]::IsNullOrWhiteSpace($env:GITEE_TOKEN)) {
    throw 'GITEE_TOKEN is required.'
}

function Invoke-Gitee([string] $Method, [string] $Path, [hashtable] $Data, [switch] $Multipart, [switch] $AllowMissing) {
    $options = @{
        Uri = "https://gitee.com/api/v5$Path"
        Method = $Method
        Headers = @{ Authorization = "Bearer $env:GITEE_TOKEN" }
        MaximumRedirection = 0
        TimeoutSec = 90
        SkipHttpErrorCheck = $true
        StatusCodeVariable = 'requestStatus'
    }
    if ($Multipart) {
        $options.Form = $Data
    } elseif ($Data) {
        $options.ContentType = 'application/json; charset=utf-8'
        $options.Body = $Data | ConvertTo-Json -Depth 6 -Compress
    }
    $response = Invoke-RestMethod @options
    if ($AllowMissing -and $requestStatus -eq 404) { return $null }
    if ($requestStatus -lt 200 -or $requestStatus -ge 300) {
        throw "Gitee $Method $Path returned HTTP $requestStatus."
    }
    return $response
}

function Assert-Installer([string] $Path, $Asset) {
    $file = Get-Item -LiteralPath $Path
    $hash = (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash
    if ($file.Length -ne $Asset.size -or "sha256:$hash" -ine $Asset.digest) {
        throw "Installer size or SHA-256 differs from GitHub: $Path"
    }
}

function Push-ReleaseSource([string] $Tag) {
    $sourceUrl = "https://github.com/$githubRepo.git"
    git fetch --no-tags $sourceUrl "refs/tags/$Tag"
    if ($LASTEXITCODE -ne 0) { throw "Unable to fetch GitHub tag $Tag." }
    $tagObject = git rev-parse FETCH_HEAD
    $commit = git rev-parse --verify 'FETCH_HEAD^{commit}'
    if ($LASTEXITCODE -ne 0) { throw "GitHub tag $Tag does not point to a commit." }

    $previousPrompt = $env:GIT_TERMINAL_PROMPT
    $env:GIT_TERMINAL_PROMPT = '0'
    $password = [Text.Encoding]::UTF8.GetBytes("oauth2:$env:GITEE_TOKEN")
    $env:SSMP_GITEE_GIT_AUTH = 'Authorization: Basic ' + [Convert]::ToBase64String($password)
    try {
        git --config-env=http.https://gitee.com/.extraHeader=SSMP_GITEE_GIT_AUTH `
            -c http.followRedirects=false -c credential.helper= push "$giteeUrl.git" `
            "${commit}:refs/heads/main" "${tagObject}:refs/tags/$Tag"
        if ($LASTEXITCODE -ne 0) { throw "Unable to push GitHub source for $Tag to Gitee." }
    } finally {
        $env:SSMP_GITEE_GIT_AUTH = $null
        $env:GIT_TERMINAL_PROMPT = $previousPrompt
    }
}

$releaseJson = gh api "repos/$githubRepo/releases/latest"
if ($LASTEXITCODE -ne 0) { throw 'Unable to read the latest GitHub release.' }
$githubRelease = $releaseJson | ConvertFrom-Json
$tag = [string] $githubRelease.tag_name
if ($tag -cnotmatch '^v\d+\.\d+\.\d+$' -or $githubRelease.draft -or $githubRelease.prerelease) {
    throw 'The latest GitHub release is not a stable SSMP version.'
}
$name = "silksong-coop-mod-$($tag.Substring(1)).zip"
$assets = @($githubRelease.assets | Where-Object { $_.name -ceq $name -and $_.state -eq 'uploaded' })
if ($assets.Count -ne 1 -or $assets[0].digest -notmatch '^sha256:[a-f0-9]{64}$') {
    throw "GitHub must provide exactly one $name with a SHA-256 digest."
}
$asset = $assets[0]

$giteeRepoInfo = Invoke-Gitee GET $repoPath
if ($giteeRepoInfo.private -ne $false) { throw "The Gitee repository must be public: $giteeUrl" }

$transfer = New-Item -ItemType Directory -Path ([IO.Path]::GetTempPath()) -Name ('ssmp-release-' + [guid]::NewGuid())
try {
    gh release download $tag --repo $githubRepo --pattern $name --dir $transfer.FullName
    if ($LASTEXITCODE -ne 0) { throw "Unable to download $name from GitHub." }
    $zip = Join-Path $transfer.FullName $name
    Assert-Installer $zip $asset

    Push-ReleaseSource $tag

    $notes = @($githubRelease.body, "[GitHub release]($($githubRelease.html_url))", "SHA-256: ``$($asset.digest.Substring(7))``") -join "`n`n"
    $releaseDetails = @{ tag_name = $tag; name = $githubRelease.name; body = $notes; prerelease = $true }
    $giteeRelease = Invoke-Gitee GET "$repoPath/releases/tags/$tag" -AllowMissing
    if ($null -eq $giteeRelease) {
        $giteeRelease = Invoke-Gitee POST "$repoPath/releases" ($releaseDetails + @{ target_commitish = 'main' })
    }

    $releasePath = "$repoPath/releases/$($giteeRelease.id)"
    $attachments = @(Invoke-Gitee GET "$releasePath/attach_files" | Where-Object { $_.name -ceq $name })
    if ($attachments.Count -gt 1) { throw "Gitee lists more than one attachment named $name." }
    if ($attachments.Count -eq 0) {
        Invoke-Gitee POST "$releasePath/attach_files" @{ file = Get-Item -LiteralPath $zip } -Multipart | Out-Null
    }

    $mirror = Join-Path $transfer.FullName 'gitee.zip'
    $downloadUrl = "$giteeUrl/releases/download/$tag/$name"
    Invoke-WebRequest -Uri $downloadUrl -OutFile $mirror -TimeoutSec 90
    Assert-Installer $mirror $asset

    if ($giteeRelease.prerelease) {
        $releaseDetails.prerelease = $false
        $published = Invoke-Gitee PATCH $releasePath $releaseDetails
        if ($published.prerelease -ne $false) { throw "Gitee did not publish $tag as a stable release." }
    }
    $latestUrl = "$giteeUrl/releases/latest"
    $latest = Invoke-WebRequest -Uri $latestUrl -TimeoutSec 60
    if ($latest.BaseResponse.RequestMessage.RequestUri.AbsolutePath -ine "/$GiteeRepo/releases/tag/$tag") {
        throw "Gitee's latest release page does not point to $tag."
    }
    Write-Host "Verified $tag on $latestUrl"
} finally {
    foreach ($file in Get-ChildItem -LiteralPath $transfer.FullName -File) {
        Remove-Item -LiteralPath $file.FullName -Force
    }
    Remove-Item -LiteralPath $transfer.FullName
}
