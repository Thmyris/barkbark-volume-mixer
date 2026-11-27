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
   The exe is copied to `C:\Program Files\BarkBarkVolumeMixer` because Windows runs it in place of
   a system program, so only administrators should be able to replace it. The script refuses to
   overwrite a redirect another program set (unless `-Force`), and `uninstall.ps1` removes only
   its own value. **I did not run it**: it needs admin and changes system settings. Run it
   yourself when you are happy (see the README).

3. **Tray icon** (added at your request on 2026-11-03; this replaced "no tray icon"). The program
   stays running with its own icon in the notification area (the SndVol icon), next to the Windows
   speaker icon, which belongs to Explorer and is unchanged. Choices I made:
   - X, Alt+F4 and Esc hide the window to the tray. "Exit" in the icon's right-click menu ends the
     program. WM_CLOSE from elsewhere (Task Manager's End task, Windows shutting down) still ends it.
   - While hidden it polls nothing: polling stops, and it picks up the current state the moment it
     opens again (tested: an app that started while it was hidden is there on open). It only
     answers Windows' calls when an app starts playing, to give it a saved level (item 20).
   - Left click opens it, or hides it when it is already in front. The click makes the taskbar the
     foreground window first, so "in front" means "lost the foreground less than 0.5 s before the
     click".
   - **Auto-hide** (added at your request on 2026-11-19): a button at the right end of the top bar
     (a small menu with the mouse pointer at its corner, pressed while on; off at first, remembered as `autohide`).
     While on, the window goes to the tray when another program's window takes the focus, so
     a tray click, a volume change and a click elsewhere is the whole visit. The mixer's own
     windows (its menus, message boxes) keep it open; that is judged after Deactivate, once the
     new window is in front. A window that never got the focus (Windows refused it) does not
     hide until it has had it. The tray click that made it hide counts as "in front" for 0.5 s,
     so that click does not open it again.
   - Right-click menu: "Open Volume Mixer" (bold, the default), "Start with Windows" (a tick), and
     "Exit", in the dark or light theme. The stock tick is a black picture that would vanish on the
     dark menu, so the menu draws its own.
   - **Start with Windows** (added at your request on 2026-11-03). It is off until you tick it; I
     did not turn it on for you, since it writes a startup entry to your account. Ticking it adds
     `"<this exe>" /tray` as `BarkBarkVolumeMixer` under `HKCU\...\CurrentVersion\Run`. With `/tray`
     only the icon shows at sign-in, and the program does nothing until you open it. A `/tray` start
     while a copy is running just exits.
     - The tick is read from the registry each time the menu opens. An entry that starts another
       copy (say, bin's after you installed) shows unticked; ticking it points it at this copy.
     - Task Manager's Startup tab can switch the entry off without removing it. It keeps that
       under `Explorer\StartupApproved\Run`; the format is undocumented. On your machine `02` in the
       first byte means on and `01`/`03` mean off, so an odd first byte counts as off and shows
       unticked. Ticking it again removes that switch, so it really starts.
     - `install.ps1` points an existing entry at the installed copy, and never adds one.
       `uninstall.ps1` removes the entry (and Task Manager's switch for it) when it starts the
       installed copy, and keeps one that starts another copy. Both write the `HKCU` of the account
       they run as. When you elevate with your own account, as usual, that is yours.
   - With no taskbar (Explorer not running), X really closes, since there is nothing to hide in.
     If Explorer restarts, the icon comes back.
   - The single-copy lock is now per desktop. With your copy always running, a single lock would
     stop the tests' copy from ever starting on its hidden desktop. A copy on another desktop could
     not show its window on yours anyway.
   - `install.ps1` and `uninstall.ps1` ask the installed copy to exit through a named event
     (`Local\BarkBarkVolumeMixer.Exit.<pid>`) and end it only after 3 s. Closing its window (the old
     way) no longer works, since a hidden window cannot be closed that way. I used an event rather
     than a window message because the tests found that a broadcast does not reach a copy on
     another desktop.
   - `build.ps1` renames a locked `bin\BarkBarkVolumeMixer.exe` (a copy you are running) to
     `BarkBarkVolumeMixer.old-<time>.exe` instead of failing or closing your copy.

20. **The name is BarkBark Volume Mixer** (at your request, 2026-11-03; "Better" dropped from
    it 2026-11-05, before the first release), version 1.0. It
    shows in the window title, the tray tooltip, Task Manager and the installer. Both live in
    `src\App.cs`. The internal names are `BarkBarkVolumeMixer` (renamed from `BetterVolumeMixer`
    at your request, 2026-11-05): the exe file, the data folder
    (`%LOCALAPPDATA%\BarkBarkVolumeMixer`, with your settings), the startup entry, the single-copy
    lock, the exit event and the release files. There is no code to carry over the old names:
    nothing was released, and on your PC only the data folder existed (no install, redirect or
    startup entry), so that folder is moved by hand
    (`Move-Item "$env:LOCALAPPDATA\BetterVolumeMixer" "$env:LOCALAPPDATA\BarkBarkVolumeMixer"`).

21. **The logo** (at your request, 2026-11-03): three mixer faders whose knobs are the app's own
    arrow thumbs, white on a blue-violet rounded tile, with the BarkBark paw badge in the top-left
    corner by the suite's standard (38% of the side, 2% inset, the glyph cut in a ring around the
    badge), drawn by `tools\make_icon.py` with `paw_badge.py` from the suite assets. The left
    fader's knob sits low, since the badge covers the top of that track. Blue-violet sets it apart
    from the volume controller extension (a speaker on blue). It is the exe's icon, and so the
    window's, the taskbar's, the tray's and the installer's (`assets\app.ico`, 16 to 256 px); the
    README shows `docs\logo.png`. The tray used SndVol's speaker before.

22. **Updates, like BBVideoCutter's** (at your request, 2026-11-03). The mixer looks up the latest
    release of `Thmyris/barkbark-volume-mixer` on GitHub a minute after it starts and then once a day
    (checked hourly), while it runs, also in the tray; "Check for updates" in the tray menu looks
    at once. Nothing is installed unless you say so.
    - **The offer:** the daily check shows a tray notification and turns the tray item into "Update
      to version X", instead of a window over what you are doing. Clicking either, or "Check for
      updates", opens the dialog: the version, what's new (the release notes), "Update now",
      "Later", "Skip this version" (the daily check then stays quiet about it), and "Check for
      updates automatically".
    - **The update:** an installed copy downloads `BarkBarkVolumeMixer-Setup.exe`; a portable copy
      downloads `BarkBarkVolumeMixer.exe` (the suite's standard is a portable zip, but this app
      ships no zip; `MixerForm.StartUpdate` picks the asset). After you agree, a PowerShell
      helper with a small progress window starts outside the mixer's job, waits for the mixer to
      close, then runs the installer silently (`/VERYSILENT /RELAUNCH=1`; it starts the mixer
      again) or puts the new exe in place of the portable one (the old one back if that fails) and
      starts it. The installer needs admin rights, so Windows asks once.
    - **The private repository:** GitHub answers an anonymous request for a private repository's
      releases with "not found". The mixer then asks again with the GitHub CLI's token
      (`gh auth token`), so updates work on a computer signed in to `gh` with access to the repo,
      like yours. Anyone else gets no updates until the repository (or a public copy of its
      releases) is public.
    - The update code is the BarkBark suite's shared one (`apps\updater\BarkBarkUpdater.cs` in the
      suite assets, copied to `src\BarkBarkUpdater.cs` unchanged); `src\App.cs` names the app,
      its version, repository and file names to it with `BarkBark.*` assembly attributes. The
      suite's `apps\README.md` is the standard other BarkBark apps follow.
    - A copy in the source tree (`bin` next to `src`) never looks by itself; "Check for updates"
      there says to use git and `build.ps1`.
    - Tested against a stand-in for GitHub on 127.0.0.1 that answers like the private repo: the
      retry with the token, the tray offer, skip, "Update now" for a portable and an installed
      copy, and the helper swapping the exe for real in a scratch folder. Not tested: a real
      GitHub release (there is none yet) and the installer run by the helper.

23. **Installer, portable zip and releases, like BBVideoCutter's** (at your request, 2026-11-03).
    `release\make_release.bat` (double-click; the work is in `make_release.ps1`) builds the exe,
    `BarkBarkVolumeMixer-Portable.zip` (a `BarkBarkVolumeMixer` folder with the exe) and
    `BarkBarkVolumeMixer-Setup.exe` (Inno Setup 6) into `release\out\`, then asks before
    publishing both as GitHub release `v<version>` with that version's `CHANGELOG.md` section as
    the notes. It refuses when the release exists or the commit is not pushed yet.
    - **Three ways to use it** (at your request, 2026-11-27): each release also has
      `BarkBarkVolumeMixer-Setup-KeepOriginalWindowsMixer.exe` (the same installer with "Open this mixer
      instead of the Windows volume mixer" unticked, built with `/DReplaceSndVol=0`) and the bare
      `BarkBarkVolumeMixer.exe`. Both installers have one AppId, so they install the same app, and
      Inno Setup remembers unticked options too, so an update through `-Setup.exe` keeps the
      Windows mixer for a copy that kept it.
    - **No portable zip** (at your request, 2026-11-27): the app is one exe, so the zip only
      wrapped it in a folder. A standalone copy's updater downloads the exe itself.
    - **The installer needs admin rights**, unlike BBVideoCutter's per-user one: the SndVol.exe
      redirect is in HKLM, and the exe Windows runs in place of a system program belongs where only
      administrators can change it (`Program Files\BarkBark Volume Mixer`). Options:
      "Open this mixer instead of the Windows volume mixer" (on; skipped when another program
      already redirects SndVol.exe), "Start with Windows" (on; the same entry as the tray menu's),
      and a desktop shortcut (off). It asks a running mixer to exit first (the install scripts'
      exit event). Uninstalling removes the redirect, the startup entry (also one ticked in the
      tray) and the files; your settings folder stays.
    - It starts the mixer as you, not as the administrator, after installing, and again after a
      silent update (`/RELAUNCH=1`).
    - `make_release.ps1` and `.bat` come from the BarkBark suite's templates (`apps\release` in
      the suite assets, filled in by `apps\new_app_release.py`); `installer.iss` is the app's own
      (it adds the SndVol.exe redirect). The installer names the exe explicitly, so a build
      without it fails instead of making an installer with nothing in it.
    - `install.ps1` / `uninstall.ps1` still work for a copy built from source.
    - Built and checked: the installer
      compiles with version 1.0. **Not run:** installing changes system settings (HKLM, Program
      Files) and needs your approval, so the installer itself is untested.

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
   - **A session leaves a shared slider only slowly** (2026-11-11, after "Claude (sounds)"
     kept coming and going). Your claude-chime watcher gives all of Claude's sessions its own
     grouping GUID (c1a0de00-...) every second, for one "Claude" slider. Claude's audio
     service session then gets a new random GUID about a second later, every time; neither
     claude-chime, your WhatsApp watcher nor this mixer sets it, so it is most likely Claude
     itself. Taken as it came, the session left and joined the Claude channel every second:
     one "Claude", then "Claude" and "Claude (sounds)", and back. Now a session joins a GUID
     other sessions have at once, but moves to a GUID no other session has only after keeping
     it for 5 seconds. So Claude's audio stays on the one "Claude" channel.

9. **Exited apps leave at once.** A session whose process has exited is hidden even if Windows
   has not expired it yet. The exception is a session shared by several processes (WhatsApp
   Desktop's own session is one). It stays until Windows expires it, because it outlives the
   process that made it.

10. **Order.** System Sounds first, then apps in the order they first appeared. New apps go to
    the end. The order is kept when you switch devices and back.
    - **Rows stay put while the window is open** (at your request, 2026-11-11: "items should
      not move relatively as more items pop in"). A new channel goes at the end, even when its
      saved place is higher up, and the window grows from its top left corner instead of its
      centre. A channel that ends keeps its row, greyed, its slider still working (item 20); if it comes back
      (the same channel, or one with the same name) it takes that row again. Everything takes
      its saved place, and greyed rows go, when the window opens again, and when you move,
      hide or show a channel or show another device. One cost: Discord's voice channel, when
      you join a call with the window open, goes at the end until the window opens again.

11. **Clicking a device tile makes it the Windows default and shows it** (changed at your request,
    2026-11-03: "that's what clicking icons is supposed to do", as in the taskbar's device list;
    before, a click only showed the device, as SndVol's dropdown does). The mixer follows the
    default device.
    - Windows has no documented call for this. The mixer uses `IPolicyConfig`
      (`CPolicyConfigClient`), the interface the Sound control panel's "Set Default" uses, as tools
      like SoundSwitch do. Like "Set Default", it sets the default for the console and multimedia
      roles. The default communications device is left as it is.
    - If Windows refuses, the click only shows that device, and the refusal goes to `errors.log`.
    - **Hiding a device** (at your request, 2026-11-03): "Hide" in a device's right-click menu
      takes its tile away; Windows keeps the device enabled. The list is kept in `settings.txt`
      (`hidden.devices`). A hidden device that is the Windows default still has its apps shown in
      the mixer; only its tile is gone. Hidden ones come back through the eye button (item 17).
    - Not tested for real: the tests record the request instead of sending it, so your default
      never changed during a test run. They do check that Windows hands out the interface.
    - At your request (2026-11-03) the dropdown became a row of tiles: each device's icon and its
      short name (Windows' description, such as "Speakers"), with "Default" under the default
      device and an accent bar under the one shown. The full name is in the tooltip. Tiles are
      108×68 px at 100% scaling, so many devices make the window wider, up to 90% of the screen;
      there is no wrapping.
    - **Too many tiles to fit** (at your request, 2026-11-10): the tiles scroll sideways in their
      own strip, and the buttons stay at the window's right end. A small arrow (‹ or ›) sits over
      each end of the strip while more tiles are that way; a click scrolls one tile. The wheel
      over the tiles scrolls them too (up or tilting left goes left), and a tile reached with Tab,
      or the device newly shown, scrolls into view. The arrows cover the end of the strip instead
      of taking room beside it, so the tiles don't move when they come or go.
    - **Reordering devices** (at your request, 2026-11-10), like apps: drag a tile (an accent
      bar shows where it will land; near an arrow the tiles scroll), or use "Move left/right" in
      its menu. A drag is not a click, so it doesn't make the device the default. The order is
      kept in `settings.txt` as `device.order`, a tab-separated list of device ids, also for
      devices not connected now. A device never moved goes after the ones that were, in Windows'
      order.

    - **Right-click menus** (at your request, 2026-11-03). On the device channel and on every
      device tile: "Properties" opens Windows' Properties dialog for that device, whose
      General tab has the name to edit (and Levels, Enhancements, Advanced). "Sound control panel"
      opens the Playback list. On System Sounds: "Windows sounds" opens the Sounds tab. These run
      the same commands SndVol does (`rundll32 shell32.dll,Control_RunDLL mmsys.cpl,,<device
      id>,general`, found in `SndVol.exe`), so the dialogs are Windows' own. App channels have no
      menu, as in SndVol. The menu key and Shift+F10 open them too.

12. **A device whose level Windows cannot change gets the mixer's own volume** (at your request,
    2026-11-03; it used to be shown greyed out). Your Arctis Nova Pro Wireless reports a volume
    range of 0 dB to 0 dB, so any level Windows sets stays at 100%; in SndVol the slider snaps back.
    Its real volume is the base station's dial, which this mixer cannot read or set; you keep that
    as the physical knob, and this slider is the digital one.
    - It works like a device volume: the apps' numbers never change (WhatsApp stays 44 while the
      headset is at 50). The mixer sets each app session's channel volumes (`IChannelAudioVolume`),
      a second per-session level that Windows multiplies with the app's own level. The app level
      that this mixer, the Windows mixer and your watcher read and write is never touched, so the
      watcher sees no change and nothing fights.
    - A new app gets the level the moment Windows creates its session (a session notification),
      before it plays: 1 ms after the test app was ready. Each app-list poll puts it back if an app
      changed its own channel volumes.
    - The level is saved per device in `settings.txt` (`gain.<device id>=0.50`). A device whose
      level was never set is never touched, so another copy (the tests run one) never resets yours.
    - While it is below 100, a check every 2 seconds keeps it on, also while the window is hidden,
      so a headset that was unplugged and comes back gets it again.
    - It applies while the program runs (it stays in the tray). After Exit, apps already playing
      keep the level; apps started later play at full volume until it runs again.
    - Mute is the device's own mute, which Windows can set on this headset.
    - Tested with sound on the real headset (you were on the monitor speakers): a -30 dB tone read
      -30 dB on the device meter at 100 and -36 dB at 50, the app kept 100 and its meter, and every
      session's channel volumes were put back afterwards.

13. **Peak meters use a dB scale (-60 to 0 dB), not a linear one,** so quiet sound is visible.
    The meter is a column of small segments beside each slider, lit green from the bottom, that
    rises at once and falls gradually, after staying at a new peak for 50 ms (at your request,
    2026-11-08; with updates every 33 ms it starts falling 66 ms after the peak). The unlit segments are a dim grey of their own. (At first it
    was a plain grey bar like the slider track, and you asked why each channel had two sliders.)
    An app's meter is scaled by that app's level. The sound test found that Windows meters an app
    before its own level and mute (a -30 dB tone read -30 dB at level 100, at 50 and muted), so the
    meter did not move when you lowered the slider. It now shows what the app sends on to the device,
    like the device's meter (which Windows measures after the app levels). A muted app's meter
    still moves, in grey, so you can see it is making sound.
    - **Peak cap** (at your request, 2026-11-05, "like foobar2000"): one segment stays at the
      highest recent peak, in a lighter green (darker in the light theme; white-ish over a muted
      app's grey). It starts falling at once (a 0.5 s hold felt too long, 2026-11-05), with
      gravity: slowly at first, so it stays on its segment for about 0.2 s, less than a tenth of
      the meter in its first 0.5 s, the whole meter in about 2 s. A new peak lifts it at once. It is worked out in `ChannelStrip.SetPeak`, once per 33 ms tick, so it costs nothing
      extra, and the meter is redrawn only when the bar or the cap moves to another segment.

14. **Input.** Clicking the slider jumps to that level. The wheel never sets a level (at your
    request, 2026-11-05; it used to move the channel under the pointer by 2 per notch). Anywhere
    over the apps, sliders included, it scrolls the channels when there are more than fit; over
    the device's channel it does nothing. Keyboard: the arrows along a slider 1 (Up/Down in columns,
    Right/Left in rows), PageUp/PageDown 10, Home/End, M or Space to mute, the other two arrows to
    move between channels, Esc to close.

15. **Window.** Every time it opens (start, tray icon, second start), it is sized to fit its
    channels (up to 90% of the screen wide) and put in the middle of the screen the pointer is on
    (changed at your request on 2026-11-03; it used to reopen where you left it). While open it
    grows and shrinks around its centre as apps come and go, until you resize it yourself; the
    next open fits it again (growing from its top left corner when a channel is added; see
    item 10). It grows for at most 10 app channels (System Sounds counts as one;
    at your request, 2026-11-03): past that the size stays and the rest scroll, sideways in
    columns, down in rows. The scroll bar's room (under the apps in columns, beside them in rows)
    is always kept, empty while the bar is not needed, so nothing moves when it comes or goes (at
    your request, 2026-11-10; before, the rows got narrower and the columns' window grew taller
    and re-centred). The window is sized with that room, so the sliders keep the length they had
    without the bar. Nothing about the window is saved any more. Only one copy runs;
    starting it again brings the window forward (also out of the tray).

16. **Looks.** It follows the Windows dark/light app mode and your accent colour, with a dark
    title bar and scroll bars in dark mode.
    - The slider's thumb is an arrow like the Windows trackbar's (at your request, 2026-11-03; it
      was a round knob): a flat bar across the track with a point aimed at the meter, right in
      columns and down in rows. It is drawn, not taken from the Windows theme, so it follows the
      accent colour and greys out when muted like the rest of the slider.
    - **Two layouts** (the row look added at your request, 2026-11-03). Columns are the old look.
      Rows: the device on top, then one line per app (icon, name, a horizontal slider with its
      segmented meter under it, the number, mute), scrolling down. In rows the window is 560 px wide
      and as tall as its rows (up to 90% of the screen). The button at the top right shows a small
      picture of the other look and switches to it, keeping the window's centre. The choice is
      saved in `%LOCALAPPDATA%\BarkBarkVolumeMixer\settings.txt` (`look=rows` or `look=columns`).
      The same file keeps the device volumes of item 12. The look is not in the tray menu.
    - The column look's window is now 506 px tall at 100% scaling (it was 470), since the device
      tiles make the top bar taller.

17. **Names and icons.** The name is the one the app gave its session. Failing that, a Store
    app's package display name, then the exe's description, product name, or file name. The
    icon is the session's own, then the exe's, then the Store package logo, then a generic
    icon.
    - **One app, one channel, also with your own controllers** (fixed at your request,
      2026-11-03). WhatsApp showed twice on your headset. Its own session, made by
      `WhatsApp.Root.exe`, was one channel, named "WhatsApp" after its package. The other was the
      group your `whatsapp volume mixer watcher` makes: its "WhatsApp" slider plus the WebView2
      helper that plays the sound, which `WhatsApp.Root.exe` started. Two channels are now merged
      when they have the same name and a process of one started a process of the other (directly or
      further down the line). That joins an app with its helper processes. Different apps never
      match, and neither do two copies of one app (two mpv windows), since neither started the other.
    - The merged channel shows the level of a session that names itself, which is what your
      controllers keep at their level: 44% here, where WhatsApp's own session sat at 100%. Moving
      it sets every member.
    - Your other controller, `claude-chime` ("Claude"), was already one channel per device; nothing
      changed for it.
    - **Renaming** (at your request, 2026-11-03): every app channel's right-click menu has
      "Rename", which opens a box over the name (Enter keeps it, Esc cancels, clicking elsewhere
      keeps it), and "Use original name". An empty name also goes back to the original. The
      tooltip of a renamed channel says what it was called.
      - A name is kept in `settings.txt` under the app's own name and what its process plays:
        `name.Discord|sounds=...`. Neither changes when an app updates or moves folder, so the
        name lasts. Discord's sounds and voice channels are renamed separately. Two copies of one
        app (two mpv windows) share a name and are numbered after it.
      - Same-named apps without a known role (two mpv windows) cannot be told apart this way.
    - **Hiding an app** (at your request, 2026-11-03): "Hide" in an app channel's menu takes the
      channel away, kept like a name (`hide.<app>|<role>=1` in `settings.txt`), so the app stays
      hidden when it starts again or updates. Its sound is not touched.
    - **The eye button** (top right, next to the look button) is there only while an app or a
      device is hidden. Clicking it shows the hidden ones, dimmed, with "Show" in their menus in
      place of "Hide"; clicking it again hides them. "Show" brings one back for good; with nothing
      hidden left, the button goes. It replaced the device menu's "Show hidden devices" list.
    - **The tag button** (at your request, 2026-11-10), next to the eye button, works the same
      way for names: it is there only while a channel shown has a name you gave it. Clicking it
      shows every channel under its original name; clicking it again shows your names. It renames
      nothing, and turns itself off when no name of yours is left. It is not saved: the mixer
      always starts with your names.
    - **Reordering apps** (at your request, 2026-11-03): drag a channel by its icon or name (the
      slider still sets the level), and an accent bar shows where it will land; or use "Move
      left/right" ("Move up/down" in the rows look) in its menu. The order is kept in
      `settings.txt` as `order`, a tab-separated list of the names the mixer gives the apps before
      a rename and numbering ("Discord (voice)"), so a rename doesn't lose the place. An app that
      starts again takes its saved place; an app not in the list goes at the end, as before.
      Apps not running when you move another keep their places in the list. System Sounds can be
      moved too. Two copies of one app ("mpv", "mpv (2)") share one place.
      The cue that a channel can be dragged is kept quiet (at your request): six faint dots
      (above the icon in columns, at the left edge in rows) while the pointer is on the channel,
      a little brighter with the move cursor (four arrows) on the icon or name.
    - **Double-click an app's channel** (anywhere but its slider and mute button; at your request,
      2026-11-03) to bring the app's window to the front. A window on another screen is moved
      onto the mixer's screen first: same size as far as it fits, same distance from the working
      area's corner; a maximized one is maximized there, a minimized one is restored. The window
      is the top one the taskbar would list, of the channel's processes and of the ones they came
      from with the same exe (Discord's and Vivaldi's sound comes from helpers whose parent has
      the window; a WebView2 app's helpers come from the app's own exe, which counts too), else of
      any process with that exe; a Store app's frame counts by the window in it. An app closed to
      the tray (WhatsApp, ShareX, TeamViewer) has its hidden main window shown, as it was last
      (maximized if it was): hidden, unowned, with a title, a title bar, a system menu and a
      real size, which none of the other hidden windows apps keep has (IME, GDI+, DDE, a tray
      icon's). It is never done by starting the app again or clicking its tray icon (a tray click
      can mean something else: in ShareX it can start a capture). An app with no such window (a
      service, System Sounds) is left alone.
      The double-click is counted by the channel itself, so quick clicks on the slider and mute
      button still each count once.
    - **An `.ico` file a session names is drawn from its largest frame**, scaled down (at your
      request, 2026-11-03). WhatsApp's icon looked cut off because the watcher's
      `slider-icon.ico` had every small frame cropped; only its 256 px frame was right. .NET's
      `Icon` class skips frames stored as PNG, so the mixer reads the frame list itself. Exe and
      dll icons are unchanged (their small frames are used as before).
    - **Discord's two channels are named by what they play** (at your request, 2026-11-03: not
      merged, named as they are): "Discord (notifications & media)" and "Discord (voice)" (the
      first was "Discord (sounds)", then "Discord (notifications)", until you asked for
      "notifications & media" on 2026-11-10). They are two helper
      processes of the main `Discord.exe`, which has no session itself, so they are not merged.
      When channels share a name, each one whose process has a known role gets it:
      - "sounds": Chromium's audio service, which plays the app's own sounds. Its command line has
        `--utility-sub-type=audio.mojom.AudioService`. This holds for every Chromium/Electron app.
      - "voice": a process that loaded a module with "voice" in its name (`discord_voice.node`).
      - Next to a voice process, the audio service is labelled "notifications & media", since
        there it plays everything of the app's own: message and call sounds, and videos and
        audio played in chats. Calls (and streams watched in a call) come from the voice
        process. Without a voice process it stays "sounds". A name you give it is kept under
        "sounds" either way.
      - **Alone, too** (at your request, 2026-11-04): Discord's voice process exists only after
        you join a call, so outside one the sounds were a lone "Discord" channel. That lost its
        place in the order too, which is keyed by the name. An app seen once with a voice process
        is now remembered in `settings.txt` (`voice.Discord=1`), and from then on its channels are
        named by role even when alone: "Discord (notifications & media)", or "Discord (voice)".
        An app never seen with a voice process (Vivaldi, Claude, WhatsApp's audio services)
        keeps its plain name.
      - **Discord is built in** (at your request, 2026-11-10): "Discord", "Discord PTB" and
        "Discord Canary" count as apps with a voice process from the start, so on a new PC their
        channels are named by role before any call. It is only about names: a channel shows
        only while the app plays.
      - **Together, notifications first** (at your request, 2026-11-10): when an app's role
        channels first appear, they go next to each other, "notifications & media" then
        "voice", where the first of them is. Before, the voice channel, which appears only once
        you join a call, went to the end. A channel you dragged keeps its saved place for good.
        A saved place under the old "(notifications)" name moves to the new one.

      Neither looks at the install folder or version (`app-1.0.9266`), and the one saved fact is
      keyed by the app's name, so the names survive Discord updates. They would only break if Discord renamed `discord_voice.node`
      or Chromium renamed its audio service; the channel then falls back to "Discord (2)". A
      channel whose role is unknown keeps the plain numbering ("mpv", "mpv (2)").

18. **Errors** go to `%LOCALAPPDATA%\BarkBarkVolumeMixer\errors.log`, each distinct one once per
    run. The program keeps running.

19. **Microphone playback shows only while it plays** (at your request, 2026-11-03). When Windows
    plays an input device to an output ("Listen to this device", or a Bluetooth hands-free call),
    the session belongs to `svchost.exe`, and its id carries the input device's GUID where an app's
    is all zeros. Windows keeps that session after the playing stops, so the mixer shows it only
    while it is active. On your machine it was "Microphone (here come dat boi Hands-Free HF
    Audio)". Its GUID is a capture device that the device enumerator no longer lists (the phone is
    disconnected) but the endpoint store (`HKLM\...\MMDevices\Audio\Capture`) still has, so that
    store is what's checked.

20. **Levels for apps that aren't playing** (at your request, 2026-11-27: an app that only shows
    while a sound plays, like a notification, can't be set in time; "if user changes them the
    program writes a rule that that program should be that volume level forever until user
    changes it again, even if its not alive"). `src\AppLevels.cs`, `src\SessionWatch.cs`.
    - **Where you set it:** the greyed row of an app that ended keeps a working slider. The bell
      button (top right, remembered as `resting`) shows every other app the mixer has met that
      isn't playing now, greyed, after the playing ones. Moving either slider saves the level as
      `level.<app>|<role>`. Mute does nothing on these rows; their menu has only "Forget this app",
      which takes the app and its level away.
    - **The app:** known by its own name and role, as renamed and hidden apps are (`Mixer.AppKey`),
      so it holds across restarts and updates. Every app the mixer meets is noted as
      `app.<app>|<role>=<last level>\t<name>\t<icon>`; that is the bell's list.
    - **Applying it:** Windows calls the mixer whenever any app opens a session on any output
      device (`IAudioSessionNotification`; `IMMNotificationClient` brings new devices in). The
      window then lists that device's channels with a mixer of its own, named exactly as the window
      names them, and gives the new session its app's level. Nothing polls, so it also works while
      the window is in the tray. Measured: about 50 ms from Windows' call to the level being set,
      one look at the device about 15 ms. A session without a name is looked at again (10 ms to 1 s),
      since apps often name it just after opening it, which can change which app it is. Windows
      itself also remembers an app's last level for its next session, so after the first time the
      sound starts at the saved level from its first sample.
    - **While it plays,** moving its slider also changes its saved level, so the saved level never
      fights you. Apps without a saved level are left as they are.
    - Only new sessions get the level: an app already playing when the mixer starts keeps its own.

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
- auto-hide: off at first, its button turns it on and it is remembered, the mixer's own window in
  front keeps it, another program's hides it within 100 ms, and the tray click that hid it does
  not open it again;
- "Start with Windows" against scratch keys: ticking, unticking, an entry for another copy, Task
  Manager's off switch. Your real startup entry is checked to be unchanged after the run;
- the real exe started with `/tray`: no window, no second copy, opens centred when started
  normally, exits on request;
- the window's size following the apps (one channel wider per app, from its left edge while open), and the
  device's slider lining up with the apps' (with and without the scroll bar), and no slider
  moving when the scroll bar comes or goes, in either look;
- the tag button for original names; the device tiles scrolling in a narrow window (arrows,
  wheel, a tile reached with Tab), dragged and moved from their menus, with the order kept;
- the right-click menus: each item's command (recorded, not run, in the window tests), and the real
  Properties dialog opening on the hidden desktop (`tests\out\snapshot-properties.png`), closed
  again without changes;
- names by role: probes posing as an audio service and as a voice process get
  "(notifications & media)" and "(voice)", a plain one keeps its name; with the voice probe
  gone the sounds probe keeps its name and its place in the order, while an audio service never
  seen with voice keeps its plain name; a "Discord Canary" sounds probe is named by role with no
  call seen; a voice channel shows right under its sounds channel, ahead of an app started in
  between, until dragged; an old "(notifications)" saved place moves to the new name;
- a session given another's grouping GUID from outside (as claude-chime does) joins its channel
  at once, stays through flips to a GUID of its own and back, and leaves once it keeps its own;
- rows staying put while the window is open: an ended app's row greyed in place, taken back when
  the app returns, a new app at the end though saved first, the window not moving, and the
  saved order with no greyed rows after closing to the tray and opening again;
- levels for apps that aren't playing: a greyed row's slider saving a level (its mute doing
  nothing), the app getting it when it plays again while the window is in the tray with nothing
  polling (within 100 ms of Windows' call), its live slider changing the saved level, the bell
  button's greyed rows (`tests\out\snapshot-bell.png`, `snapshot-resting.png`), the app taking its
  bell row when it plays, and "Forget this app" leaving it at its own level after;
- hiding a device and an app (kept across the app starting again), the eye button showing them
  dimmed with "Show", and going when nothing is hidden (`tests\out\snapshot-hidden.png`);
- reordering apps: a new app at the end, the menu's Move items (disabled at the ends, up/down in
  rows), the order saved and kept when an app starts again, and a drag by the name with the
  drop bar shown (`tests\out\snapshot-reorder.png`);
- a double-click on an app's name picking that app's window (a probe's window that can't be
  seen or activated; the bringing itself is recorded, not done), and not on the slider, on two
  slow clicks, or on System Sounds; an app closed to the tray (a probe whose window is never
  shown) having its hidden window picked and shown; placing a window on another screen (worked
  out on made-up screens; with a second screen, the probe's unseen window is really moved onto
  it, never onto the primary one);
- the device tiles: one per device, the shown one and the default one marked; a click asking
  Windows to make that device the default (recorded, not sent) and showing it;
- the row look: switched by its button with the centre kept, every channel a row, the device's
  slider in line with the apps', clicking and Right on a row's slider, scrolling down to the last
  row, the choice saved, and switching back (`tests\out\snapshot-rows.png`);
- meters with real sound (you asked for it and mute the monitor with its remote): a -30 dBFS tone
  for about 3 seconds on the device named like "monitor" and no other. The app's meter reads
  -30 dB and lights the matching segments, shows -36 dB at level 50, the device's meter moves, and
  both empty after the tone stops (in about 0.35 s). `run_tests.ps1 -SoundDevice ''` skips it;
- per-tick latency and the leak check;
- the real exe started with SndVol's arguments (window in about 190 ms, correct size at 125%,
  centred, second start hands over, X exits when there is no taskbar, exits on the install scripts'
  request);
- `install.ps1` / `uninstall.ps1` against scratch registry keys, including making a running copy
  exit cleanly and their handling of the startup entry.

Not verified:

- **`install.ps1` on the real registry**, so the taskbar's "Open Volume mixer" opening this mixer
  is untested end to end. IFEO applies to every start of `SndVol.exe`, so I expect it to work.
- **The light theme's look**, and Windows 11.
- **The tray icon on your real taskbar.** The tests never put one there. They call what a click
  calls instead, so the icon itself, its tooltip, and the "hide when in front" timing of a real
  click are untested. The menu is only seen as a picture drawn off-screen
  (`tests\out\snapshot-tray-menu.png`), not opened for real.
- **A real sign-in with "Start with Windows" on.** Testing it would mean signing out. The hidden
  start itself is tested; that Windows runs the entry, and that the icon appears that early, is not.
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
- A scratch key `HKCU\Software\BarkBarkVolumeMixerTest` is created and deleted by the install test
  and the "Start with Windows" test. Your real `Run` key is only read.
- The real exe the tests run keeps its data folder under `tests\out` (the
  `BARKBARKVOLUMEMIXER_DATA` variable, set only for the test processes), so your
  `%LOCALAPPDATA%\BarkBarkVolumeMixer` is never touched.
