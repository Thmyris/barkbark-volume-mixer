# Compiles bin\BarkBarkVolumeMixer.exe (and, with -Tests, the test programs) with the .NET Framework
# compiler that ships with Windows 10. No SDK or package is needed.
# /target:winexe means no console window ever opens.
param([switch]$Tests)

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$bin = Join-Path $root 'bin'
New-Item -ItemType Directory -Force $bin | Out-Null

$app = @('App.cs', 'BarkBarkUpdater.cs', 'UpdateDialog.cs', 'CoreAudio.cs', 'AppInfo.cs', 'Mixer.cs', 'Theme.cs', 'ChannelStrip.cs', 'TopBar.cs', 'Startup.cs', 'Settings.cs', 'DeviceGain.cs', 'SessionWatch.cs', 'AppLevels.cs', 'AppWindow.cs', 'MixerForm.cs') |
    ForEach-Object { Join-Path $root "src\$_" }
$refs = @('/r:System.Drawing.dll', '/r:System.Windows.Forms.dll', '/r:System.Web.Extensions.dll',
          '/r:System.IO.Compression.dll', '/r:System.IO.Compression.FileSystem.dll')

# A running copy (it stays in the tray) keeps its exe locked, but a locked file can still be
# renamed. Move it aside so the new build can be written; the running copy keeps its old file.
# Old builds are deleted once nothing runs them.
Get-ChildItem $bin -Filter 'BarkBarkVolumeMixer.old-*.exe' | ForEach-Object { Remove-Item $_.FullName -ErrorAction SilentlyContinue }
$main = Join-Path $bin 'BarkBarkVolumeMixer.exe'
if (Test-Path $main) {
    try { [IO.File]::Open($main, 'Open', 'ReadWrite', 'None').Dispose() }
    catch {
        Move-Item $main (Join-Path $bin ('BarkBarkVolumeMixer.old-{0}.exe' -f (Get-Date -Format 'yyyyMMdd-HHmmss')))
        'NOTE A running BarkBark Volume Mixer still uses the previous build. Exit it (tray icon > Exit) and start bin\BarkBarkVolumeMixer.exe again.'
    }
}

# assets\app.ico (drawn by tools\make_icon.py) is the exe's icon, which the window and tray use too.
& $csc /nologo /optimize+ /target:winexe /platform:anycpu $refs "/win32icon:$root\assets\app.ico" "/out:$bin\BarkBarkVolumeMixer.exe" $app (Join-Path $root 'src\Program.cs')
if ($LASTEXITCODE -ne 0) { throw "csc failed building BarkBarkVolumeMixer.exe" }

if ($Tests) {
    $t = Join-Path $root 'tests'
    & $csc /nologo /target:winexe $refs "/out:$bin\MixerTests.exe" $app "$t\QuietWindows.cs" "$t\FakeGitHub.cs" "$t\MixerTests.cs"
    if ($LASTEXITCODE -ne 0) { throw "csc failed building MixerTests.exe" }
    & $csc /nologo /target:winexe "/out:$bin\MixerProbe.exe" (Join-Path $root 'src\CoreAudio.cs') "$t\Probe.cs"
    if ($LASTEXITCODE -ne 0) { throw "csc failed building MixerProbe.exe" }
    & $csc /nologo /target:exe $refs "/out:$bin\HiddenDesktop.exe" "$t\HiddenDesktop.cs"
    if ($LASTEXITCODE -ne 0) { throw "csc failed building HiddenDesktop.exe" }
}
