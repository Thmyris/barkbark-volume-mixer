# <img src="docs/logo.png" width="44" align="absmiddle" alt=""> BarkBark Volume Mixer

A replacement for the Windows 10 Volume Mixer (`SndVol.exe`) that opens from the same places,
without the stale sliders, missing apps, or sliders that move when you touch another.

<img src="docs/screenshots/columns.png" width="866" alt="The mixer in the columns look: device tiles on top, then the device's slider and one column per app">

<img src="docs/screenshots/rows.png" width="479" alt="The mixer in the rows look: one line per app with a horizontal slider and meter">

## Why I made this

I got sick of the Windows 10 Volume Mixer's bugs, so I replaced it:

- **It rounds app levels against the master.** It shows each app as app × master in whole
  numbers. With the master turned down, an app's slider has only a few steps, and touching it
  writes back a level you never chose. I'd set ShareX to 1%, and after moving the master down and
  back up it wasn't 1% anymore. [The test](docs/sndvol_integer_fault_test.md) shows exactly how.
- **Sliders go stale and apps go missing.** It doesn't keep up as apps start and stop playing,
  and touching one slider can move others.
- **Apps that only make sound now and then can't be set.** A notification sound only shows up
  in the mixer while it's playing, so there's no time to turn it down. I had already built a
  separate watcher just to keep WhatsApp's volume where I want it.

## Install

From the [latest release](https://github.com/Thmyris/barkbark-volume-mixer/releases/latest), pick one:

- `BarkBarkVolumeMixer-Setup.exe`: installs it and replaces the Windows volume mixer (`sndvol`).
- `BarkBarkVolumeMixer-Setup-KeepOriginalWindowsMixer.exe`: installs it as a program; Windows' mixer stays.
- `BarkBarkVolumeMixer.exe`: the standalone exe, run from anywhere.

Both setups install to Program Files and need admin. It checks for updates daily and says so in the
tray, or now with "Check for updates" in the tray menu. The repository is private, so this needs
the GitHub CLI signed in (`gh auth login`).

## Features

- **Devices:** tiles on top. Click one to make it the Windows default and show its apps (shown one
  underlined, default marked "Default"). They scroll when they don't fit (end arrows or wheel) and
  reorder by drag or "Move left" / "Move right".
- **Channels:** the device, then one per app, each with level, mute and peak meter (showing each
  channel's audio regardless of its slider). A peak cap falls back from the last peak, slowly at first.
- **Always current:** apps appear within about 0.25 s and leave when they exit; nothing is cached
  from events, so a missed notification can't leave a stale or missing slider. While the window is
  open nothing moves: new apps go last, stopped ones stay greyed until it reopens.
- **Apps that aren't playing:** a greyed row's slider still works. It sets the level the app gets
  every time it plays again, even while the window is in the tray. The recent-apps (history clock)
  button shows up to 10 recent apps that aren't playing, so one that only plays now and then can be
  set any time. Right-click one to forget it.
- **Grouping:** sessions with the same grouping GUID share a channel, as do an app and a same-named
  helper it started (WhatsApp Desktop, `whatsapp volume mixer watcher` sliders). Other same-named
  channels get what they play ("Discord (voice)"), else a number ("mpv (2)"). Discord's two
  ("notifications & media", "voice") have those names from the start, even outside a call, and
  first sit together in that order; a drag moves them for good.
- **Microphone playback** ("Listen to this device", Bluetooth hands-free) shows only while playing.
- **Locked devices** (Windows can't set the level: 0 dB to 0 dB, set by their own dial) get the
  mixer's own volume, turning all their apps down together; each app keeps its own number.
- **Two looks** (top-right button): columns scrolling sideways, or rows scrolling down. The window
  opens centred, sized for up to 10 apps, and keeps fitting until you resize it. Look and the
  mixer's device volumes are kept in `settings.txt`. Follows Windows' dark/light mode and accent.

## Using it

- **Mouse:** click or drag a slider. The wheel never changes a level; it scrolls the channels.
- **Right-click an app:** rename (kept across restarts and updates), restore the name, or hide.
  While anything is hidden, an eye button shows hidden apps and devices dimmed, with "Show"; while
  anything is renamed, a tag button shows the original names.
- **Reorder apps:** drag the icon or name, or "Move left/right" ("up/down" in rows). Kept, also for
  apps that start later.
- **Double-click an app** (not slider or mute): brings its window to the front on the mixer's
  screen; an app closed to the tray gets its window back. Nothing is started.
- **Right-click the device** (channel or tile): "Properties" (Windows' dialog, to rename it),
  "Sound control panel", "Hide" (Windows keeps it). System Sounds has "Windows sounds".
- **Keyboard:** Tab between channels and tiles. Arrows along the slider ±1 (Up/Down in columns,
  Right/Left in rows), PageUp/PageDown ±10, Home 100, End 0, M or Space mute, other arrows next
  channel, Esc closes.
- **Tray:** closing (X, Alt+F4, Esc) hides it to the tray, where nothing polls. Click the icon to
  open or hide it; right-click for "Open Volume Mixer", "Start with Windows" and "Exit" (the only
  way to end it). Only one copy runs; starting another brings it forward.
- **Auto-hide** (menu button, top right): the window goes to the tray when you click outside
  the program. Tray icon, set a volume, click away: gone.
- **Start with Windows** (off by default): `BarkBarkVolumeMixer` under
  `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` runs `BarkBarkVolumeMixer.exe /tray` (tray
  icon only). Switching it off in Task Manager's Startup tab shows in the tick.
- Errors go to `%LOCALAPPDATA%\BarkBarkVolumeMixer\errors.log`.

## Build and install

Needs only .NET Framework 4's `csc.exe`, which ships with Windows 10.

```powershell
.\build.ps1
.\bin\BarkBarkVolumeMixer.exe
```

If a `bin` copy is running, its locked exe is renamed `BarkBarkVolumeMixer.old-<time>.exe` (exit it
from the tray to use the new build; a later build deletes it).

To open it everywhere Windows opened the old mixer (taskbar speaker, Win+R `sndvol`, shortcuts,
other programs), from an elevated PowerShell:

```powershell
.\install.ps1      # copies the exe to C:\Program Files\BarkBarkVolumeMixer and redirects SndVol.exe there
.\uninstall.ps1    # puts everything back
```

The redirect is `SndVol.exe`'s "Image File Execution Options" Debugger value (as Process Explorer
replaces Task Manager); `SndVol.exe` is untouched, and another program's redirect is kept without
`-Force`. Both scripts ask a running installed copy to exit (event
`Local\BarkBarkVolumeMixer.Exit.<pid>`), ending it after 3 s. `install.ps1` points "Start with
Windows" at the installed copy if it ran another (say, `bin`); `uninstall.ps1` removes it if it ran
the installed one.

**Releasing:** raise `Version` in `src\App.cs` (with its `CHANGELOG.md` section, as the global
Changelogs rule says), commit, push, run
`release\make_release.bat`. It builds the exe and both Inno Setup 6 installers into `release\out\`
and asks before publishing GitHub release `v<version>`, which running copies then find
(`-NoPublish` only builds).

## Tests

```powershell
.\tests\run_tests.ps1                    # plays a quiet tone on the device named like "monitor"
.\tests\run_tests.ps1 -SoundDevice ''    # completely silent
```

End-to-end on the real Windows audio stack, without disturbing you. Test apps (`MixerProbe.exe`)
never start their streams, except a 3 s, -30 dBFS tone on the one device matching `-SoundDevice`
(skipped if none). No window shows or takes focus: in-process tests use transparent, off-screen,
non-activating windows and no tray icon (`tests\QuietWindows.cs`); the real exe runs as a separate
copy on a never-shown desktop without a taskbar (`tests\HiddenDesktop.cs`), with data in
`tests\out` (`BARKBARKVOLUMEMIXER_DATA`). Real apps' levels are only read and checked unchanged;
the device test uses a non-default device where possible and restores it; registry tests use
scratch keys.

Covered: apps appearing, naming, grouping, ordering, leaving; level and mute by mouse, wheel and
keyboard; outside changes; device level, locked devices, switching; single-copy hand-over;
scrolling; the tray, no polling while hidden; "Start with Windows" and the `/tray` start; meter
drawing; per-tick latency; native memory leaks; `SndVol.exe`'s arguments; install/uninstall,
including making a running copy exit. Pictures of the window and tray menu land in `tests\out\`.

## Files

| File | What it is |
|---|---|
| `src\CoreAudio.cs` | Core Audio COM interop |
| `src\Mixer.cs` | polled model: devices, sessions, channel grouping |
| `src\AppInfo.cs` | app names, icons, process liveness |
| `src\ChannelStrip.cs` | one channel: slider, meter, mute, input |
| `src\MixerForm.cs` | the window, its looks and tray icon |
| `src\TopBar.cs` | device tiles, scroll arrows, top-bar buttons |
| `src\AppLevels.cs` | levels for apps that aren't playing, and the apps the mixer has met |
| `src\SessionWatch.cs` | Windows' calls when an app starts playing or a device comes |
| `src\Startup.cs` | "Start with Windows" |
| `src\Theme.cs` | dark/light colors, accent, dark title bar |
| `src\Program.cs` | entry point, single-copy hand-over |
| `src\BarkBarkUpdater.cs`, `src\UpdateDialog.cs` | updates (the first copied as-is from the BarkBark suite) |
| `tools\make_icon.py` | draws `assets\app.ico` and `docs\logo.png` (Pillow, suite assets) |
| `release\make_release.bat`, `release\installer.iss` | release builder and Inno Setup installer |
| `docs\DECISIONS.md` | design decisions, with reasons |
