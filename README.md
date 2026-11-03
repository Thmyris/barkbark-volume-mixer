# Better Volume Mixer

A replacement for the Windows 10 Volume Mixer (`SndVol.exe`). Same job, same place it opens from,
without the stale sliders, the missing apps and the sliders that move when you touch another.
`tests\run_tests.ps1` leaves pictures of the window in `tests\out\`.

## What it does

- The output device's level, mute and peak meter on the left; one channel per app on the right.
- Every channel shows its level as a number, and has a mute button and a peak meter.
- Apps appear within about a quarter second of making a session, and leave as soon as the app exits.
  Nothing is cached from events, so a missed notification cannot leave a stale or missing slider.
- Pick any output device in the list to see its apps. It follows the Windows default device until
  you pick another one.
- Sessions that share a grouping GUID share one channel, as in the Windows mixer (this keeps the
  merged "WhatsApp" slider of `whatsapp volume mixer watcher` working). Two apps with the same name
  are numbered: "mpv", "mpv (2)".
- A device whose level Windows cannot change (some headsets report a 0 dB to 0 dB range and are
  set with their own dial) shows a greyed level; its mute button still works.
- Follows the Windows dark/light app mode and accent color.

Mouse: click or drag a slider; the wheel moves the channel under the pointer by 2; Shift+wheel, or
the wheel over empty space, scrolls the row sideways.
Keyboard: Tab between channels, Up/Down 1, PageUp/PageDown 10, Home 100, End 0, M or Space mute,
Left/Right next channel, Esc closes.

Only one copy runs: starting it again brings the open window forward. Closing the window ends the
program; nothing stays in the background.

## Use

Build (needs only the `csc.exe` of .NET Framework 4, which ships with Windows 10):

```powershell
.\build.ps1
.\bin\BetterVolumeMixer.exe
```

Make Windows open it everywhere it would open the old mixer (taskbar speaker > "Open Volume mixer",
Win+R `sndvol`, shortcuts, other programs). From an elevated PowerShell:

```powershell
.\install.ps1      # copies the exe to C:\Program Files\BetterVolumeMixer and redirects SndVol.exe there
.\uninstall.ps1    # puts everything back
```

`install.ps1` uses the "Image File Execution Options" Debugger value for `SndVol.exe` (the way
Process Explorer replaces Task Manager). `SndVol.exe` itself is not changed. It will not replace a
redirect another program set unless you pass `-Force`.

Window position and height are kept in `%LOCALAPPDATA%\BetterVolumeMixer\window.txt`; unexpected
errors go to `errors.log` next to it.

## Tests

```powershell
.\tests\run_tests.ps1
```

End-to-end against the real Windows audio stack. Nothing is audible: the test apps (`MixerProbe.exe`)
open audio streams but never start them. No window shows or takes focus: the in-process tests keep
their window transparent, off-screen and unable to activate (`tests\QuietWindows.cs`), and the real
exe runs on a separate desktop that is never displayed (`tests\HiddenDesktop.cs`). Real apps' levels
are only read, and the test checks they are unchanged at the end. The device level and mute test
runs on a device whose level can change, other than the default when there is one, and puts it back.

Covered: apps appearing, naming, grouping, ordering, leaving; setting levels and mute from the mixer
by mouse, wheel and keyboard; changes made elsewhere showing up; device level and locked devices;
device switching; the single-copy hand-over; sideways scrolling; per-tick latency; a native memory
leak check; start-up of the real exe with `SndVol.exe`'s arguments; `install.ps1`/`uninstall.ps1`
against scratch registry keys. Pictures of the window land in `tests\out\`.

## Files

| File | What it is |
|---|---|
| `src\CoreAudio.cs` | Core Audio COM interop (devices, device volume, sessions, meters) |
| `src\Mixer.cs` | the polled model: devices, sessions, grouping into channels |
| `src\AppInfo.cs` | app names, icons (exe, resource, Store package logo), process liveness |
| `src\ChannelStrip.cs` | one channel: owner-drawn slider, meter, mute button, input |
| `src\MixerForm.cs` | the window |
| `src\Theme.cs` | dark/light colors, accent, dark title bar and controls |
| `src\Program.cs` | entry point and single-copy hand-over |
| `docs\DECISIONS.md` | the design decisions, with reasons |
