# End-to-end tests against the real Windows audio stack. Nothing is audible (the probe apps never
# start their streams), and no window appears or takes focus: the in-process tests keep their window
# transparent, off-screen and unable to activate; the real exe runs on a separate, never-shown desktop.
#
# 1. MixerTests.exe: the mixer window with probe apps (see tests\MixerTests.cs for the list).
# 2. Process start-up baseline: how long an empty .NET Framework exe takes to start.
# 3. The real BetterVolumeMixer.exe, started the way Windows starts it in place of SndVol.exe:
#    window time, single copy (a second start hands over and exits), and a clean close.
# 4. install.ps1 and uninstall.ps1, against scratch registry keys (tests\test_install.ps1).
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$bin = Join-Path $root 'bin'
$out = Join-Path $PSScriptRoot 'out'
$startupBudgetMs = 1000
$failures = 0

& (Join-Path $root 'build.ps1') -Tests
if (Test-Path $out) { Remove-Item -Recurse -Force $out }
New-Item -ItemType Directory -Force $out | Out-Null

function Run-Exe($exe, [string]$arguments, $timeoutMs) {
    $psi = New-Object Diagnostics.ProcessStartInfo $exe, $arguments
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
$r = Run-Exe (Join-Path $bin 'MixerTests.exe') "`"$out`"" 300000
Get-Content (Join-Path $out 'results.txt')
$failures += $r.Code

# 2. Start-up baseline.
$times = foreach ($i in 1..3) {
    $sw = [Diagnostics.Stopwatch]::StartNew()
    Run-Exe (Join-Path $bin 'MixerProbe.exe') 'noop' 10000 | Out-Null
    $sw.ElapsedMilliseconds
}
"INFO an empty .NET Framework exe starts and exits in $(($times | Measure-Object -Minimum).Minimum) ms (best of 3)"

# 3. The real exe on a hidden desktop. It shares the single-copy lock with a mixer the user has
# open, so skip this part while one runs. Its window position is saved on close; put the user's
# saved state back afterwards.
if (Get-Process BetterVolumeMixer -ErrorAction SilentlyContinue) {
    "SKIP real exe: a Better Volume Mixer is running"
} else {
    $data = Join-Path $env:LOCALAPPDATA 'BetterVolumeMixer'
    $placement = Join-Path $data 'window.txt'
    $hadData = Test-Path $data
    $savedPlacement = if (Test-Path $placement) { [IO.File]::ReadAllBytes($placement) } else { $null }
    try {
        if ($savedPlacement) { Remove-Item $placement }   # first-start size; put back below
        $sndvol = Join-Path $env:WINDIR 'System32\SndVol.exe'
        $png = Join-Path $out 'snapshot-real.png'
        $r = Run-Exe (Join-Path $bin 'HiddenDesktop.exe') "`"$png`" `"$(Join-Path $bin 'BetterVolumeMixer.exe')`" `"$sndvol`" -f 12345678" 60000
        $line = $r.Out.Trim()
        "INFO real exe: $line"
        $h = @{}
        foreach ($pair in ($line -replace ' title=.*$', '') -split ' ') { $k, $v = $pair -split '=', 2; $h[$k] = $v }
        $title = if ($line -match 'title=(.*)$') { $Matches[1] } else { '' }
        Report ([int]$h['window_ms'] -ge 0 -and [int]$h['window_ms'] -le $startupBudgetMs) "real exe: window up within $startupBudgetMs ms when started with SndVol's arguments" "$($h['window_ms']) ms"
        Report ($title -like 'Volume Mixer*') 'real exe: window title' $title
        $wantHeight = [Math]::Round(470 * [int]$h['dpi'] / 96)
        Report ([int]$h['height'] -eq $wantHeight) "real exe: window sized for the screen's DPI ($($h['dpi']))" "$($h['width'])x$($h['height']), height should be $wantHeight"
        Report ([int]$h['second_code'] -eq 0 -and [int]$h['second_exit_ms'] -ge 0 -and [int]$h['second_exit_ms'] -le $startupBudgetMs) 'real exe: a second start hands over to the first and exits' "code $($h['second_code']) after $($h['second_exit_ms']) ms"
        Report ([int]$h['windows'] -eq 1) 'real exe: still exactly one window' $h['windows']
        Report ([int]$h['closed'] -eq 1) 'real exe: closes cleanly' $h['closed']
    } finally {
        if ($savedPlacement) { [IO.File]::WriteAllBytes($placement, $savedPlacement) }
        elseif (Test-Path $placement) { Remove-Item $placement }
        if (-not $hadData -and (Test-Path $data) -and -not (Get-ChildItem $data)) { Remove-Item $data }
    }
}

# 4. install.ps1 / uninstall.ps1 against scratch registry keys and folders.
& (Join-Path $PSScriptRoot 'test_install.ps1')
$failures += $LASTEXITCODE

"TOTAL failures=$failures"
exit $failures
