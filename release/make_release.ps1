# Makes a release of BarkBark Volume Mixer (the BarkBark suite's standard: apps/README.md in the BarkBark suite
# assets). From one build:
#   release\out\BarkBarkVolumeMixer-Setup.exe                   installer that also replaces the Windows volume mixer
#   release\out\BarkBarkVolumeMixer-Setup-KeepWindowsMixer.exe  installer for the app alone (Windows' mixer stays)
#   release\out\BarkBarkVolumeMixer.exe                         the standalone exe: run it from anywhere
#   release\out\BarkBarkVolumeMixer-Portable.zip                the same exe in a folder; the updater of a
#                                                               standalone copy downloads this
# (both installers from Inno Setup 6, release\installer.iss), then, when asked (or with -Publish), publishes them all as GitHub release v<version> of Thmyris/barkbark-volume-mixer,
# which the app's updater finds. The release notes are the version's "## v<version>" (or "## <version>") section in
# CHANGELOG.md. make_release.bat runs this by double-click.
#
# Made by new_app_release.py; edit the settings below when the app changes.
param([switch]$Publish, [switch]$NoPublish)
$ErrorActionPreference = 'Stop'

# ---- the app ----
$App = @{
    Name           = 'BarkBark Volume Mixer'
    # The file names: BarkBarkVolumeMixer.exe, BarkBarkVolumeMixer-Setup.exe, BarkBarkVolumeMixer-Portable.zip.
    Short          = 'BarkBarkVolumeMixer'
    Repo           = 'Thmyris/barkbark-volume-mixer'
    # Where the version is written (relative to the project root), and a regex whose first group is it.
    VersionFile    = 'src\App.cs'
    VersionPattern = 'Version = "([^"]+)"'
    # Run in the project root by cmd; builds what Files names.
    Build          = 'powershell -NoProfile -ExecutionPolicy Bypass -File build.ps1'
    # What ships, relative to the project root ("folder\*" for a folder's contents).
    Files          = @('bin\BarkBarkVolumeMixer.exe')
}

$root = Split-Path $PSScriptRoot -Parent
$out = Join-Path $PSScriptRoot 'out'
$version = [regex]::Match((Get-Content (Join-Path $root $App.VersionFile) -Raw), $App.VersionPattern).Groups[1].Value
if (-not $version) { throw "No version found in $($App.VersionFile) with $($App.VersionPattern)." }
$tag = "v$version"
"Release $($App.Name) $tag"

"[1/4] Building..."
Push-Location $root
try {
    & cmd /c $App.Build
    if ($LASTEXITCODE -ne 0) { throw "The build failed (exit code $LASTEXITCODE)." }
} finally { Pop-Location }

if (Test-Path $out) { Remove-Item -Recurse -Force $out }
$stage = Join-Path $out "stage\$($App.Short)"
New-Item -ItemType Directory -Force $stage | Out-Null
foreach ($f in $App.Files) { Copy-Item -Path (Join-Path $root $f) -Destination $stage -Recurse -Force }
if (-not (Test-Path (Join-Path $stage "$($App.Short).exe"))) { throw "The build has no $($App.Short).exe among the Files to ship." }

"[2/4] Portable: $($App.Short)-Portable.zip..."
Compress-Archive -Path $stage -DestinationPath (Join-Path $out "$($App.Short)-Portable.zip") -Force

"    Standalone: $($App.Short).exe..."
Copy-Item (Join-Path $stage "$($App.Short).exe") $out

"[3/4] Installers: $($App.Short)-Setup.exe (replaces the Windows mixer), $($App.Short)-Setup-KeepWindowsMixer.exe..."
$iscc = @('C:\Program Files (x86)\Inno Setup 6\ISCC.exe', 'C:\Program Files\Inno Setup 6\ISCC.exe') | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { throw 'Inno Setup 6 was not found. Install it from https://jrsoftware.org/isinfo.php; the portable zip and exe are made.' }
foreach ($replace in 1, 0) {
    & $iscc /Q "/DMyAppVersion=$version" "/DReplaceSndVol=$replace" (Join-Path $PSScriptRoot 'installer.iss')
    if ($LASTEXITCODE -ne 0) { throw "Inno Setup failed (exit code $LASTEXITCODE)." }
}
Remove-Item -Recurse -Force (Join-Path $out 'stage')
"Ready in release\out:"
Get-ChildItem $out | ForEach-Object { "  {0}  ({1:N0} KB)" -f $_.Name, ($_.Length / 1KB) }

"[4/4] Publishing..."
if ($NoPublish) { 'Not published (-NoPublish).'; return }
$changelog = Get-Content (Join-Path $root 'CHANGELOG.md') -Raw
$m = [regex]::Match($changelog, "(?ms)^## v?$([regex]::Escape($version))\s*\r?\n(.*?)(?=^## |\z)")
if (-not $m.Success) { throw "CHANGELOG.md has no '## $version' section for the release notes." }
$notes = Join-Path $out 'notes.md'
Set-Content -Path $notes -Value $m.Groups[1].Value.Trim() -Encoding UTF8
if (-not (Get-Command gh -ErrorAction SilentlyContinue)) { 'The GitHub CLI (gh) is not installed: upload the two files to a new release yourself.'; return }
& gh release view $tag --repo $App.Repo *> $null
if ($LASTEXITCODE -eq 0) { throw "Release $tag already exists. Raise the version in $($App.VersionFile) (and add its CHANGELOG.md section) first." }
# The release's tag goes on the commit GitHub has: it must be this one.
$head = (& git -C $root rev-parse HEAD).Trim()
& git -C $root fetch --quiet origin
$branch = (& git -C $root rev-parse --abbrev-ref HEAD).Trim()
$remote = (& git -C $root rev-parse "origin/$branch" 2>$null)
if ($head -ne "$remote".Trim()) { throw "This commit ($($head.Substring(0, 7))) is not on GitHub yet: push it first (git push)." }
if (-not $Publish) {
    $answer = Read-Host "Publish $tag to GitHub ($($App.Repo)) now? (y/n)"
    if ($answer -notmatch '^(y|yes)$') { 'Not published.'; return }
}
$assets = "$($App.Short)-Setup.exe", "$($App.Short)-Setup-KeepWindowsMixer.exe", "$($App.Short).exe", "$($App.Short)-Portable.zip" |
    ForEach-Object { Join-Path $out $_ }
& gh release create $tag @assets `
    --repo $App.Repo --target $head --title "$tag" --notes-file $notes
if ($LASTEXITCODE -ne 0) { throw 'gh release create failed.' }
"Published $tag. Running copies find it within a day, or at once with Check for updates."
