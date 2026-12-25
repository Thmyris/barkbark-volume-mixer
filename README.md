<div align="center">

<h1><img src="docs/logo.png" width="44" align="absmiddle" alt=""> BarkBark Volume Mixer</h1>

Drop-in replacement for the Windows Volume Mixer (`SndVol.exe`), 1-click device switching, zero ear blowouts even if programs auto update themselves, ability to add volume sliders to programs that don't have them.

[![Latest release](https://img.shields.io/github/v/release/Thmyris/barkbark-volume-mixer?style=for-the-badge&color=2ea043)](https://github.com/Thmyris/barkbark-volume-mixer/releases/latest)
[![Windows](https://img.shields.io/badge/Windows-10%20%7C%2011-0078D6?style=for-the-badge&logo=windows&logoColor=white)](https://github.com/Thmyris/barkbark-volume-mixer/releases/latest)
[![.NET Framework](https://img.shields.io/badge/.NET_Framework-4.x-512BD4?style=for-the-badge&logo=dotnet&logoColor=white)](#running-from-source)

<img src="docs/screenshots/columns.png" width="840" alt="Columns view: output device tiles on top, independent device slider on the left, and one column per app">

</div>

## Here are the reasons why I created this program

There are some annoying bugs in the Win 10 sound mixer:

- **BUG 1: Changing master volume level corrupts individual program levels:**

  `Main 100%, Program 7%` → `make Main 10%, Program goes to 1%`. Then, if you touch any program's volume (`Program 1% → 2%`) while Main is at `10%`, raising Main back to `100%` shoots the program's volume to `20%` ([test](docs/sndvol_integer_fault_test.md)). BarkBark Volume Mixer fixes this bug. Now, changing Main volume won't shrink individual program volume values.

- **BUG 2: Some programs only appear on the mixer for a split second:**

  Alerts/notifications from some apps (WhatsApp, ShareX) make their volume sliders appear only while the notification is being played. This makes the user unable to adjust their ear-blowing volume levels. BarkBark Volume Mixer fixes this by giving the user the ability to adjust recently closed programs' volume levels, and it remembers their volume levels across startups. This fix will help preserve your eardrums' peace.

- **Volume slider relative locations in the mixer were determined by the programs' load order:**

  In BarkBark Volume Mixer, the order of the program volume sliders can be adjusted manually and will stay that way across PC restarts.

- **Slow device switching:**

  Switching your default audio output takes **2 clicks** in Windows; this is cut down to **1 click** on the top bar.

- **Discord has 2 individual volume sliders with no labels:**

  BarkBark Volume Mixer labels them: `Discord (notifications & media)` and `Discord (voice)`. They will preserve volume levels across Discord updates.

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

Checks for updates daily via tray notification (or **Check for updates** in the tray menu).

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
