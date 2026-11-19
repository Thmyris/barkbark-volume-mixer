# <img src="docs/logo.png" width="44" align="absmiddle" alt=""> BarkBark Volume Mixer

A replacement for the Windows 10 Volume Mixer (`SndVol.exe`). Same job, same place it opens from,
without the stale sliders, the missing apps and the sliders that move when you touch another.
`tests\run_tests.ps1` leaves pictures of the window in `tests\out\`.

The columns look:

<img src="docs/screenshots/columns.png" width="866" alt="The mixer in the columns look: device tiles on top, then the device's slider and one column per app">

The rows look, one line per app:

<img src="docs/screenshots/rows.png" width="479" alt="The mixer in the rows look: one line per app with a horizontal slider and meter">

## What it does

- A row of output devices across the top: click one to make it the Windows default and see its
  apps. The shown one is underlined, and the Windows default says "Default". When they don't
  fit, they scroll: click the small arrow at either end, or use the wheel over them. Drag a tile
  to move it, or use "Move left" / "Move right" in its menu; the order is kept.
- The device's level, mute and peak meter, then one channel per app.
- Two looks, switched with the button at the top right: columns (vertical sliders side by side,
  scrolling sideways) or rows (one app per line with a horizontal slider, scrolling down). The
  window grows to fit up to 10 apps; more than that scroll. The look is kept in `settings.txt`,
  with the device volumes the mixer sets itself.
- Every channel shows its level as a number, and has a mute button and a peak meter. An app's
  meter shows what it sends on, after its own level. A peak cap marks the last peak and falls
  back down, slowly at first.
- Apps appear within about a quarter second of making a session, and leave as soon as the app exits.
  Nothing is cached from events, so a missed notification cannot leave a stale or missing slider.
- Sessions that share a grouping GUID share one channel, as in the Windows mixer. So does an app and
  a helper process it started under the same name (WhatsApp Desktop, and the sliders your
  `whatsapp volume mixer watcher` adds). Other channels with the same name are named by what they
  play when that is known ("Discord (notifications & media)", "Discord (voice)"), else numbered:
  "mpv", "mpv (2)". Discord's two are named that way from the start, also outside a call, and
  first show next to each other, notifications & media first; a drag moves them for good.
- Windows playing a microphone ("Listen to this device", a Bluetooth hands-free call) shows only
  while it plays.
- A device whose level Windows cannot change (some headsets report a 0 dB to 0 dB range and are
  set with their own dial) gets the mixer's own volume: its slider turns every app on it down
  together, like a device volume, while each app keeps its own number.
- Follows the Windows dark/light app mode and accent color.

Mouse: click or drag a slider. The wheel never changes a level; when there are more apps than
fit, it scrolls the channels from anywhere over them.
Right-click an app's channel to rename it (kept across restarts and app updates), go back to its
original name, or hide it. While anything is hidden, an eye button at the top right shows the hidden
apps and devices, dimmed, with "Show" in their menus. While a channel has a name of yours, a tag
button beside it shows the original names until you click it again.
Drag an app by its icon or name to move it, or use "Move left" / "Move right" in its menu ("up" /
"down" in the rows look). The order is kept, also for apps that start again later.
While the window is open, no row moves when apps come and go: a new app goes at the end, and
an app that stops keeps its row, greyed. Everything takes its place when the window opens again.
Double-click an app's channel (not its slider or mute button) to bring its window to the front,
moved onto the mixer's screen if it was on another. An app closed to the tray has its window
shown again; nothing is started.
Right-click the device (its channel or its tile) for "Properties", which opens Windows' own
Properties dialog where the device is renamed, and "Sound control panel"; right-click System Sounds
for "Windows sounds". "Hide" takes a device's tile away (Windows keeps the device).
Keyboard: Tab between channels and device tiles; the arrows along a slider 1 (Up/Down in columns,
Right/Left in rows), PageUp/PageDown 10, Home 100, End 0, M or Space mute, the other arrows next
channel, Esc closes.

It has a tray icon. Closing the window (X, Alt+F4 or Esc) hides it there; while hidden it does no
work at all. Click the tray icon to open the mixer (or hide it, when it is already in front);
right-click for "Open Volume Mixer", "Start with Windows" and "Exit". Exit is the only way to end
the program yourself. Only one copy runs: starting it again brings its window forward, also when it
is hidden in the tray.

The menu button at the top right makes the window work like a right-click menu: it goes to the tray as soon as
you click another program. Click the tray icon, set a volume, click away, and it is gone.

"Start with Windows" (off until you tick it) adds a startup entry, `BarkBarkVolumeMixer` under
`HKCU\Software\Microsoft\Windows\CurrentVersion\Run`, that runs `BarkBarkVolumeMixer.exe /tray`: at
sign-in only the tray icon shows. Task Manager's Startup tab can switch it off too; the tick shows
that.

## Use

It updates itself from this repository's GitHub releases: once a day it says so in the tray when
there is a newer version, and "Check for updates" in the tray menu looks at once. The repository is
private, so this works on a computer signed in to the GitHub CLI (`gh auth login`).

Build (needs only the `csc.exe` of .NET Framework 4, which ships with Windows 10):

```powershell
.\build.ps1
.\bin\BarkBarkVolumeMixer.exe
```

A copy running from `bin` locks its exe. `build.ps1` then renames it to
`BarkBarkVolumeMixer.old-<time>.exe` and builds a new one; exit the old copy from its tray icon to use
the new build. Old copies are deleted by the next build once nothing runs them.

Make Windows open it everywhere it would open the old mixer (taskbar speaker > "Open Volume mixer",
Win+R `sndvol`, shortcuts, other programs). From an elevated PowerShell:

```powershell
.\install.ps1      # copies the exe to C:\Program Files\BarkBarkVolumeMixer and redirects SndVol.exe there
.\uninstall.ps1    # puts everything back
```

`install.ps1` uses the "Image File Execution Options" Debugger value for `SndVol.exe` (the way
Process Explorer replaces Task Manager). `SndVol.exe` itself is not changed. It will not replace a
redirect another program set unless you pass `-Force`. Both scripts first make a running installed
copy exit (through the event `Local\BarkBarkVolumeMixer.Exit.<pid>` it listens on), and end it only if
it has not exited after 3 seconds. If "Start with Windows" is on for another copy (say, `bin`),
`install.ps1` points it at the installed copy; `uninstall.ps1` removes it when it starts the
installed copy.

The window opens in the middle of the screen, sized to fit its channels, and keeps fitting while
apps come and go (until you resize it). Unexpected errors go to
`%LOCALAPPDATA%\BarkBarkVolumeMixer\errors.log`.

## Releases

Download `BarkBarkVolumeMixer-Setup.exe` (installs to Program Files and makes Windows open this mixer
for `sndvol`; asks for admin rights) or `BarkBarkVolumeMixer-Portable.zip` (unzip anywhere and run)
from the [latest release](https://github.com/Thmyris/barkbark-volume-mixer/releases/latest).

To make one: raise `Version` in `src\App.cs`, add its section to `CHANGELOG.md`, commit and push,
then double-click `release\make_release.bat`. It builds the exe, the portable zip and the
installer (Inno Setup 6) into `release\out\`, and asks before publishing them as GitHub release
`v<version>`, which running copies then find. `make_release.bat -NoPublish` only builds.

## Tests

```powershell
.\tests\run_tests.ps1                    # plays a quiet tone on the device named like "monitor"
.\tests\run_tests.ps1 -SoundDevice ''    # completely silent
```

End-to-end against the real Windows audio stack. The test apps (`MixerProbe.exe`) open audio streams
but never start them, except one: the meter test plays a quiet tone (-30 dBFS, about 3 seconds) on
the one device whose name contains `-SoundDevice` (default `monitor`), and is skipped when there is
none. No other device ever gets sound. No window shows or takes focus: the in-process tests keep
their window transparent, off-screen and unable to activate (`tests\QuietWindows.cs`), and the real
exe runs on a separate desktop that is never displayed (`tests\HiddenDesktop.cs`). That desktop has
no taskbar, so no test puts a tray icon on yours; the in-process tests never show theirs. The real
exe there is a separate copy from one you have running, and keeps its data folder under
`tests\out` (`BARKBARKVOLUMEMIXER_DATA`). Real apps' levels are only read, and the test checks they
are unchanged at the end. The device level and mute test runs on a device whose level can change,
other than the default when there is one, and puts it back.

Covered: apps appearing, naming, grouping, ordering, leaving; setting levels and mute from the mixer
by mouse, wheel and keyboard; changes made elsewhere showing up; device level and locked devices;
device switching; the single-copy hand-over; sideways scrolling; the tray (hide on X and Esc, no
polling while hidden, opening from the icon and menu, Exit); "Start with Windows" against scratch
registry keys (your real `Run` key is only read) and the hidden `/tray` start of the real exe; the
peak meter's drawing; per-tick latency; a native memory leak check; start-up of the real exe with
`SndVol.exe`'s arguments; `install.ps1`/`uninstall.ps1` against scratch registry keys, including
making a running copy exit. Pictures of the window and the tray menu land in `tests\out\`.

## Files

| File | What it is |
|---|---|
| `src\CoreAudio.cs` | Core Audio COM interop (devices, device volume, sessions, meters) |
| `src\Mixer.cs` | the polled model: devices, sessions, grouping into channels |
| `src\AppInfo.cs` | app names, icons (exe, resource, Store package logo), process liveness |
| `src\ChannelStrip.cs` | one channel: owner-drawn slider, meter, mute button, input |
| `src\MixerForm.cs` | the window, its two looks and its tray icon |
| `src\TopBar.cs` | the device tiles, their scroll arrows, and the top bar's buttons |
| `src\Startup.cs` | "Start with Windows": the startup entry and Task Manager's switch for it |
| `src\Theme.cs` | dark/light colors, accent, dark title bar and controls |
| `tools\make_icon.py` | draws `assets\app.ico` and `docs\logo.png` (needs Pillow and the BarkBark suite assets) |
| `src\Program.cs` | entry point and single-copy hand-over |
| `src\BarkBarkUpdater.cs`, `src\UpdateDialog.cs` | updates from the GitHub releases (the first is the BarkBark suite's `apps\updater\BarkBarkUpdater.cs`, copied as it is) |
| `release\make_release.bat` | builds the portable zip and the installer, and publishes a release |
| `release\installer.iss` | the Inno Setup installer |
| `docs\DECISIONS.md` | the design decisions, with reasons |
