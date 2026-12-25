<div align="center">

<h1><img src="docs/logo.png" width="44" align="absmiddle" alt=""> BarkBark Volume Mixer</h1>

A complete replacement for the Windows Volume Mixer (`SndVol.exe`) — true relative per-app levels that never get ruined, two-click output device switching, and zero ear blowouts. Built in pure C# with zero external dependencies.

[![Latest release](https://img.shields.io/badge/Release-v1.2-2ea043?style=for-the-badge)](https://github.com/Thmyris/barkbark-volume-mixer/releases/latest)
[![Windows](https://img.shields.io/badge/Windows-10%20%7C%2011-0078D6?style=for-the-badge&logo=windows&logoColor=white)](https://github.com/Thmyris/barkbark-volume-mixer/releases/latest)
[![.NET Framework](https://img.shields.io/badge/.NET_Framework-4.x-512BD4?style=for-the-badge&logo=dotnet&logoColor=white)](#running-from-source)

<img src="docs/screenshots/columns.png" width="840" alt="Columns view: output device tiles on top, independent device slider on the left, and one column per app">

</div>

## Why I made this

The default Windows Volume Mixer (`SndVol.exe`) has design flaws and bugs that kept wrecking my audio setup, so I replaced it completely:

**Moving the main volume slider ruins your per-app settings.** Windows draws every app slider scaled down by the master volume (`app × master`) rounded to whole integers—and **does not restore the previous value** when you bring the master back up:

```text
Main: 100%  |  Program:  7%
  ↓ turn Main down to 10%
Main:  10%  |  Program:  1%   (shrunk and rounded to whole steps)
  ↓ turn Main back to 100%
Main: 100%  |  Program: 10%   (7% is gone for good)
```

Visually shrinking the other sliders wouldn't even be fatal if Windows restored your original values afterward—it doesn't. Using the most important slider on your PC permanently corrupts the levels you dialed in (ShareX set to `1%` wouldn't stay `1%`; touching any app slider while master is low writes back coarse quantized jumps—see [the full test](docs/sndvol_integer_fault_test.md)). **BarkBark Volume Mixer uses a true relative design:** moving the device slider never shrinks or rewrites your apps' levels. Every program's output stays rock-solid across all your devices—set it once, never touch it again, no more ear blowouts.

**Brief notification sounds disappear before you can catch them.** Apps that only make sound for half a second (WhatsApp, ShareX, alerts) only show up in `SndVol.exe` while actively playing, leaving no time to grab their slider—I previously had to build a separate background watcher just to keep WhatsApp's volume tame. Here, stopped apps stay greyed out while the window is open, and the **Recent apps** toggle lets you set the volume of your last 10 closed/silent apps at any time; they get that level the instant they play, even while the mixer is in the tray.

**Stale sliders, missing apps, and buried device menus.** `SndVol.exe` fails to keep up as apps start and stop, and touching one slider can shift others. Here, sessions are polled directly so sliders never go stale or jump around while open, and **switching audio devices is a 2-click job** right from the top bar.

## Features

**True Relative Volume:** Each app channel is its own independent `0–100%` slider (`1%` steps) regardless of where the device volume sits. Even on hardware-locked USB/wireless headsets where Windows reports a fixed `0 dB` range, the mixer applies its own clean device gain while keeping every app's percentage untouched.

**Drop-In `SndVol.exe` Replacement:** Opens from every place Windows opens the built-in mixer—taskbar speaker menu (*Open Volume mixer*), `Win+R` → `sndvol`, shortcuts, and third-party tools.

**2-Click Device Switching:** Active output devices sit along the top bar as tiles. Click any tile to make it your Windows default output and show its apps immediately (even if you have device hotkeys, two clicks with the mouse is effortless). Drag tiles or right-click to reorder or hide them.

**Set Volume for Closed & Silent Apps:** Stopped channels keep a working greyed slider, and the **Recent apps** (history clock) button exposes up to 10 recently seen apps that aren't playing so you can pre-set their volume anytime—applied automatically from the tray the moment they open an audio stream.

**Pre-Fader Peak Meters:** Segment meters show the actual audio signal inside each app, System Sounds, and the device regardless of what that channel's volume slider is set to—paired with a fast ~73 dB/s bar decay, a 500 ms peak-hold cap, and ghost-peak filtering for loopback-capture sessions (such as Discord voice).

**Smart Grouping & Custom Layout:** Splits multi-role apps cleanly (`Discord (notifications & media)` and `Discord (voice)` side by side out of the box), merges same-named helper processes, hides idle microphone playback until active, and remembers custom renames, hidden apps/devices, and channel order across restarts.

**Columns & Rows Views:** Toggle between classic vertical columns and a compact horizontal row view that auto-sizes to your longest app name, following Windows dark/light mode and accent color.

<table>
  <tr>
    <td align="center"><img src="docs/screenshots/rows.png" width="479" alt="Rows view: compact horizontal sliders and meters"><br><b>Rows View</b> — compact horizontal sliders, auto-fitted name column, and top-right 2×3 quick-toggle grid</td>
  </tr>
</table>

## Download

Grab one of the three builds from the [latest release](https://github.com/Thmyris/barkbark-volume-mixer/releases/latest) page:

- **`BarkBarkVolumeMixer-Setup.exe`** — installs to `Program Files` and replaces the Windows Volume Mixer (`SndVol.exe`).
- **`BarkBarkVolumeMixer-Setup-KeepOriginalWindowsMixer.exe`** — installs as a regular app alongside the original Windows mixer.
- **`BarkBarkVolumeMixer.exe`** — standalone single-file executable, runnable from anywhere.

Checks for updates once a day in the background (tray notification only, never steals focus) or on demand via **Check for updates** in the tray menu. *(While the repository is private, update checks authenticate automatically through `gh auth login`.)*

## Controls & Tray

- **Sliders & Wheel:** Click or drag any slider. The mouse wheel never alters volume by accident—it only scrolls device tiles or channels.
- **Channel Menu (right-click app):** Rename (persists across restarts and updates), restore original name, reorder, hide, or forget a closed app. When anything is hidden or renamed, dedicated **eye** and **name-tag** toggles appear in the top bar.
- **Bring App Forward:** Double-click an app's icon or title to bring its window to the front on the mixer's monitor (restoring tray-minimized windows without launching anything new).
- **Device Menu (right-click tile or device strip):** Open Windows' native device **Properties**, **Sound control panel**, reorder tiles, or hide unused endpoints.
- **Keyboard:** `Tab` across tiles and channels; arrow keys `±1%`, `PageUp`/`PageDown` `±10%`, `Home` `100%`, `End` `0%`, `M` or `Space` to mute, `Esc` to hide to tray.
- **Tray & Auto-Hide:** Closing (`X`, `Alt+F4`, `Esc`, or external close messages) hides the window to the tray with zero background polling. Enable the **Auto-hide** toggle (top right) to make it dismiss automatically whenever you click outside—click tray icon, tweak a slider, click away, done. Choosing **Exit** in the tray menu asks for confirmation so saved levels and locked-device gains aren't turned off accidentally.

## Running from source

Requires no SDK or NuGet packages—compiles directly with `.NET Framework 4.x`'s `csc.exe` bundled with Windows 10/11:

```powershell
.\build.ps1
.\bin\BarkBarkVolumeMixer.exe
```

To install or remove the `SndVol.exe` replacement (`Image File Execution Options` `Debugger` redirect, leaving `SndVol.exe` untouched, just like Process Explorer's Task Manager replacement) from an elevated PowerShell:

```powershell
.\install.ps1      # copies to C:\Program Files\BarkBarkVolumeMixer, sets SndVol redirect, starts in /tray
.\uninstall.ps1    # removes the redirect, installed files, and startup entry
```

## Building a release & running tests

```powershell
# End-to-end test suite on hidden desktops / non-activating off-screen windows (zero focus steal)
.\tests\run_tests.ps1                    # includes a 3 s, -30 dBFS meter check on matching "-SoundDevice"
.\tests\run_tests.ps1 -SoundDevice ''    # completely silent

# Build standalone exe + both Inno Setup 6 installers into release\out\ and publish to GitHub
release\make_release.bat
```

## Project structure

| Path | Purpose |
|---|---|
| `src\CoreAudio.cs` | Windows Core Audio COM interop |
| `src\Mixer.cs` | Polled audio model: endpoints, sessions, grouping, loopback ghost-peak filter |
| `src\DeviceGain.cs` | Software master volume for hardware-locked (`0 dB..0 dB`) output devices |
| `src\AppInfo.cs` | Process metadata, display names, icon extraction, liveness |
| `src\AppLevels.cs`, `src\SessionWatch.cs` | Remembered closed apps and instant volume application on session creation |
| `src\ChannelStrip.cs`, `src\TopBar.cs` | Channel fader/meter control, device tiles, and 2×3 toolbar toggles |
| `src\MixerForm.cs`, `src\Theme.cs` | Main window, columns/rows layouts, tray lifecycle, Windows dark/light theme |
| `src\Program.cs`, `src\Startup.cs` | Single-instance desktop mutex/handover and `Start with Windows` (`/tray`) |
| `src\BarkBarkUpdater.cs`, `src\UpdateDialog.cs` | GitHub Releases self-updater |
| `docs\DECISIONS.md` | Architecture and design notes |
