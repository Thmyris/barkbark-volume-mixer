# Changelog

Each version's section is its GitHub release's notes (release\make_release.bat takes them from here).

## Unreleased

- Added levels for apps that aren't playing: a greyed row's slider sets the level the app gets
  whenever it plays, also from the tray. A bell button shows every app that isn't playing.
- Windows' installed apps list says "BarkBark Volume Mixer vX.Y" instead of "... version X.Y"
  (from the next installer on).

## v1.1 - 2026-11-27

- Added peak caps to the meters; they fall back slowly at first.
- Added a tag button that shows apps' original names while any are renamed.
- Added scrolling for device tiles that don't fit (end arrows or mouse wheel).
- Added reordering of device tiles by drag or Move left / Move right.
- Added an auto-hide button: the window goes to the tray when you click outside the program.
- Added what each process runs, and which program started it, to channel tooltips.
- Added three downloads: a setup that replaces the Windows volume mixer, a setup that keeps it,
  and a standalone exe.
- Changed Discord into two channels, "Discord (notifications & media)" and "Discord (voice)",
  side by side, out of the box.
- Fixed rows jumping while the window is open; new apps go last, stopped ones stay greyed.
- Fixed Claude's audio flickering between one and two channels while claude-chime runs.
- Fixed thin green slits along meter segments after they go dark.

## v1.0

- Initial release
