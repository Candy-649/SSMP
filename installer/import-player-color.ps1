[CmdletBinding()]
param (
    [Parameter(Mandatory)] [string] $PlayerColorZip,
    [Parameter(Mandatory)] [string] $MaskZip
)

$ErrorActionPreference = 'Stop'
$vendor = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot 'vendor/player-color')).Path
$destination = Join-Path $vendor 'game'
$temp = [IO.Directory]::CreateDirectory((Join-Path $vendor ('.import-' + [guid]::NewGuid().ToString('N')))).FullName

function Expand-VerifiedZip($path, $name, $sha256, $output) {
    $copy = Join-Path $temp ($name + '.zip')
    Copy-Item -LiteralPath $path -Destination $copy
    if ((Get-FileHash -LiteralPath $copy -Algorithm SHA256).Hash -ne $sha256) {
        throw "Unexpected SHA-256 for $name. See vendor/player-color/CREDITS.txt for the required Nexus file."
    }
    Expand-Archive -LiteralPath $copy -DestinationPath $output
}

function Get-PayloadHashes($directory) {
    foreach ($file in Get-ChildItem -LiteralPath $directory -Force -File -Recurse | Sort-Object FullName) {
        $file.FullName.Substring($directory.Length + 1) + ' ' + (Get-FileHash -LiteralPath $file.FullName).Hash
    }
}

try {
    $game = Join-Path $temp 'game'
    $plugins = Join-Path $game 'BepInEx/plugins'
    $mods = Join-Path $game 'Hollow Knight Silksong_Data/Mods'
    Expand-VerifiedZip $PlayerColorZip 'PlayerColor' '8fb4728bab83d9560e633106c951e524d6e978920e1261a05d146594e17ca8ab' $plugins
    Expand-VerifiedZip $MaskZip 'Mask' '7ab9b9d523392c06fcc51b12f1c1419d4f8c79b0534886c524f508c36c74c243' $mods

    if (Test-Path -LiteralPath $destination) {
        if ((Get-PayloadHashes $game) -join "`n" -cne ((Get-PayloadHashes $destination) -join "`n")) {
            throw "Existing payload differs from the original archives. Review $destination before importing."
        }
        Write-Host 'Player Color and Mask are already imported.'
    } else {
        [IO.Directory]::Move($game, $destination)
        Write-Host "Imported Player Color 0.0.3 and Mask 0.0.1 to $destination"
    }
} finally {
    $resolved = (Resolve-Path -LiteralPath $temp).Path
    if ([IO.Path]::GetDirectoryName($resolved) -eq $vendor -and [IO.Path]::GetFileName($resolved) -match '^\.import-[a-f0-9]{32}$') {
        Remove-Item -LiteralPath $resolved -Recurse -Force
    }
}
