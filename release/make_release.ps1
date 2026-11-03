# Makes a release of BarkBark Better Volume Mixer, as BBVideoCutter's build_portable_and_setup.bat
# does, from one build:
#   release\out\BetterVolumeMixer-Portable.zip   unzip anywhere and run (updates itself in place)
#   release\out\BetterVolumeMixer-Setup.exe      the installer (updates itself through the installer)
# then, when asked (or with -Publish), publishes both as GitHub release v<version> of
# Thmyris/better-volume-mixer, which is what the mixer's updater looks for. The version is
# App.Version in src\App.cs; the release notes are its "## <version>" section in CHANGELOG.md.
#
# Needs Inno Setup 6 (https://jrsoftware.org/isinfo.php) for the installer, and the GitHub CLI
# (gh, signed in) to publish. make_release.bat runs this by double-click.
param([switch]$Publish, [switch]$NoPublish)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$out = Join-Path $PSScriptRoot 'out'
$repo = 'Thmyris/better-volume-mixer'

$version = [regex]::Match((Get-Content (Join-Path $root 'src\App.cs') -Raw), 'Version = "([^"]+)"').Groups[1].Value
if (-not $version) { throw 'App.Version was not found in src\App.cs.' }
$tag = "v$version"
"Release $tag"

"[1/4] Building the exe..."
& (Join-Path $root 'build.ps1')

if (Test-Path $out) { Remove-Item -Recurse -Force $out }
New-Item -ItemType Directory -Force $out | Out-Null
Copy-Item (Join-Path $root 'bin\BetterVolumeMixer.exe') (Join-Path $out 'BetterVolumeMixer.exe')

"[2/4] Portable: BetterVolumeMixer-Portable.zip..."
$staging = Join-Path $out 'portable\BetterVolumeMixer'
New-Item -ItemType Directory -Force $staging | Out-Null
Copy-Item (Join-Path $out 'BetterVolumeMixer.exe') $staging
Compress-Archive -Path $staging -DestinationPath (Join-Path $out 'BetterVolumeMixer-Portable.zip') -Force
Remove-Item -Recurse -Force (Join-Path $out 'portable')

"[3/4] Installer: BetterVolumeMixer-Setup.exe..."
$iscc = @('C:\Program Files (x86)\Inno Setup 6\ISCC.exe', 'C:\Program Files\Inno Setup 6\ISCC.exe') | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { throw 'Inno Setup 6 was not found. Install it from https://jrsoftware.org/isinfo.php; the portable zip is made.' }
& $iscc /Q "/DMyAppVersion=$version" (Join-Path $PSScriptRoot 'installer.iss')
if ($LASTEXITCODE -ne 0) { throw "Inno Setup failed (exit code $LASTEXITCODE)." }
Remove-Item (Join-Path $out 'BetterVolumeMixer.exe')
"Ready in release\out:"
Get-ChildItem $out | ForEach-Object { "  {0}  ({1:N0} KB)" -f $_.Name, ($_.Length / 1KB) }

"[4/4] Publishing..."
if ($NoPublish) { 'Not published (-NoPublish).'; return }
$changelog = Get-Content (Join-Path $root 'CHANGELOG.md') -Raw
$m = [regex]::Match($changelog, "(?ms)^## $([regex]::Escape($version))\s*\r?\n(.*?)(?=^## |\z)")
if (-not $m.Success) { throw "CHANGELOG.md has no '## $version' section for the release notes." }
$notes = Join-Path $out 'notes.md'
Set-Content -Path $notes -Value $m.Groups[1].Value.Trim() -Encoding UTF8
if (-not (Get-Command gh -ErrorAction SilentlyContinue)) { 'The GitHub CLI (gh) is not installed: upload the two files to a new release yourself.'; return }
& gh release view $tag --repo $repo *> $null
if ($LASTEXITCODE -eq 0) { throw "Release $tag already exists. Raise App.Version in src\App.cs (and add its CHANGELOG.md section) first." }
# The release's tag goes on the commit GitHub has: it must be this one.
$head = (& git -C $root rev-parse HEAD).Trim()
& git -C $root fetch --quiet origin
$remote = (& git -C $root rev-parse origin/main 2>$null)
if ($head -ne "$remote".Trim()) { throw "This commit ($($head.Substring(0, 7))) is not on GitHub's main yet: push it first (git push)." }
if (-not $Publish) {
    $answer = Read-Host "Publish $tag to GitHub ($repo) now? (y/n)"
    if ($answer -notmatch '^(y|yes)$') { 'Not published.'; return }
}
& gh release create $tag (Join-Path $out 'BetterVolumeMixer-Setup.exe') (Join-Path $out 'BetterVolumeMixer-Portable.zip') `
    --repo $repo --target $head --title "$tag" --notes-file $notes
if ($LASTEXITCODE -ne 0) { throw 'gh release create failed.' }
"Published $tag. Running copies find it within a day, or at once with Check for updates."
