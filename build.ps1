# Compiles bin\BetterVolumeMixer.exe (and, with -Tests, the test programs) with the .NET Framework
# compiler that ships with Windows 10. No SDK or package is needed.
# /target:winexe means no console window ever opens.
param([switch]$Tests)

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$bin = Join-Path $root 'bin'
New-Item -ItemType Directory -Force $bin | Out-Null

$app = @('CoreAudio.cs', 'AppInfo.cs', 'Mixer.cs', 'Theme.cs', 'ChannelStrip.cs', 'MixerForm.cs') |
    ForEach-Object { Join-Path $root "src\$_" }
$refs = @('/r:System.Drawing.dll', '/r:System.Windows.Forms.dll')

& $csc /nologo /optimize+ /target:winexe /platform:anycpu $refs "/out:$bin\BetterVolumeMixer.exe" $app (Join-Path $root 'src\Program.cs')
if ($LASTEXITCODE -ne 0) { throw "csc failed building BetterVolumeMixer.exe" }

if ($Tests) {
    $t = Join-Path $root 'tests'
    & $csc /nologo /target:winexe $refs "/out:$bin\MixerTests.exe" $app "$t\QuietWindows.cs" "$t\MixerTests.cs"
    if ($LASTEXITCODE -ne 0) { throw "csc failed building MixerTests.exe" }
    & $csc /nologo /target:winexe "/out:$bin\MixerProbe.exe" (Join-Path $root 'src\CoreAudio.cs') "$t\Probe.cs"
    if ($LASTEXITCODE -ne 0) { throw "csc failed building MixerProbe.exe" }
    & $csc /nologo /target:exe $refs "/out:$bin\HiddenDesktop.exe" "$t\HiddenDesktop.cs"
    if ($LASTEXITCODE -ne 0) { throw "csc failed building HiddenDesktop.exe" }
}
