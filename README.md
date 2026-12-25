<div align="center">

<h1><img src="docs/logo.png" width="44" align="absmiddle" alt=""> BarkBark Volume Mixer</h1>

Drop-in replacement for the Windows Volume Mixer (`SndVol.exe`) — independent per-app volumes, 2-click device switching, and zero ear blowouts. Pure C#, zero dependencies.

[![Latest release](https://img.shields.io/badge/Release-v1.2-2ea043?style=for-the-badge)](https://github.com/Thmyris/barkbark-volume-mixer/releases/latest)
[![Windows](https://img.shields.io/badge/Windows-10%20%7C%2011-0078D6?style=for-the-badge&logo=windows&logoColor=white)](https://github.com/Thmyris/barkbark-volume-mixer/releases/latest)
[![.NET Framework](https://img.shields.io/badge/.NET_Framework-4.x-512BD4?style=for-the-badge&logo=dotnet&logoColor=white)](#running-from-source)

<img src="docs/screenshots/columns.png" width="840" alt="Columns view: output device tiles on top, independent device slider on the left, and one column per app">

</div>

## Why I made this

Replaced `SndVol.exe` completely to fix its worst bugs:

- **Low master volume corrupts app levels:** `SndVol` shrinks app sliders to whole numbers (`Main 100%, App 7%` → `Main 10%, App 1%`). Configure another app or nudge `1% → 2% → 1%` while at `10%`, and raising Main back to `100%` shoots it to `10%` ([test](docs/sndvol_integer_fault_test.md)). Here every app stays on its own `0–100%` scale—set once across devices, zero ear blowouts.
- **Short notification apps vanish:** Half-second alert apps (WhatsApp, ShareX) disappear before you can grab their slider. Here stopped apps stay adjustable, and the last 10 closed apps can be pre-set anytime.
- **Stale sliders & missing apps:** `SndVol` misses start/stop events and shifts sliders around. Direct polling keeps every channel live and locked in place.
- **Slow device switching:** Switching your default audio output takes **2 clicks** on the top bar.

## Features

**True Relative Volume:** Independent `0–100%` (`1%` step) sliders per app, plus software master gain for hardware-locked (`0 dB`) USB/wireless headsets.

**Drop-In `SndVol.exe` Replacement:** Opens from the taskbar speaker menu, `Win+R` → `sndvol`, shortcuts, and third-party tools.

**2-Click Device Switching:** Click any top-bar device tile to make it the Windows default and view its apps; drag or right-click to reorder or hide.

**Closed & Silent App Volumes:** Greyed stopped sliders still work, and **Recent apps** (clock icon) lets you pre-set the last 10 closed apps—applied automatically from the tray.

**Pre-Fader Peak Meters:** Shows raw audio activity regardless of slider volume (~73 dB/s decay, 500 ms peak cap, and ghost-peak filtering for Discord voice / loopback sessions).

**Smart Grouping & Layout:** Splits `Discord (notifications & media)` and `Discord (voice)` out of the box, merges helper processes, hides idle mic playback, and saves renames, hidden items, and order.

**Columns & Rows Views:** Switch between vertical columns and compact horizontal rows (auto-sized to the longest name), matching Windows dark/light mode and accent color.

<table>
  <tr>
    <td align="center"><img src="docs/screenshots/rows.png" width="479" alt="Rows view: compact horizontal sliders and meters"><br><b>Rows View</b></td>
  </tr>
</table>

## Download

From the [latest release](https://github.com/Thmyris/barkbark-volume-mixer/releases/latest):

- **`BarkBarkVolumeMixer-Setup.exe`** — installs to `Program Files` and replaces `SndVol.exe`.
- **`BarkBarkVolumeMixer-Setup-KeepOriginalWindowsMixer.exe`** — installs alongside the original Windows mixer.
- **`BarkBarkVolumeMixer.exe`** — standalone single-file exe.

Checks for updates daily via tray notification (or **Check for updates** in the tray menu; uses `gh auth login` while the repo is private).

## Controls

- **Mouse:** Click or drag sliders. Mouse wheel only scrolls tiles/channels—never changes volume.
- **App menu (right-click):** Rename, restore original name, reorder, hide, or forget a closed app. Double-click an app to bring its window forward.
- **Device menu (right-click):** Device **Properties**, **Sound control panel**, reorder, or hide.
- **Keyboard:** `Tab` between controls, arrows `±1%`, `PageUp`/`PageDown` `±10%`, `Home` `100%`, `End` `0%`, `M`/`Space` mute, `Esc` hide to tray.
- **Tray & Auto-Hide:** Closing hides to tray with zero background polling. Toggle **Auto-hide** (top right) to dismiss on outside click; tray **Exit** asks for confirmation.

## Running from source

Compiles directly with `.NET Framework 4.x`'s bundled `csc.exe` (no SDK or NuGet packages):

```powershell
.\build.ps1
.\bin\BarkBarkVolumeMixer.exe
```

Install or remove the `SndVol.exe` replacement (`Image File Execution Options` `Debugger` redirect; leaves `SndVol.exe` untouched) from an elevated PowerShell:

```powershell
.\install.ps1      # installs to C:\Program Files\BarkBarkVolumeMixer, sets SndVol redirect, starts in /tray
.\uninstall.ps1    # removes redirect, installed files, and startup entry
```

## Building & testing

```powershell
.\tests\run_tests.ps1                    # hidden-desktop suite + 3 s, -30 dBFS meter check on "-SoundDevice"
.\tests\run_tests.ps1 -SoundDevice ''    # completely silent
release\make_release.bat                 # builds exe + both Inno Setup 6 installers and publishes release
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
