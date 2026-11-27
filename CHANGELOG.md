# Changelog

Each version's section is its GitHub release's notes (release\make_release.bat takes them from here).

## Unreleased

- Peak caps on the meters: a segment marks the last peak and falls back down, slowly at first.
- The mouse wheel no longer changes levels; it only scrolls the channels when they don't fit.
- Nothing moves when the scroll bar comes or goes: its room is always kept.
- A tag button shows the apps' original names while you have renamed any.
- Device tiles that don't fit scroll: small arrows at the ends, or the mouse wheel over them.
- Drag device tiles to reorder them, or use Move left / Move right in their menu.
- Discord's channels are "Discord (notifications & media)" and "Discord (voice)", named that way
  from the start on any PC, and they first show together, notifications & media first.
- Rows no longer jump while the window is open: a new app goes at the end, and an app that
  stops keeps its row, greyed, until the window opens again.
- Auto-hide button in the top bar: while it is on, the window goes to the tray when you click
  another program.
- A channel's tooltip shows what each process runs (python.exe's script and its arguments) and
  which program started it.
- Three downloads: a setup that replaces the Windows volume mixer, a setup that keeps it, and the
  standalone exe.
- Fixed Claude's audio flickering between one "Claude" channel and "Claude" plus
  "Claude (sounds)" every second while claude-chime runs.
- Fixed thin slits of green left along the edge of meter segments after they went dark.

## 1.0

First release.

- Replaces the Windows volume mixer: the taskbar's "Open Volume mixer" and `sndvol` open it.
- Every app's level, mute and peak meter, kept up to date without stale or missing sliders.
- Output devices as clickable tiles: a click makes one the Windows default. Right-click for
  its Properties (to rename it), or to hide it from the mixer.
- A volume for headsets Windows cannot set (the Arctis Nova Pro Wireless), on top of their dial.
- Rename, hide or reorder app channels (drag them, or use the right-click menu); all of it
  lasts across restarts and app updates.
- Two looks: columns, or one row per app.
- Lives in the tray, can start with Windows, and updates itself from these releases.
