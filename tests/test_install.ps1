# Tests install.ps1 and uninstall.ps1 without touching the system: the "Image File Execution
# Options" roots are scratch keys under HKCU\Software\BetterVolumeMixerTest, and the install folder
# and data folder are under tests\out. Needs no admin rights.
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$out = Join-Path $PSScriptRoot 'out\install'
$scratch = 'HKCU:\Software\BetterVolumeMixerTest'
$roots = @("$scratch\Native", "$scratch\Wow")
$dir = Join-Path $out 'Program Files\BetterVolumeMixer'
$data = Join-Path $out 'data'
$failures = 0

function Report([bool]$ok, [string]$what, [string]$detail) {
    if (-not $ok) { $script:failures++ }
    $tag = if ($ok) { 'PASS' } else { 'FAIL' }
    "$tag install: $what  [$detail]"
}
function Debugger($r) { (Get-ItemProperty (Join-Path $r 'SndVol.exe') -Name Debugger -ErrorAction SilentlyContinue).Debugger }

# Runs the installed exe on a hidden desktop (tests\HiddenDesktop.cs, built by build.ps1 -Tests)
# and returns once its window is up. $null when HiddenDesktop.exe has not been built.
$hidden = Join-Path $root 'bin\HiddenDesktop.exe'
function Start-Held($exe) {
    if (-not (Test-Path $hidden)) { return $null }
    $psi = New-Object Diagnostics.ProcessStartInfo $hidden, "hold 20 `"$exe`""
    $psi.EnvironmentVariables['BETTERVOLUMEMIXER_DATA'] = $data
    $psi.UseShellExecute = $false
    $psi.CreateNoWindow = $true
    $psi.RedirectStandardOutput = $true
    $p = [Diagnostics.Process]::Start($psi)
    @{ Process = $p; First = $p.StandardOutput.ReadLine() }   # "pid=<n>" once the window is up
}
# Waits for the held copy to end; "exit_code=0" means it exited by itself (the message), not killed.
function Finish-Held($held, [string]$what) {
    if ($null -eq $held) { "SKIP install: $what  [HiddenDesktop.exe not built; run tests\run_tests.ps1]"; return }
    $rest = $held.Process.StandardOutput.ReadToEnd().Trim()
    $held.Process.WaitForExit()
    Report ($held.First -like 'pid=*' -and $rest -eq 'exit_code=0') $what "$($held.First) $rest"
}

& (Join-Path $root 'build.ps1')
if (Test-Path $scratch) { Remove-Item -Recurse -Force $scratch }
if (Test-Path $out) { Remove-Item -Recurse -Force $out }
foreach ($r in $roots) { New-Item -Force $r | Out-Null }
New-Item -ItemType Directory -Force $data | Out-Null
Set-Content (Join-Path $data 'window.txt') '1 2 3'

try {
    $exe = Join-Path $dir 'BetterVolumeMixer.exe'
    & (Join-Path $root 'install.ps1') -IfeoRoots $roots -InstallDir $dir -NoBuild | Out-Null
    Report (Test-Path $exe) 'copies the exe' $exe
    foreach ($r in $roots) { Report ((Debugger $r) -eq "`"$exe`"") "sets the SndVol.exe Debugger value ($(Split-Path $r -Leaf))" (Debugger $r) }

    $held = Start-Held $exe
    & (Join-Path $root 'install.ps1') -IfeoRoots $roots -InstallDir $dir -NoBuild | Out-Null
    Report ((Debugger $roots[0]) -eq "`"$exe`"") 'installing again works' (Debugger $roots[0])
    Finish-Held $held 'installing again makes the running copy exit cleanly before replacing it'

    # Another program's redirect is not replaced without -Force.
    Set-ItemProperty (Join-Path $roots[0] 'SndVol.exe') -Name Debugger -Value 'C:\Other\other.exe'
    $refused = $false
    try { & (Join-Path $root 'install.ps1') -IfeoRoots $roots -InstallDir $dir -NoBuild | Out-Null } catch { $refused = $true }
    Report ($refused -and (Debugger $roots[0]) -eq 'C:\Other\other.exe') "leaves another program's redirect alone" (Debugger $roots[0])
    & (Join-Path $root 'install.ps1') -IfeoRoots $roots -InstallDir $dir -NoBuild -Force | Out-Null
    Report ((Debugger $roots[0]) -eq "`"$exe`"") '-Force replaces it' (Debugger $roots[0])

    # Uninstall: removes our value and key, the folder and the data; keeps a key with other values.
    Set-ItemProperty (Join-Path $roots[1] 'SndVol.exe') -Name OtherValue -Value 1
    $held = Start-Held $exe
    & (Join-Path $root 'uninstall.ps1') -IfeoRoots $roots -InstallDir $dir -DataDir $data | Out-Null
    Finish-Held $held 'uninstall makes the running copy exit cleanly before removing it'
    Report (-not (Test-Path (Join-Path $roots[0] 'SndVol.exe'))) 'uninstall removes the key it emptied' ''
    Report ((Test-Path (Join-Path $roots[1] 'SndVol.exe')) -and -not (Debugger $roots[1])) 'uninstall keeps a key with other values, without our Debugger' ''
    Report (-not (Test-Path $dir)) 'uninstall removes the installed copy' $dir
    Report (-not (Test-Path $data)) 'uninstall removes the saved window position' $data

    # Uninstall leaves another program's redirect alone.
    New-Item -Force (Join-Path $roots[0] 'SndVol.exe') | Out-Null
    Set-ItemProperty (Join-Path $roots[0] 'SndVol.exe') -Name Debugger -Value 'C:\Other\other.exe'
    & (Join-Path $root 'uninstall.ps1') -IfeoRoots $roots -InstallDir $dir -DataDir $data | Out-Null
    Report ((Debugger $roots[0]) -eq 'C:\Other\other.exe') "uninstall leaves another program's redirect alone" (Debugger $roots[0])
} finally {
    if (Test-Path $scratch) { Remove-Item -Recurse -Force $scratch }
}
"install failures=$failures"
exit $failures
