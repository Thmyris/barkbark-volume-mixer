# Changelog

What changed in each release. Newest first. "Unreleased" is everything
since the last release; it becomes the next version's notes (which the
app's update box shows as "What's new").

## Unreleased (since v1.1)

- Fixed Discord (voice) and loopback-capture sessions mirroring whatever else is playing in the
  background on their peak meters.
- Updated peak meter ballistics: snappy bar fall (~73 dB/s with no hold delay) paired with a
  foobar2000-style peak cap (500 ms hold followed by smooth 30 dB/s falloff).
- Made `install.ps1` restart the mixer in the tray (un-elevated) after installing, instead of
  leaving it closed after stopping the previous copy.
- Arranged the top-right toolbar buttons into a compact 2x3 grid (2 rows, up to 3 columns) aligned
  with the device tiles.
- Added a confirmation prompt when choosing Exit from the tray menu, and made external close
  messages (such as taskbar "Close window") hide to the tray instead of exiting.
- Fixed the window shifting toward the center when switching output devices; a moved window stays
  where you put it.
- Changed peak meters for apps, System Sounds, and the device to show the audio level regardless of
  each channel's volume slider.
- Added levels for apps that aren't playing: a greyed row's slider sets the level the app gets
  whenever it plays, also from the tray. A recent-apps (history clock) button shows up to 10 recent
  apps that aren't playing.
- Windows' installed apps list says "BarkBark Volume Mixer vX.Y" instead of "... version X.Y"
  (from the next installer on).
- Fixed long app names being cut off in the rows look; the name column fits the longest name.

## v1.1 (2026-11-27)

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

## v1.0 (2026-11-03)

- Initial release
