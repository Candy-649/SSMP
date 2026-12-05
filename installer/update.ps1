[CmdletBinding()]
param(
    [string] $GameDir,
    [switch] $WhatIfOnly
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$GameExe = 'Hollow Knight Silksong.exe'
$GameDirName = 'Hollow Knight Silksong'
$Repo = 'JadeWithinInk/SSMP'

function Write-Step($text) { Write-Host ""; Write-Host "==> $text" -ForegroundColor Cyan }
function Write-Ok($text) { Write-Host "    $text" -ForegroundColor Green }

function Find-Game {
    $candidates = New-Object System.Collections.Generic.List[string]

    try {
        $steamPath = (Get-ItemProperty 'HKCU:\Software\Valve\Steam' -ErrorAction Stop).SteamPath
        if ($steamPath) {
            $steamPath = $steamPath -replace '/', '\'
            $candidates.Add((Join-Path $steamPath "steamapps\common\$GameDirName"))

            $vdf = Join-Path $steamPath 'steamapps\libraryfolders.vdf'
            if (Test-Path $vdf) {
                foreach ($line in (Get-Content $vdf)) {
                    if ($line -match '"path"\s+"(.+?)"') {
                        $libPath = $matches[1] -replace '\\\\', '\'
                        $candidates.Add((Join-Path $libPath "steamapps\common\$GameDirName"))
                    }
                }
            }
        }
    } catch {
        # No Steam in the registry is not fatal; the guesses below still apply
    }

    foreach ($drive in (Get-PSDrive -PSProvider FileSystem).Name) {
        $candidates.Add("${drive}:\STEAM\steamapps\common\$GameDirName")
        $candidates.Add("${drive}:\SteamLibrary\steamapps\common\$GameDirName")
        $candidates.Add("${drive}:\Steam\steamapps\common\$GameDirName")
    }

    foreach ($candidate in ($candidates | Select-Object -Unique)) {
        if (Test-Path (Join-Path $candidate $GameExe)) { return $candidate }
    }

    return $null
}

function Get-ComparableVersion($raw) {
    if ($raw -match '^([0-9]+\.[0-9]+\.[0-9]+)(?:[.+-]|$)') { return [version] $matches[1] }
    return $null
}

$work = $null
try {
    Write-Step 'Looking for the install'
    $game = if ($GameDir) { $GameDir.Trim('"', ' ') } else { Find-Game }
    if (-not $game -or -not (Test-Path -LiteralPath (Join-Path $game $GameExe))) {
        throw ("Could not find $GameDirName. Pass the folder that contains ${GameExe}:`n" +
               "      .\update.ps1 -GameDir ""D:\path\to\$GameDirName""")
    }

    $game = (Resolve-Path -LiteralPath $game).Path
    $pluginDir = Join-Path $game 'BepInEx\plugins\SSMP'
    $installedDll = Join-Path $pluginDir 'SSMP.dll'
    if (-not (Test-Path -LiteralPath $installedDll)) {
        throw ("The co-op plugin is not installed here: $installedDll`n" +
               "      This updates an existing install. Run INSTALL.bat first.")
    }

    $installedRaw = [System.Diagnostics.FileVersionInfo]::GetVersionInfo($installedDll).ProductVersion
    $installed = Get-ComparableVersion $installedRaw
    if (-not $installed) { throw "Could not read a version from the installed DLL ('$installedRaw')." }
    Write-Ok "Game:      $game"
    Write-Ok "Installed: $installed"

    Write-Step "Checking GitHub Releases for $Repo"
    $releasePage = "https://github.com/$Repo/releases"
    try {
        $release = Invoke-RestMethod -Uri "https://api.github.com/repos/$Repo/releases/latest" -UseBasicParsing `
            -UserAgent 'SSMP-Updater' -TimeoutSec 30
    } catch {
        if ($_.Exception.Response -and [int]$_.Exception.Response.StatusCode -eq 404) {
            throw "No published release is available at $releasePage."
        }
        throw
    }
    if ($release.tag_name -cnotmatch '^v([0-9]+\.[0-9]+\.[0-9]+)$') {
        throw "Unexpected release tag '$($release.tag_name)' at $releasePage."
    }
    $versionText = $matches[1]
    $latest = [version]$versionText
    Write-Ok "Latest:    $latest"
    if ($installed -ge $latest) {
        Write-Ok 'Already up to date.'
        return
    }

    $package = "silksong-coop-mod-$versionText"
    $assets = @($release.assets | Where-Object { $_.name -ceq "$package.zip" })
    $url = "$releasePage/download/$($release.tag_name)/$package.zip"
    if ($assets.Count -ne 1 -or $assets[0].browser_download_url -cne $url) {
        throw "Could not find the expected $package.zip at $releasePage."
    }
    if ($assets[0].digest -notmatch '^sha256:([a-f0-9]{64})$') {
        throw "No SHA-256 digest for $package.zip. Check the release at $releasePage."
    }
    $expectedHash = $matches[1]
    if ($WhatIfOnly) {
        Write-Ok "Would update $installed -> $latest from $url"
        return
    }

    $gameRoot = $game.TrimEnd('\') + '\'
    if (Get-Process -ErrorAction SilentlyContinue | Where-Object {
        $_.Path -and $_.Path.StartsWith($gameRoot, [StringComparison]::OrdinalIgnoreCase)
    }) {
        throw 'Close the game before updating.'
    }

    Write-Step "Downloading $package.zip"
    $work = Join-Path ([IO.Path]::GetTempPath()) ("ssmp-update-" + [Guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $work | Out-Null
    $zip = Join-Path $work "$package.zip"
    Invoke-WebRequest -Uri $url -OutFile $zip -UseBasicParsing -TimeoutSec 300
    if ((Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash -ne $expectedHash) {
        throw 'The downloaded ZIP does not match the SHA-256 digest from GitHub.'
    }

    $extracted = Join-Path $work 'extracted'
    Expand-Archive -LiteralPath $zip -DestinationPath $extracted
    $newPluginDir = Join-Path $extracted "$package\SSMP"
    $newDll = Join-Path $newPluginDir 'SSMP.dll'
    $dependency = Join-Path $newPluginDir 'BouncyCastle.Cryptography.dll'
    if (-not (Test-Path -LiteralPath $newDll -PathType Leaf) -or
        -not (Test-Path -LiteralPath $dependency -PathType Leaf)) {
        throw 'The release ZIP is missing required plugin files.'
    }
    $newRaw = [Diagnostics.FileVersionInfo]::GetVersionInfo($newDll).ProductVersion
    if ((Get-ComparableVersion $newRaw) -ne $latest) {
        throw "The plugin in the ZIP reports '$newRaw', expected $latest."
    }

    $packageRoot = Join-Path $extracted $package
    $bundle = Join-Path $packageRoot 'PlayerColor'
    if (Test-Path -LiteralPath $bundle) {
        Write-Step 'Installing Player Color'
        & (Join-Path $PSScriptRoot 'install-player-color.ps1') -BundleDir $bundle -GameDir $game
    }

    Write-Step 'Replacing the plugin'
    $files = @(Get-ChildItem -LiteralPath $newPluginDir -File -Filter '*.dll')
    $backups = @{}
    foreach ($dll in $files) {
        $target = Join-Path $pluginDir $dll.Name
        if (Test-Path -LiteralPath $target) {
            $backup = "$target.$installed.bak"
            Copy-Item -LiteralPath $target -Destination $backup -Force
            $backups[$target] = $backup
        }
    }
    $changed = New-Object System.Collections.Generic.List[string]
    try {
        foreach ($dll in $files) {
            $target = Join-Path $pluginDir $dll.Name
            $changed.Add($target)
            Copy-Item -LiteralPath $dll.FullName -Destination $target -Force
        }
        $nowRaw = [Diagnostics.FileVersionInfo]::GetVersionInfo($installedDll).ProductVersion
        if ($nowRaw -ne $newRaw) { throw "Installed DLL reports '$nowRaw', expected '$newRaw'." }
    } catch {
        foreach ($target in $changed) {
            if ($backups.ContainsKey($target)) {
                Copy-Item -LiteralPath $backups[$target] -Destination $target -Force -ErrorAction Continue
            } elseif (Test-Path -LiteralPath $target) {
                Remove-Item -LiteralPath $target -Force -ErrorAction Continue
            }
        }
        throw
    }
    Write-Ok "Updated $installed -> $latest. Previous DLLs are kept as *.$installed.bak."
} catch {
    Write-Host "FAILED: $($_.Exception.Message)" -ForegroundColor Red
    exit 1
} finally {
    if ($work -and (Test-Path -LiteralPath $work)) {
        Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue
    }
}
