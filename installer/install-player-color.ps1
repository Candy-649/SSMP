param(
    [Parameter(Mandatory)] [string] $BundleDir,
    [Parameter(Mandatory)] [string] $GameDir
)

$ErrorActionPreference = 'Stop'
$source = (Get-Item -LiteralPath (Join-Path $BundleDir 'game')).FullName
$GameDir = (Get-Item -LiteralPath $GameDir).FullName
$dll = 'BepInEx\plugins\silksong_PlayerColor.dll'
$shader = 'BepInEx\plugins\PlayerColor\ssmod'
$maskDir = 'Hollow Knight Silksong_Data\Mods\Mask'
$credits = Join-Path $BundleDir 'CREDITS.txt'

foreach ($path in @($credits, (Join-Path $source $dll), (Join-Path $source $shader))) {
    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { throw "Player Color package is missing $path." }
}
$masks = @(Get-ChildItem -LiteralPath (Join-Path $source $maskDir) -File -Filter '*.png' -Recurse)
if (-not $masks.Count) { throw 'Player Color package is missing the mask images.' }

$pluginDir = Join-Path $GameDir 'BepInEx\plugins'
$targetDll = Join-Path $GameDir $dll
if (Test-Path -LiteralPath $pluginDir -PathType Container) {
    $other = Get-ChildItem -LiteralPath $pluginDir -File -Filter 'silksong_PlayerColor.dll' -Recurse |
        Where-Object { $_.FullName -ne $targetDll } | Select-Object -First 1
    if ($other) {
        Write-Warning "Preserving Player Color at $($other.FullName). Skipped the bundled copy."
        return
    }
}
foreach ($relative in @($dll, $shader)) {
    $target = Join-Path $GameDir $relative
    if ((Test-Path -LiteralPath $target -PathType Leaf) -and
        (Get-FileHash -LiteralPath $target).Hash -ne (Get-FileHash -LiteralPath (Join-Path $source $relative)).Hash) {
        Write-Warning "Preserving a different Player Color installation at $target. Skipped the bundled copy."
        return
    }
}

$files = [ordered]@{ 'BepInEx\plugins\PlayerColor\CREDITS.txt' = $credits }
foreach ($mask in $masks) {
    $files[$mask.FullName.Substring($source.Length + 1)] = $mask.FullName
}
$files[$shader] = Join-Path $source $shader
$files[$dll] = Join-Path $source $dll
$added = 0
foreach ($relative in $files.Keys) {
    $target = Join-Path $GameDir $relative
    if ([IO.File]::Exists($target)) { continue }
    $parent = [IO.Path]::GetDirectoryName($target)
    [IO.Directory]::CreateDirectory($parent) | Out-Null
    $temp = [IO.Path]::Combine($parent, [IO.Path]::GetRandomFileName())
    try {
        [IO.File]::Copy($files[$relative], $temp)
        [IO.File]::Move($temp, $target)
    } finally {
        [IO.File]::Delete($temp)
    }
    $added++
}
Write-Host "    Player Color by PDE26jjk is installed ($added files added)." -ForegroundColor Green
