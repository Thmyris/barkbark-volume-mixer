# Decisions made without you

Written 2026-11-03 for your review. Each entry says what I decided, why, and what to change if
you disagree.

## Scope

1. **No injection into or hooking of other processes.** You asked for "reversing and hijacking any
   process that uses the volume mixer or sndvol and managing the pipeline ourselves". I took
   the goal to be: own the whole job of the mixer, and make every way of opening the old one
   open this one. I did not hook or inject into other processes or into Explorer. SndVol has no
   private powers. It drives the documented Core Audio session API (per-app level and mute,
   device level and mute, peak meters), and this mixer calls that same API directly, so it
   controls everything SndVol can. The mixing itself runs in `audiodg.exe` either way. If you
   wanted control that goes further (per-app output device, effects), see the open questions at
   the end.

2. **SndVol.exe is redirected, not patched.** `install.ps1` sets the "Image File Execution
   Options" Debugger value for `SndVol.exe` in both registry views (64- and 32-bit). From then on,
   anything that starts `SndVol.exe` starts this mixer: the taskbar speaker's "Open Volume mixer",
   Win+R `sndvol`, shortcuts, other apps. Process Explorer replaces Task Manager the same way.
   The exe is copied to `C:\Program Files\BetterVolumeMixer` because Windows runs it in place of
   a system program, so only administrators should be able to replace it. The script refuses to
   overwrite a redirect another program set (unless `-Force`), and `uninstall.ps1` removes only
   its own value. **I did not run it**: it needs admin and changes system settings. Run it
   yourself when you are happy (see the README).

3. **Tray icon** (added at your request on 2026-11-03; this replaced "no tray icon"). The program
   stays running with its own icon in the notification area (the SndVol icon), next to the Windows
   speaker icon, which belongs to Explorer and is unchanged. Choices I made:
   - X, Alt+F4 and Esc hide the window to the tray. "Exit" in the icon's right-click menu ends the
     program. WM_CLOSE from elsewhere (Task Manager's End task, Windows shutting down) still ends it.
   - While hidden it does no work: polling stops, and it picks up the current state the moment it
     opens again (tested: an app that started while it was hidden is there on open).
   - Left click opens it, or hides it when it is already in front. The click makes the taskbar the
     foreground window first, so "in front" means "lost the foreground less than 0.5 s before the
     click".
   - Right-click menu: "Open Volume Mixer" (bold, the default) and "Exit", in the dark or light
     theme.
   - The icon appears from the first time the program runs; it does not start with Windows.
   - With no taskbar (Explorer not running), X really closes, since there is nothing to hide in.
     If Explorer restarts, the icon comes back.
   - The single-copy lock is now per desktop. With your copy always running, a single lock would
     stop the tests' copy from ever starting on its hidden desktop. A copy on another desktop could
     not show its window on yours anyway.
   - `install.ps1` and `uninstall.ps1` ask the installed copy to exit through a named event
     (`Local\BetterVolumeMixer.Exit.<pid>`) and end it only after 3 s. Closing its window (the old
     way) no longer works, since a hidden window cannot be closed that way. I used an event rather
     than a window message because the tests found that a broadcast does not reach a copy on
     another desktop.
   - `build.ps1` renames a locked `bin\BetterVolumeMixer.exe` (a copy you are running) to
     `BetterVolumeMixer.old-<time>.exe` instead of failing or closing your copy.

## Technology

4. **C# WinForms on .NET Framework 4.8, built with the `csc.exe` that ships with Windows.** This
   is the same setup as your `whatsapp volume mixer watcher`, and I reused its Core Audio interop
   and Store-logo code. It needs no SDK, NuGet package or other new dependency. It is a native
   exe whose window is up about 140 ms after start (measured).

5. **System-DPI aware.** The layout scales by the screen's DPI (your 3440×1440 at 125% renders
   sharp, checked). It is not per-monitor aware: on a second monitor with a different scale,
   Windows would stretch it. You have one monitor.

## Behaviour that deliberately differs from SndVol

6. **An app's slider shows the app's own level.** SndVol draws app sliders scaled by the device
   level, and raises the device level when you push an app above it. Here the device slider and
   the app sliders are independent, and every slider has its number under it.

7. **Everything is polled; nothing relies on change events.** Levels and meters update about
   30 times a second, the app list about 4 times, and the device list once. Each poll rebuilds
   the picture from what Windows reports now, so a missed event can never leave a stale or
   missing slider (SndVol's main bug class). Measured cost on the UI thread: about 1 ms per
   level update, 2 ms per app-list poll, 3.5 ms per device-list poll.

8. **Channels are grouped by grouping GUID, exactly as SndVol groups them.** I did not group by
   exe. That would merge every WebView2 app (WhatsApp, Teams, Widgets all run
   `msedgewebview2.exe`) and break your watcher's merged WhatsApp slider. Two channels with the
   same name are numbered: "mpv", "mpv (2)".

9. **Exited apps leave at once.** A session whose process has exited is hidden even if Windows
   has not expired it yet. The exception is a session shared by several processes (WhatsApp
   Desktop's own session is one). It stays until Windows expires it, because it outlives the
   process that made it.

10. **Order.** System Sounds first, then apps in the order they first appeared. New apps go to
    the end. The order is kept when you switch devices and back.

11. **The device list picks which device you see; it does not change the Windows default** (the
    same as SndVol). The mixer follows the default device until you pick another one. Picking the
    default again makes it follow the default again.

12. **Devices whose level Windows cannot change are shown locked.** Your Arctis Nova Pro Wireless
    reports a volume range of 0 dB to 0 dB, so any level set on it stays at 100%. In SndVol the
    slider just snaps back. Here the level is greyed out and ignores input, the tooltip says why,
    and mute still works.

13. **Peak meters use a dB scale (-60 to 0 dB), not a linear one,** so quiet sound is visible.
    The meter is a column of small segments beside each slider, lit green from the bottom, that
    rises at once and falls gradually. The unlit segments are a dim grey of their own. (At first it
    was a plain grey bar like the slider track, and you asked why each channel had two sliders.)

14. **Input.** Clicking the slider jumps to that level. The wheel moves the channel under the
    pointer by 2 per notch, and touchpad half-notches add up. Shift+wheel, or the wheel over empty
    space, scrolls the row. Keyboard: Up/Down 1, PageUp/PageDown 10, Home/End, M or Space to mute,
    Left/Right to move between channels, Esc to close.

15. **Window.** On opening, it is wide enough for every app (up to 90% of the screen). While open
    it grows when apps appear, until you resize it yourself. Position and height are remembered
    in `%LOCALAPPDATA%\BetterVolumeMixer\window.txt`. Only one copy runs; starting it again
    brings the window forward (also out of the tray).

16. **Looks.** It follows the Windows dark/light app mode and your accent colour, with a dark
    title bar, device list and scroll bar in dark mode.

17. **Names and icons.** The name is the one the app gave its session. Failing that, a Store
    app's package display name, then the exe's description, product name, or file name. The
    icon is the session's own, then the exe's, then the Store package logo, then a generic
    icon. As a result, WhatsApp's own session is "WhatsApp" and your watcher's slider (also
    named WhatsApp) is "WhatsApp (2)".

18. **Errors** go to `%LOCALAPPDATA%\BetterVolumeMixer\errors.log`, each distinct one once per
    run. The program keeps running.

## Found on your machine

- **A native leak in the obvious design.** Windows hands back the same COM object for a session
  every time sessions are listed. `audioses.dll` keeps about 850 bytes per hand-out until that
  object's last reference is released. A mixer that keeps session objects between polls leaks
  that much per app per poll (18 MB over 2,000 polls in my first test run). This one fully releases every
  session object before each poll. Measured flat over 20,000 polls.
- Your headset's level is locked (item 12).
- System Sounds on your headset was muted before any test ran. The tests record every real app's
  level and mute at the start and check that nothing changed.

## Verified, and not verified

Verified by `tests\run_tests.ps1` (all passing), against the real audio stack:

- apps appearing (about 0.2 s), naming, grouping, ordering, and leaving (about 0.4 s);
- shared sessions;
- setting level and mute by mouse, wheel and keyboard (about 30 ms to reach Windows);
- changes made by other programs showing up (about 40 ms);
- device level, mute and the locked case, and device switching;
- the scroll row;
- the tray: X and Esc hide, no polling while hidden, opening from the icon, the menu and a second
  start, and Exit;
- per-tick latency and the leak check;
- the real exe started with SndVol's arguments (window in about 140 ms, correct size at 125%,
  second start hands over, X exits when there is no taskbar, exits on the install scripts'
  request);
- `install.ps1` / `uninstall.ps1` against scratch registry keys, including making a running copy
  exit cleanly.

Not verified:

- **`install.ps1` on the real registry**, so the taskbar's "Open Volume mixer" opening this mixer
  is untested end to end. IFEO applies to every start of `SndVol.exe`, so I expect it to work.
- **Meters with real sound.** The tests are silent by design. Reading the meters and drawing them
  are tested separately.
- **The light theme's look**, and Windows 11.
- **The tray icon on your real taskbar.** The tests never put one there. They call what a click
  calls instead, so the icon itself, its tooltip, the right-click menu's look, and the
  "hide when in front" timing of a real click are untested.
- If you use the registry tweak that brings back the Windows 7 tray flyout (`EnableMtcUvc=0`),
  clicking the speaker runs `SndVol.exe -f`. After installing, that opens this full mixer instead
  of the small flyout.

## Test side effects (all put back)

- The level of "Speakers (Virtual Desktop Audio)" was moved by 10 points and its mute toggled,
  then both were restored exactly. The current tests never write your headset's level or mute.
  Earlier in development, a test and a scratch probe did write them for a moment. The level
  could not move (it is locked), and mute was on for a few milliseconds, then restored and
  verified.
- Windows remembers a level per exe; for `MixerProbe.exe` it is left at 100%.
- A scratch key `HKCU\Software\BetterVolumeMixerTest` was created and deleted by the install test.
- The real exe the tests run saves its window position under `tests\out` (the
  `BETTERVOLUMEMIXER_DATA` variable, set only for the test processes), so your `window.txt` is
  never touched.
