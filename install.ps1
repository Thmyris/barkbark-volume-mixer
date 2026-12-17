# Makes BarkBark Volume Mixer open everywhere Windows would open the old Volume Mixer (SndVol.exe):
# the taskbar speaker's "Open Volume mixer", Win+R "sndvol", shortcuts, and other programs.
#
# Run it from an elevated PowerShell ("Run as administrator"). It
#   1. builds bin\BarkBarkVolumeMixer.exe and copies it to Program Files\BarkBarkVolumeMixer
#      (a folder only administrators can change, because Windows will run this exe in place of a
#      system program);
#   2. sets the "Image File Execution Options" Debugger value for SndVol.exe, which makes Windows
#      start this exe whenever anything starts SndVol.exe. Process Explorer replaces Task Manager
#      the same way. SndVol.exe itself is not touched.
# uninstall.ps1 undoes both.
# If "Start with Windows" (tray menu) is on for another copy, such as the one in bin, it is pointed
# at the installed copy. It is not turned on otherwise.
#
# -IfeoRoots, -InstallDir and -RunKey are for tests\test_install.ps1 only (scratch registry keys and folder).
param(
    [switch]$Force,   # replace a Debugger value for SndVol.exe that another program set
    [string[]]$IfeoRoots = @(
        'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options',
        'HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows NT\CurrentVersion\Image File Execution Options'),
    [string]$InstallDir = (Join-Path $env:ProgramFiles 'BarkBarkVolumeMixer'),
    [string]$RunKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run',
    [switch]$NoBuild,
    [switch]$NoStart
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

# Starts $exe in the tray through Explorer's desktop shell (IShellWindows -> IShellDispatch2.ShellExecute),
# so the new process is parented by explorer.exe, runs un-elevated (medium IL), and is never attached
# to the installer's or a parent terminal's Job Object.
function Start-Mixer($exe) {
    $cs = @'
using System;
using System.Reflection;
using System.Runtime.InteropServices;

public static class BvmShellStart
{
    static readonly Guid CLSID_ShellWindows = new Guid("9BA05972-F6A8-11CF-A442-00A0C90A8F39");
    static readonly Guid SID_STopLevelBrowser = new Guid("4C96BE40-915C-11CF-99D3-00AA004AE837");
    static readonly Guid IID_IShellBrowser = new Guid("000214E2-0000-0000-C000-000000000046");
    static readonly Guid IID_IDispatch = new Guid("00020400-0000-0000-C000-000000000046");

    [ComImport, Guid("85CB6900-4D95-11CF-960C-0080C7F4EE85"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
    interface IShellWindows
    {
        int Count { get; }
        [return: MarshalAs(UnmanagedType.IDispatch)] object Item(object index);
        [return: MarshalAs(UnmanagedType.IUnknown)] object _NewEnum();
        void Register([MarshalAs(UnmanagedType.IDispatch)] object pid, int hwnd, int swClass, out int plCookie);
        void RegisterPending(int lThreadId, ref object pvarloc, ref object pvarlocRoot, int swClass, out int plCookie);
        void Revoke(int lCookie);
        void OnNavigate(int lCookie, ref object pvarLoc);
        void OnActivated(int lCookie, bool fActive);
        [return: MarshalAs(UnmanagedType.IDispatch)]
        object FindWindowSW(ref object pvarLoc, ref object pvarLocRoot, int swClass, out int pHWND, int swfwOptions);
    }

    [ComImport, Guid("6D5140C1-7436-11CE-8034-00AA006009FA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IServiceProvider
    {
        [PreserveSig] int QueryService(ref Guid guidService, ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object ppvObject);
    }

    [ComImport, Guid("000214E2-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellBrowser
    {
        void GetWindow(out IntPtr phwnd);
        void ContextSensitiveHelp(bool fEnterMode);
        void InsertMenusSB(IntPtr hmenuShared, IntPtr lpMenuWidths);
        void SetMenuSB(IntPtr hmenuShared, IntPtr holemenuRes, IntPtr hwndActiveObject);
        void RemoveMenusSB(IntPtr hmenuShared);
        void SetStatusTextSB([MarshalAs(UnmanagedType.LPWStr)] string pszStatusText);
        void EnableModelessSB(bool fEnable);
        void TranslateAcceleratorSB(IntPtr lpmsg, ushort wID);
        void BrowseObject(IntPtr pidl, uint wFlags);
        void GetViewStateStream(uint grfMode, out IntPtr ppStrm);
        void GetControlWindow(uint id, out IntPtr lphwnd);
        void SendControlMsg(uint id, uint uMsg, IntPtr wParam, IntPtr lParam, out IntPtr pret);
        [PreserveSig] int QueryActiveShellView(out IShellView ppshv);
    }

    [ComImport, Guid("000214E3-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellView
    {
        void GetWindow(out IntPtr phwnd);
        void ContextSensitiveHelp(bool fEnterMode);
        void TranslateAccelerator(IntPtr lpmsg);
        void EnableModeless(bool fEnable);
        void UIActivate(uint uState);
        void Refresh();
        void CreateViewWindow(IntPtr psvPrevious, IntPtr pfs, IntPtr psb, IntPtr prcView, out IntPtr phWnd);
        void DestroyViewWindow();
        void GetCurrentInfo(IntPtr pfs);
        void AddPropertySheetPages(uint dwReserved, IntPtr pfn, IntPtr lparam);
        void SaveViewState();
        void SelectItem(IntPtr pidlItem, uint uFlags);
        [PreserveSig] int GetItemObject(uint uItem, ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object ppv);
    }

    public static bool Start(string exe, string args, string dir)
    {
        object swObj = Activator.CreateInstance(Type.GetTypeFromCLSID(CLSID_ShellWindows));
        try
        {
            IShellWindows sw = (IShellWindows)swObj;
            object empty = Type.Missing;
            int hwnd;
            object desktop = sw.FindWindowSW(ref empty, ref empty, 8 /* SWC_DESKTOP */, out hwnd, 1 /* SWFO_NEEDDISPATCH */);
            if (desktop == null) return false;
            try
            {
                IServiceProvider sp = (IServiceProvider)desktop;
                Guid sid = SID_STopLevelBrowser, iid = IID_IShellBrowser;
                object browserObj;
                if (sp.QueryService(ref sid, ref iid, out browserObj) != 0 || browserObj == null) return false;
                try
                {
                    IShellView view;
                    if (((IShellBrowser)browserObj).QueryActiveShellView(out view) != 0 || view == null) return false;
                    try
                    {
                        Guid dispIid = IID_IDispatch;
                        object viewDisp;
                        if (view.GetItemObject(0 /* SVGIO_BACKGROUND */, ref dispIid, out viewDisp) != 0 || viewDisp == null) return false;
                        try
                        {
                            object app = viewDisp.GetType().InvokeMember("Application", BindingFlags.GetProperty, null, viewDisp, null);
                            if (app == null) return false;
                            try
                            {
                                app.GetType().InvokeMember("ShellExecute", BindingFlags.InvokeMethod, null, app,
                                    new object[] { exe, args, dir, "open", 0 });
                                return true;
                            }
                            finally { Marshal.ReleaseComObject(app); }
                        }
                        finally { Marshal.ReleaseComObject(viewDisp); }
                    }
                    finally { Marshal.ReleaseComObject(view); }
                }
                finally { Marshal.ReleaseComObject(browserObj); }
            }
            finally { Marshal.ReleaseComObject(desktop); }
        }
        finally { Marshal.ReleaseComObject(swObj); }
    }
}
'@
    if (-not ('BvmShellStart' -as [type])) { Add-Type -TypeDefinition $cs }
    try { [BvmShellStart]::Start($exe, '/tray', (Split-Path $exe -Parent)) } catch { $false }
}

$testRun = $PSBoundParameters.ContainsKey('IfeoRoots')
if (-not $testRun) {
    $me = New-Object Security.Principal.WindowsPrincipal ([Security.Principal.WindowsIdentity]::GetCurrent())
    if (-not $me.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
        throw 'Run this from an elevated PowerShell (right-click PowerShell, "Run as administrator").'
    }
}

if (-not $NoBuild) { & (Join-Path $PSScriptRoot 'build.ps1') }
$exe = Join-Path $InstallDir 'BarkBarkVolumeMixer.exe'
$debugger = "`"$exe`""

# Refuse to replace another program's SndVol.exe redirect unless told to.
foreach ($root in $IfeoRoots) {
    $key = Join-Path $root 'SndVol.exe'
    $old = (Get-ItemProperty $key -Name Debugger -ErrorAction SilentlyContinue).Debugger
    if ($old -and $old -notlike '*BarkBarkVolumeMixer.exe*' -and -not $Force) {
        throw "SndVol.exe is already redirected to: $old`nRun again with -Force to replace that."
    }
}

# A running copy keeps the exe file open: ask it to exit (it saves its window position), then copy.
New-Item -ItemType Directory -Force $InstallDir | Out-Null
Stop-Mixer $exe
Copy-Item (Join-Path $PSScriptRoot 'bin\BarkBarkVolumeMixer.exe') $exe -Force

foreach ($root in $IfeoRoots) {
    $key = Join-Path $root 'SndVol.exe'
    if (-not (Test-Path $key)) { New-Item $key | Out-Null }
    Set-ItemProperty $key -Name Debugger -Value $debugger
}

if ((Get-ItemProperty $RunKey -Name BarkBarkVolumeMixer -ErrorAction SilentlyContinue).BarkBarkVolumeMixer) {
    Set-ItemProperty $RunKey -Name BarkBarkVolumeMixer -Value "`"$exe`" /tray"
}

if (-not $testRun -and -not $NoStart) {
    if (-not (Start-Mixer $exe)) {
        Write-Warning "Installed, but could not restart $exe automatically. Open it via Win+R -> sndvol."
    }
}

"Installed. $exe now opens wherever SndVol.exe would. Undo with uninstall.ps1."
