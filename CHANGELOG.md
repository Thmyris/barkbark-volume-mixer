# Changelog

Each version's section is its GitHub release's notes (release\make_release.bat takes them from here).

## Unreleased

- Peak caps on the meters: a segment marks the last peak and falls back down, slowly at first.
- A tag button shows the apps' original names while you have renamed any.
- Device tiles that don't fit scroll: small arrows at the ends, or the mouse wheel over them.
- Drag device tiles to reorder them, or use Move left / Move right in their menu.
- Discord gets two channels, "Discord (notifications & media)" and "Discord (voice)", side by
  side, out of the box.
- Auto-hide button in the top bar: while it is on, the window goes to the tray when you click
  outside the program.
- A channel's tooltip shows what each process runs (python.exe's script and its arguments) and
  which program started it.
- Three downloads: a setup that replaces the Windows volume mixer, a setup that keeps it, and the
  standalone exe.
- BUG FIX: Rows no longer jump while the window is open: a new app goes at the end, and an app
  that stops keeps its row, greyed, until the window opens again.
- BUG FIX: Claude's audio no longer flickers every second between one "Claude" channel and
  "Claude" plus "Claude (sounds)" while claude-chime runs.
- BUG FIX: No more thin green slits along the edge of meter segments after they go dark.

## v1.0

- Initial release
