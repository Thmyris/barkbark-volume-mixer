# End-to-end tests against the real Windows audio stack. Nothing is audible (the probe apps never
# start their streams), and no window appears or takes focus: the in-process tests keep their window
# transparent, off-screen and unable to activate; the real exe runs on a separate, never-shown desktop.
#
# 1. MixerTests.exe: the mixer window with probe apps (see tests\MixerTests.cs for the list).
# 2. Process start-up baseline: how long an empty .NET Framework exe takes to start.
# 3. The real BarkBarkVolumeMixer.exe, started the way Windows starts it in place of SndVol.exe:
#    window time, single copy (a second start hands over and exits), the X button with no taskbar
#    to hide in, and the exit request the install scripts send. Then the hidden start (/tray) that
#    "Start with Windows" uses.
# 4. install.ps1 and uninstall.ps1, against scratch registry keys (tests\test_install.ps1).
#
# The real exe runs on its own desktop, so it is a separate copy from one the user has running,
# and anything it writes (settings, errors.log) goes to tests\out\data-real (BARKBARKVOLUMEMIXER_DATA,
# set for the test processes only), not to the user's folder.
#
# -SoundDevice: part of the name of the one output device the meter test may play a quiet tone
# (-30 dBFS, about 3 seconds) on. The default matches "1.monitor (NVIDIA ...)", the screen you mute
# with its remote. No other device ever gets sound; '' skips the sound test.
param([string]$SoundDevice = 'monitor')
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$bin = Join-Path $root 'bin'
$out = Join-Path $PSScriptRoot 'out'
$startupBudgetMs = 1000
$failures = 0

& (Join-Path $root 'build.ps1') -Tests
if (Test-Path $out) { Remove-Item -Recurse -Force $out }
New-Item -ItemType Directory -Force $out | Out-Null
$dataReal = Join-Path $out 'data-real'

# $dataDir, when given, is set as BARKBARKVOLUMEMIXER_DATA for that process (and the ones it starts) only.
function Run-Exe($exe, [string]$arguments, $timeoutMs, $dataDir) {
    $psi = New-Object Diagnostics.ProcessStartInfo $exe, $arguments
    if ($dataDir) { $psi.EnvironmentVariables['BARKBARKVOLUMEMIXER_DATA'] = $dataDir }
    $psi.UseShellExecute = $false
    $psi.CreateNoWindow = $true
    $psi.RedirectStandardOutput = $true
    $p = [Diagnostics.Process]::Start($psi)
    $stdout = $p.StandardOutput.ReadToEndAsync()
    if (-not $p.WaitForExit($timeoutMs)) { $p.Kill(); throw "$exe timed out" }
    $p.WaitForExit()
    $code = $p.ExitCode
    $p.Dispose()
    @{ Code = $code; Out = $stdout.Result }
}

function Report([bool]$ok, [string]$what, [string]$detail) {
    if (-not $ok) { $script:failures++ }
    $tag = if ($ok) { 'PASS' } else { 'FAIL' }
    "$tag $what  [$detail]"
}

# 1. In-process window tests.
$r = Run-Exe (Join-Path $bin 'MixerTests.exe') "`"$out`" `"$SoundDevice`"" 300000
Get-Content (Join-Path $out 'results.txt')
$failures += $r.Code

# 2. Start-up baseline.
$times = foreach ($i in 1..3) {
    $sw = [Diagnostics.Stopwatch]::StartNew()
    Run-Exe (Join-Path $bin 'MixerProbe.exe') 'noop' 10000 | Out-Null
    $sw.ElapsedMilliseconds
}
"INFO an empty .NET Framework exe starts and exits in $(($times | Measure-Object -Minimum).Minimum) ms (best of 3)"

# 3. The real exe on a hidden desktop.
$sndvol = Join-Path $env:WINDIR 'System32\SndVol.exe'
$png = Join-Path $out 'snapshot-real.png'
$r = Run-Exe (Join-Path $bin 'HiddenDesktop.exe') "`"$png`" `"$(Join-Path $bin 'BarkBarkVolumeMixer.exe')`" `"$sndvol`" -f 12345678" 60000 $dataReal
$line = $r.Out.Trim()
"INFO real exe: $line"
$h = @{}
foreach ($pair in ($line -replace ' title=.*$', '') -split ' ') { $k, $v = $pair -split '=', 2; $h[$k] = $v }
$title = if ($line -match 'title=(.*)$') { $Matches[1] } else { '' }
Report ([int]$h['window_ms'] -ge 0 -and [int]$h['window_ms'] -le $startupBudgetMs) "real exe: window up within $startupBudgetMs ms when started with SndVol's arguments" "$($h['window_ms']) ms"
Report ($title -like 'BarkBark Volume Mixer*') 'real exe: window title' $title
$wantHeight = [Math]::Round(506 * [int]$h['dpi'] / 96)   # MixerForm.ColumnsHeight
# Past 10 apps (whatever is playing on this PC) the window is taller by the scroll bar under them.
$withBar = $wantHeight + [int]$h['hbar']
Report ([int]$h['height'] -eq $wantHeight -or [int]$h['height'] -eq $withBar) "real exe: window sized for the screen's DPI ($($h['dpi']))" "$($h['width'])x$($h['height']), height should be $wantHeight, or $withBar with the scroll bar"
Report ([int]$h['second_code'] -eq 0 -and [int]$h['second_exit_ms'] -ge 0 -and [int]$h['second_exit_ms'] -le $startupBudgetMs) 'real exe: a second start hands over to the first and exits' "code $($h['second_code']) after $($h['second_exit_ms']) ms"
Report ([int]$h['windows'] -eq 1) 'real exe: still exactly one window' $h['windows']
Report ([int]$h['taskbar'] -eq 0) "real exe: the test desktop has no taskbar, so the test copy's tray icon cannot reach yours" $h['taskbar']
Report ([int]$h['x_closed'] -eq 1) 'real exe: with no taskbar to hide in, the X button exits cleanly' $h['x_closed']
Report ([int]$h['exit_closed'] -eq 1) 'real exe: exits cleanly on the exit request the install scripts send' $h['exit_closed']
Report ([int]$h['centered'] -eq 1) 'real exe: opens in the middle of the screen' $h['centered']

# 3b. The real exe started the way "Start with Windows" starts it (/tray), on a hidden desktop.
$dataTray = Join-Path $out 'data-tray'
New-Item -ItemType Directory -Force $dataTray | Out-Null
$r = Run-Exe (Join-Path $bin 'HiddenDesktop.exe') "tray `"$(Join-Path $bin 'BarkBarkVolumeMixer.exe')`"" 60000 $dataTray
$line = $r.Out.Trim()
"INFO hidden start: $line"
$h = @{}
foreach ($pair in $line -split ' ') { $k, $v = $pair -split '=', 2; $h[$k] = $v }
Report ($line -like 'ready_ms=*') 'hidden start: the test ran' $line
Report ([int]$h['ready_ms'] -ge 0 -and [int]$h['ready_ms'] -le $startupBudgetMs) "hidden start: running within $startupBudgetMs ms" "$($h['ready_ms']) ms"
Report ([int]$h['hidden_windows'] -eq 0) 'hidden start: no window shows' "$($h['hidden_windows']) visible windows"
Report ([int]$h['unshown_exit'] -eq 1) 'hidden start: exits on request without ever opening' $h['unshown_exit']
Report ([int]$h['tray_again_code'] -eq 0 -and [int]$h['tray_again_windows'] -eq 0) 'hidden start: a second hidden start exits and does not open the running copy' "code $($h['tray_again_code']), $($h['tray_again_windows']) visible windows"
Report ([int]$h['handover_code'] -eq 0 -and [int]$h['shown_ms'] -ge 0 -and [int]$h['shown_ms'] -le $startupBudgetMs) 'hidden start: starting the program normally opens the hidden copy' "code $($h['handover_code']), shown after $($h['shown_ms']) ms"
Report ([int]$h['shown_centered'] -eq 1) 'hidden start: it opens in the middle of the screen' $h['shown_centered']
Report ([int]$h['exit_closed'] -eq 1) 'hidden start: exits cleanly on the install scripts'' request' $h['exit_closed']

# 3c. The right-click menu's "Properties" command, run for real on a hidden desktop: the
#     shown device's Properties dialog must open (it is closed again without changes).
$idFile = Join-Path $out 'device-id.txt'
if (Test-Path $idFile) {
    $id = (Get-Content $idFile -TotalCount 1).Trim()
    $props = Join-Path $out 'snapshot-properties.png'
    $r = Run-Exe (Join-Path $bin 'HiddenDesktop.exe') "window `"$props`" `"$env:WINDIR\System32\rundll32.exe shell32.dll,Control_RunDLL mmsys.cpl,,$id,general`"" 30000
    $line = $r.Out.Trim()
    Report ($line -like 'title=* Properties') "menus: Properties opens the device's Properties dialog (see snapshot-properties.png)" $line
} else { "SKIP menus: no device-id.txt from the window tests" }

# 4. install.ps1 / uninstall.ps1 against scratch registry keys and folders.
& (Join-Path $PSScriptRoot 'test_install.ps1')
$failures += $LASTEXITCODE

"TOTAL failures=$failures"
exit $failures
