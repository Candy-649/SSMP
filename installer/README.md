# One-click installer

Player instructions: [简体中文](../README.md) · [English](../README.en.md). This page covers the scripts and how to package them.

| File | What it is |
| --- | --- |
| `INSTALL.bat` | Starts `install.ps1`, preferring `pwsh` over `powershell`. Accepts `-GameDir` and returns the installer's exit code after the pause. |
| `install.ps1` | Finds the game, backs up the saves, installs the BepInEx loader and copies the plugin in, then checks the result. |
| `UPDATE.bat` / `update.ps1` | Updates an existing installation from the latest stable release of `JadeWithinInk/SSMP`. |
| `INSTALL.txt` | Offline player guide in Chinese, included in the release ZIP. |

## Building a release archive

The archive a player receives is **not** these scripts on their own — `install.ps1` refuses to run without the
two things below, and neither belongs in this repository:

```
<archive root>/
    INSTALL.bat
    INSTALL.txt
    install.ps1
    UPDATE.bat
    update.ps1
    install-player-color.ps1
    PlayerColor/                      <- PDE26jjk's cloak colour plugin and masks
        CREDITS.txt
        game/
    BepInEx_win_x64_<version>/        <- third-party binaries, not in this repo
    SSMP/
        SSMP.dll                      <- build output, not in this repo
        BouncyCastle.Cryptography.dll <- build output, not in this repo
```

Everything sits flat beside `install.ps1`, which locates both by pattern: a `BepInEx*` folder holding the loader
(BepInEx's release, unpacked) or a `BepInEx*.zip` next to it is accepted, and every `*.dll` in `SSMP/` is copied into
`BepInEx/plugins/SSMP`. The loader travels unpacked because Nexus Mods quarantines an upload that holds another
archive; `pack-npm.ps1` unpacks it from the release zip, whose hash it checks. Build the plugin with
`dotnet build SSMP/SSMP.csproj -c Release -p:LangVersion=preview` and take the DLLs from `bin/Release/`.

Verify the hash of `SSMP/SSMP.dll` inside the finished archive against the one you just built. A stale DLL in a
freshly named archive looks exactly like a fix that did not work.

### Bundling Player Color

Player Color 0.0.3 and Mask 0.0.1 by PDE26jjk ship with the installer. Release builds read the
checked-in files from `installer/vendor/player-color/`. To reproduce the vendor directory, get
the two original ZIPs from the [author's Files page](https://www.nexusmods.com/hollowknightsilksong/mods/645?tab=files)
and run this command from the repository root.

```powershell
./installer/import-player-color.ps1 -PlayerColorZip 'C:\Downloads\PlayerColor-645-0-0-3-1761726382.zip' -MaskZip 'C:\Downloads\Mask-645-0-0-1-1760551492.zip'
```

The importer verifies the archives against the pinned SHA-256 checksums and checks any existing
vendor files against those archives. The GitHub ZIP carries the files and credits under `PlayerColor/`. The Nexus ZIP puts the
DLL and shader under `BepInEx/plugins/` and the textures under `Hollow Knight Silksong_Data/Mods/Mask/`.

## Two things to keep this way

**Console output is English on purpose.** Windows PowerShell 5.1 reads a UTF-8 file without a BOM as ANSI, so any
other language turns into mojibake on a machine that has not been set up for it. `INSTALL.txt` carries the readable
explanation instead, and is Chinese on purpose.

**Keep the full play instructions in `INSTALL.txt`.** If the first-session flow changes, update the quick starts in both repository READMEs as well.

## Publishing a version

Record player-facing changes under `Unreleased` in [CHANGELOG.md](../CHANGELOG.md). For a new release, move those
entries into a dated `## [X.Y.Z] - YYYY-MM-DD` section and set `<Version>` in `SSMP/SSMP.csproj` to `X.Y.Z.0`.
Use third-level headings for categories and `- ` for each entry. GitHub keeps the headings and links, and Nexus
uses the entry text. Releases from before 0.5.27 use the [historical archive](CHANGES.txt).

Run `pwsh -NoProfile -File installer/test-release-changelog.ps1` from the repository root to check notes and
backfill behavior locally.

After the change is merged, tag that commit with `vX.Y.Z` and push the new tag to the fork. Assuming `origin` points
to the fork and `origin/main` is the intended release commit, run the following.

```
git tag vX.Y.Z origin/main
git push origin refs/tags/vX.Y.Z
```

The [Release workflow](../.github/workflows/publish.yml) builds the tagged commit, stages the installer and
publishes `silksong-coop-mod-X.Y.Z.zip` under [JadeWithinInk/SSMP Releases](https://github.com/JadeWithinInk/SSMP/releases). Players close the game and
run `UPDATE.bat` from the fork package to update the plugin. Players with an older offline package can
install the new ZIP with `INSTALL.bat` once and use its updater for later releases.

## Putting a release on the mod page

`pack-npm.ps1` stages a version in `dist-npm/`, and `pack-nexus.ps1` zips that stage into `dist-nexus/` for Nexus
Mods, laid out as the game folder (the loader at the top, the plugin in `BepInEx/plugins/SSMP`) and without the
installer or the updater: Nexus Mods quarantined every zip that held an archive or the scripts (see the top of
`pack-nexus.ps1`), so a player of the mod page unpacks it into the game folder. `upload-nexus.ps1` adds the zip of
the newest version in `dist-nexus/` to the mod page as the newest version of the file already there, through the
Nexus Mods API, so nobody uploads it by hand:

```
pwsh -NoProfile -ExecutionPolicy Bypass -File installer/upload-nexus.ps1
```

| File | What it is |
| --- | --- |
| `upload-nexus.ps1` | Checks the newest zip in `dist-nexus/`, adds it as the main file version, and fills missing changelog entries through that version. Stops without uploading when the file already has the version or a newer one. `-DryRun` shows the plan. |
| `nexus-file-description.txt` | The description each new version gets under it on the Files tab. |

It needs the page owner's personal API key from https://www.nexusmods.com/settings/api-keys. The script asks for it
once and keeps it encrypted for that Windows user in `%APPDATA%\silksong-coop-mod`; it never goes into the
repository. The page's first file is uploaded on the website; the API only adds versions to a file that exists.

## Putting a release on GitHub

To inspect the fork's ZIP locally, stage it with `pack-npm.ps1` and run a dry run. The ZIP is written to
`dist-github/`.

```
pwsh -NoProfile -File installer/upload-github.ps1 -Repo JadeWithinInk/SSMP -DryRun
```

| File | What it is |
| --- | --- |
| `upload-github.ps1` | Verifies the installer, updater, loader, dependencies and staged `SSMP.dll` inside the ZIP. The script attaches the ZIP to a draft and then publishes it. Rerunning the workflow can finish a draft from an interrupted release. |
| `github-release-notes.md` | The release description template. The script fills in `{version}` and `{changes}` from the matching changelog section. |

It borrows the login git already has for github.com from git's credential helper (Git Credential Manager), the way
git asks for it before a push, or takes `GITHUB_TOKEN` when that is set. The token is never printed, and is kept only
in git's credential store, where a push keeps it too. The owner has a second GitHub account, so the script stops
before changing anything when the login belongs to another account, and says how to make git forget it. In GitHub
Actions it takes the token GitHub gives the run, as `GITHUB_TOKEN`, which can release in that repository only and
can't be asked whose it is, so there it checks the repository instead of the account.
`SSMP_GITHUB_API_URL` points the script at a stand-in of the API for testing; git's login only goes to GitHub itself or
to a stand-in on this machine. None of these files is shipped to players.

## What it touches

The offline installer writes to the game folder, plus one backup of the save folder into `save-backups/` beside the script (the newest `$KeepBackups`
are kept; only files matching the name this script writes, in the folder this script made, are ever removed). No
registry writes, no system settings, no background services, and no network access at all: the loader comes with the
package, and the script stops if it is missing.
