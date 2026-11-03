# Undoes install.ps1: SndVol.exe opens the Windows Volume Mixer again, and the installed copy and
# its saved window position are removed. Run it from an elevated PowerShell.
# A Debugger value for SndVol.exe that another program set is left alone.
#
# -IfeoRoots, -InstallDir and -DataDir are for tests\test_install.ps1 only.
param(
    [string[]]$IfeoRoots = @(
        'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options',
        'HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows NT\CurrentVersion\Image File Execution Options'),
    [string]$InstallDir = (Join-Path $env:ProgramFiles 'BetterVolumeMixer'),
    [string]$DataDir = (Join-Path $env:LOCALAPPDATA 'BetterVolumeMixer')
)

$ErrorActionPreference = 'Stop'
$testRun = $PSBoundParameters.ContainsKey('IfeoRoots')
if (-not $testRun) {
    $me = New-Object Security.Principal.WindowsPrincipal ([Security.Principal.WindowsIdentity]::GetCurrent())
    if (-not $me.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
        throw 'Run this from an elevated PowerShell (right-click PowerShell, "Run as administrator").'
    }
}

foreach ($root in $IfeoRoots) {
    $key = Join-Path $root 'SndVol.exe'
    if (-not (Test-Path $key)) { continue }
    $old = (Get-ItemProperty $key -Name Debugger -ErrorAction SilentlyContinue).Debugger
    if ($old -like '*BetterVolumeMixer.exe*') { Remove-ItemProperty $key -Name Debugger }
    $k = Get-Item $key
    if ($k.ValueCount -eq 0 -and $k.SubKeyCount -eq 0) { Remove-Item $key }
}

$exe = Join-Path $InstallDir 'BetterVolumeMixer.exe'
foreach ($p in @(Get-Process BetterVolumeMixer -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $exe })) {
    $p.CloseMainWindow() | Out-Null
    if (-not $p.WaitForExit(3000)) { $p.Kill(); $p.WaitForExit() }
}
if (Test-Path $InstallDir) { Remove-Item -Recurse -Force $InstallDir }
if (Test-Path $DataDir) { Remove-Item -Recurse -Force $DataDir }

"Uninstalled. SndVol.exe opens the Windows Volume Mixer again."
