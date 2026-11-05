# Undoes install.ps1: SndVol.exe opens the Windows Volume Mixer again, and the installed copy and
# its saved window position are removed. Run it from an elevated PowerShell.
# A Debugger value for SndVol.exe that another program set is left alone. "Start with Windows"
# goes too when it starts the installed copy; one that starts another copy (bin) stays.
#
# -IfeoRoots, -InstallDir, -DataDir, -RunKey and -ApprovedKey are for tests\test_install.ps1 only.
param(
    [string[]]$IfeoRoots = @(
        'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options',
        'HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows NT\CurrentVersion\Image File Execution Options'),
    [string]$InstallDir = (Join-Path $env:ProgramFiles 'BarkBarkVolumeMixer'),
    [string]$DataDir = (Join-Path $env:LOCALAPPDATA 'BarkBarkVolumeMixer'),
    [string]$RunKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run',
    [string]$ApprovedKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run'
)

$ErrorActionPreference = 'Stop'

# Asks running copies of $exe to exit through the event each copy listens on (its window may be
# hidden in the tray, so it cannot just be closed), and ends any still running after 3 seconds.
function Stop-Mixer($exe) {
    foreach ($p in @(Get-Process BarkBarkVolumeMixer -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $exe })) {
        $request = $null
        if ([Threading.EventWaitHandle]::TryOpenExisting("Local\BarkBarkVolumeMixer.Exit.$($p.Id)", [ref]$request)) {
            $request.Set() | Out-Null
            $request.Dispose()
        }
        if (-not $p.WaitForExit(3000)) { $p.Kill(); $p.WaitForExit() }
    }
}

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
    if ($old -like '*BarkBarkVolumeMixer.exe*') { Remove-ItemProperty $key -Name Debugger }
    $k = Get-Item $key
    if ($k.ValueCount -eq 0 -and $k.SubKeyCount -eq 0) { Remove-Item $key }
}

$exe = Join-Path $InstallDir 'BarkBarkVolumeMixer.exe'
if ((Get-ItemProperty $RunKey -Name BarkBarkVolumeMixer -ErrorAction SilentlyContinue).BarkBarkVolumeMixer -eq "`"$exe`" /tray") {
    Remove-ItemProperty $RunKey -Name BarkBarkVolumeMixer
    Remove-ItemProperty $ApprovedKey -Name BarkBarkVolumeMixer -ErrorAction SilentlyContinue   # Task Manager's switch for it
}

Stop-Mixer $exe
if (Test-Path $InstallDir) { Remove-Item -Recurse -Force $InstallDir }
if (Test-Path $DataDir) { Remove-Item -Recurse -Force $DataDir }

"Uninstalled. SndVol.exe opens the Windows Volume Mixer again."
