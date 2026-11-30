; Inno Setup script for BarkBark Volume Mixer. Builds release\out\BarkBarkVolumeMixer-Setup.exe
; around release\out\stage\BarkBarkVolumeMixer\, which make_release.ps1 fills from one build (the
; script comes from the BarkBark suite's apps\release template). Not run by itself: make_release.bat
; (or make_release.ps1) builds the exe first, then compiles this with ISCC /DMyAppVersion=<version>.
;
; It installs for all users to Program Files and needs admin rights, for the same reason as
; install.ps1: the redirect that makes Windows open this mixer for SndVol.exe lives in HKLM, and
; Windows runs the exe it names in place of a system program, so only administrators may change it.

#define MyAppName "BarkBark Volume Mixer"
#ifndef MyAppVersion
  #error MyAppVersion is not set: build with make_release.bat
#endif
#define MyAppPublisher "Thmyris"
#define MyAppExeName "BarkBarkVolumeMixer.exe"
#define Ifeo "SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options\SndVol.exe"
; Two installers come from this script. ReplaceSndVol=1 (BarkBarkVolumeMixer-Setup.exe, the one the
; updater downloads) ticks "Open this mixer instead of the Windows volume mixer"; ReplaceSndVol=0
; (BarkBarkVolumeMixer-Setup-KeepOriginalWindowsMixer.exe) leaves it unticked. Both install the same app
; (one AppId), and Inno Setup remembers ticked and unticked tasks, so an update keeps the choice.
#ifndef ReplaceSndVol
  #define ReplaceSndVol "1"
#endif

[Setup]
; Fixed, so a new version installs over the old one: never change it.
AppId={{59588E77-5201-4781-AE14-720AFFD025BF}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
; "BarkBark Volume Mixer v1.2" in Add or Remove Programs and in Setup (Inno's default is
; "... version 1.2").
AppVerName={#MyAppName} v{#MyAppVersion}
AppPublisher={#MyAppPublisher}
AppPublisherURL=https://github.com/Thmyris/barkbark-volume-mixer
DefaultDirName={autopf}\{#MyAppName}
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
SetupIconFile=..\assets\app.ico
UninstallDisplayIcon={app}\{#MyAppExeName}
OutputDir=out
#if ReplaceSndVol == "1"
OutputBaseFilename=BarkBarkVolumeMixer-Setup
#else
OutputBaseFilename=BarkBarkVolumeMixer-Setup-KeepOriginalWindowsMixer
#endif
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
PrivilegesRequired=admin
CloseApplications=yes
RestartApplications=no

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "sndvol"; Description: "Open this mixer instead of the Windows volume mixer"; GroupDescription: "Options:"{#ReplaceSndVol == "1" ? "" : "; Flags: unchecked"}
Name: "startup"; Description: "Start with Windows (in the tray)"; GroupDescription: "Options:"
Name: "desktopicon"; Description: "Create a &desktop shortcut"; GroupDescription: "Additional shortcuts:"; Flags: unchecked

[Files]
; The exe by name, so a build without it fails here instead of making an empty installer; then
; anything else make_release.ps1 staged.
Source: "out\stage\BarkBarkVolumeMixer\{#MyAppExeName}"; DestDir: "{app}"; Flags: ignoreversion
Source: "out\stage\BarkBarkVolumeMixer\*"; Excludes: "{#MyAppExeName}"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs skipifsourcedoesntexist

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{group}\Uninstall {#MyAppName}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Registry]
; Every start of SndVol.exe (the taskbar's "Open Volume mixer", Win+R sndvol) starts this mixer,
; in both registry views. Left alone when another program already redirects SndVol.exe.
Root: HKLM64; Subkey: "{#Ifeo}"; ValueType: string; ValueName: "Debugger"; ValueData: """{app}\{#MyAppExeName}"""; Flags: uninsdeletevalue uninsdeletekeyifempty; Tasks: sndvol; Check: SndVolFree(True)
Root: HKLM32; Subkey: "{#Ifeo}"; ValueType: string; ValueName: "Debugger"; ValueData: """{app}\{#MyAppExeName}"""; Flags: uninsdeletevalue uninsdeletekeyifempty; Tasks: sndvol; Check: SndVolFree(False)
; The same entry the tray menu's "Start with Windows" writes, so its tick shows it.
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "BarkBarkVolumeMixer"; ValueData: """{app}\{#MyAppExeName}"" /tray"; Flags: uninsdeletevalue; Tasks: startup

[Run]
; Started as the user who ran Setup, not as the administrator, so it has their settings.
Filename: "{app}\{#MyAppExeName}"; Description: "Start {#MyAppName}"; Flags: nowait postinstall skipifsilent runasoriginaluser
; The mixer's own updater runs this installer with /VERYSILENT /RELAUNCH=1: it starts again.
Filename: "{app}\{#MyAppExeName}"; Flags: nowait skipifnotsilent runasoriginaluser; Check: RelaunchAfterUpdate

[Code]
function SndVolFree(Native: Boolean): Boolean;
var
  Old: String;
  Root: Integer;
begin
  if Native then Root := HKLM64 else Root := HKLM32;
  Result := True;
  if RegQueryStringValue(Root, '{#Ifeo}', 'Debugger', Old) then
    Result := (Old = '') or (Pos('BARKBARKVOLUMEMIXER.EXE', Uppercase(Old)) > 0);
end;

function RelaunchAfterUpdate: Boolean;
begin
  Result := ExpandConstant('{param:relaunch|0}') = '1';
end;

{ Asks a running mixer from this folder to exit, as install.ps1 does: it sets the event the mixer
  listens on (Local\BarkBarkVolumeMixer.Exit.<pid>) and waits up to 3 seconds. A mixer hidden in
  the tray has no window to close. }
procedure StopMixer(Dir: String);
var
  Code: Integer;
  Script: String;
begin
  Script :=
    '$d = ''' + Dir + '''; ' +
    'Get-Process BarkBarkVolumeMixer -ErrorAction SilentlyContinue | Where-Object { $_.Path -and $_.Path.StartsWith($d, [StringComparison]::OrdinalIgnoreCase) } | ForEach-Object { ' +
    '$e = $null; if ([Threading.EventWaitHandle]::TryOpenExisting(''Local\BarkBarkVolumeMixer.Exit.'' + $_.Id, [ref]$e)) { [void]$e.Set(); $e.Dispose() }; ' +
    '[void]$_.WaitForExit(3000) }';
  Exec(ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe'), '-NoProfile -NonInteractive -Command "' + Script + '"', '', SW_HIDE, ewWaitUntilTerminated, Code);
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  StopMixer(ExpandConstant('{app}'));
  Result := '';
end;

function InitializeUninstall(): Boolean;
begin
  StopMixer(ExpandConstant('{app}'));
  Result := True;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Run: String;
begin
  { "Start with Windows" ticked in the mixer (not by Setup) goes too, with Task Manager's switch for it. }
  if (CurUninstallStep = usPostUninstall) and RegQueryStringValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'BarkBarkVolumeMixer', Run) and
     (Pos(Uppercase(ExpandConstant('{app}')), Uppercase(Run)) > 0) then
  begin
    RegDeleteValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'BarkBarkVolumeMixer');
    RegDeleteValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run', 'BarkBarkVolumeMixer');
  end;
end;
