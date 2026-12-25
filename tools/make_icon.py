"""Draws the app's icon and logo with the BarkBark suite's app icon maker (apps/make_app_icon.py in
the BarkBark suite assets): three mixer faders with the app's arrow-shaped knobs, white on a
blue-violet tile, the paw badge in the top-left corner. Needs Pillow.

    python tools/make_icon.py

Writes assets/app.ico (16 to 256 px, for the exe, the window, the tray and the installer) and
docs/logo.png (256 px, for the README). Requires BARKBARK_ASSETS to point at the assets folder.
"""
import importlib.util
import os
import sys

from PIL import Image, ImageDraw

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
BRAND = os.environ.get('BARKBARK_ASSETS') or ''
TILE = (88, 86, 214)   # blue-violet
GLYPH = (255, 255, 255)

# The faders, in shares of the side: track x centres, track top and bottom, and each knob's
# height on its track (0 bottom, 1 top). The glyph's box is about 72% of the side, centred.
TRACKS_X = (0.29, 0.50, 0.71)
TOP, BOTTOM = 0.16, 0.84
KNOBS = (0.24, 0.76, 0.50)   # the left one low: its top runs under the badge
TRACK_W = 0.055
KNOB_W, KNOB_H = 0.17, 0.085   # the knob's bar, before its point
POINT = 0.05                   # how far the point sticks out to the right


def app_icon_maker():
    if not BRAND:
        sys.exit('BARKBARK_ASSETS is not set')
    path = os.path.join(BRAND, 'apps', 'make_app_icon.py')
    if not os.path.exists(path):
        sys.exit('make_app_icon.py not found at %s - set BARKBARK_ASSETS' % path)
    spec = importlib.util.spec_from_file_location('make_app_icon', path)
    mod = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(mod)
    return mod


def glyph(n):
    """The faders on their own transparent layer, n x n."""
    img = Image.new('RGBA', (n, n), (0, 0, 0, 0))
    d = ImageDraw.Draw(img)
    for x, k in zip(TRACKS_X, KNOBS):
        tw = TRACK_W * n
        d.rounded_rectangle([x * n - tw / 2, TOP * n, x * n + tw / 2, BOTTOM * n], radius=tw / 2, fill=GLYPH + (255,))
        y = (BOTTOM - k * (BOTTOM - TOP)) * n
        left, right, h = (x - KNOB_W / 2) * n, (x + KNOB_W / 2 - POINT) * n, KNOB_H * n
        # Like the app's slider thumb: a bar across the track with a point to the right.
        d.polygon([(left, y - h / 2), (right, y - h / 2), (right + POINT * n, y), (right, y + h / 2), (left, y + h / 2)],
                  fill=GLYPH + (255,))
    return img


def main():
    ico = os.path.join(ROOT, 'assets', 'app.ico')
    logo = os.path.join(ROOT, 'docs', 'logo.png')
    app_icon_maker().build(glyph, TILE, ico, logo=logo)
    print('wrote', ico)
    print('wrote', logo)


if __name__ == '__main__':
    main()
