# SndVol's integer fault: test results (2026-11-05)

## Setup

SndVol ran on a hidden desktop, switched through its own device menu to VR Speakers. A silent
test app sat there at 13%; its stream was opened but never started. Levels were read exactly, not
rounded.

| Test | App level after |
|---|---|
| A. Master slid 100 → 6 → 100 from outside (volume keys, taskbar, our mixer), with SndVol open | 0.13, unchanged |
| B. Master moved 100 → 6 → 100 with SndVol's own master slider | 0.13, unchanged |
| C. At master 6%, the app's slider in SndVol nudged one notch up | 0.3333 |
| …then one notch back down | 0.1667 |
| …then master back to 100% | 0.1667: it shows 17, not 13 |

## What actually happens

- **What SndVol shows:** it draws each app as app × master, as a whole number. At master 6%, a
  13% app shows as 0.78 → "1", and its slider has only 7 positions (0 to 6).
- **What it writes back:** when you touch that slider, it writes the position divided by the
  master: 1 ÷ 6 = 16.7%, 2 ÷ 6 = 33.3%. 13% can't be reached at all, and the error stays when the
  master goes back up. The lower the master, the coarser the steps; at 6% they're 16.7 points
  apart.
- **The earlier "hidden" rescaling:** most likely the same arithmetic. When you drag an app above
  the master, SndVol raises the master and rewrites the other apps to keep their shown loudness.
  This case was not tested.

## Our mixer

Our mixer doesn't have this problem: its sliders are the app's own level (0–100, 1% steps)
whatever the master is. 13 writes exactly 0.13 at master 6% or at 100%. Tests A and B, plus the
earlier ones, show nothing else rewrites it. The only way to get the fault now is to use SndVol's
app sliders. Installing ours with `install.ps1` makes the taskbar's "Open Volume mixer" open ours,
so you stop landing in SndVol by accident.

## Side finding

The first test app on VR Speakers was renamed "Claude" and set to 1% by another program. This
matches the Claude channel's 1%. It's most likely the claude-chime tool, which claims sessions
started under Claude; the test probe's detach mode (`MixerProbe.exe detach`) exists to dodge it.
Restarted detached, the test app was left alone. Which process did it was not confirmed.
