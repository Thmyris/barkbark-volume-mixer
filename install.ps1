# Makes Better Volume Mixer open everywhere Windows would open the old Volume Mixer (SndVol.exe):
# the taskbar speaker's "Open Volume mixer", Win+R "sndvol", shortcuts, and other programs.
#
# Run it from an elevated PowerShell ("Run as administrator"). It
#   1. builds bin\BetterVolumeMixer.exe and copies it to Program Files\BetterVolumeMixer
#      (a folder only administrators can change, because Windows will run this exe in place of a
#      system program);
#   2. sets the "Image File Execution Options" Debugger value for SndVol.exe, which makes Windows
#      start this exe whenever anything starts SndVol.exe. Process Explorer replaces Task Manager
#      the same way. SndVol.exe itself is not touched.
# uninstall.ps1 undoes both.
#
# -IfeoRoots and -InstallDir are for tests\test_install.ps1 only (a scratch registry key and folder).
param(
    [switch]$Force,   # replace a Debugger value for SndVol.exe that another program set
    [string[]]$IfeoRoots = @(
        'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options',
        'HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows NT\CurrentVersion\Image File Execution Options'),
    [string]$InstallDir = (Join-Path $env:ProgramFiles 'BetterVolumeMixer'),
    [switch]$NoBuild
)

$ErrorActionPreference = 'Stop'
$testRun = $PSBoundParameters.ContainsKey('IfeoRoots')
if (-not $testRun) {
    $me = New-Object Security.Principal.WindowsPrincipal ([Security.Principal.WindowsIdentity]::GetCurrent())
    if (-not $me.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
        throw 'Run this from an elevated PowerShell (right-click PowerShell, "Run as administrator").'
    }
}

if (-not $NoBuild) { & (Join-Path $PSScriptRoot 'build.ps1') }
$exe = Join-Path $InstallDir 'BetterVolumeMixer.exe'
$debugger = "`"$exe`""

# Refuse to replace another program's SndVol.exe redirect unless told to.
foreach ($root in $IfeoRoots) {
    $key = Join-Path $root 'SndVol.exe'
    $old = (Get-ItemProperty $key -Name Debugger -ErrorAction SilentlyContinue).Debugger
    if ($old -and $old -notlike '*BetterVolumeMixer.exe*' -and -not $Force) {
        throw "SndVol.exe is already redirected to: $old`nRun again with -Force to replace that."
    }
}

# A running copy keeps the exe file open: ask it to close (it saves its window position), then copy.
New-Item -ItemType Directory -Force $InstallDir | Out-Null
foreach ($p in @(Get-Process BetterVolumeMixer -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $exe })) {
    $p.CloseMainWindow() | Out-Null
    if (-not $p.WaitForExit(3000)) { $p.Kill(); $p.WaitForExit() }
}
Copy-Item (Join-Path $PSScriptRoot 'bin\BetterVolumeMixer.exe') $exe -Force

foreach ($root in $IfeoRoots) {
    $key = Join-Path $root 'SndVol.exe'
    if (-not (Test-Path $key)) { New-Item $key | Out-Null }
    Set-ItemProperty $key -Name Debugger -Value $debugger
}

"Installed. $exe now opens wherever SndVol.exe would. Undo with uninstall.ps1."
