#!/usr/bin/env python3
"""Regenerate the Windows tray/app/overlay icons from the macOS brand art.

Requires Pillow (`pip install pillow`). Run from anywhere:

    python3 windows/scripts/gen_icons.py
"""
from pathlib import Path

from PIL import Image, ImageDraw

ROOT = Path(__file__).resolve().parents[2]
SRC = ROOT / "windows" / "src" / "AICreditPulse.App" / "Assets"
SRC.mkdir(parents=True, exist_ok=True)


def ico(source: Path, target: Path, sizes=(16, 20, 24, 32, 48, 64, 128, 256)) -> None:
    image = Image.open(source).convert("RGBA")
    image.save(target, format="ICO", sizes=[(size, size) for size in sizes])


for color in ("green", "amber", "red", "grey"):
    ico(ROOT / "Sources" / "AICreditPulseCore" / "Resources" / f"icon-{color}.png",
        SRC / f"tray-{color}.ico")

ico(ROOT / "Assets" / "AppLogo.png", SRC / "app.ico",
    sizes=(16, 20, 24, 32, 40, 48, 64, 128, 256))

COLORS = {
    "green": (46, 160, 67),
    "amber": (245, 165, 36),
    "red": (218, 54, 51),
    "grey": (128, 128, 128),
}
for name, rgb in COLORS.items():
    for size in (16, 32):
        image = Image.new("RGBA", (size, size), (0, 0, 0, 0))
        draw = ImageDraw.Draw(image)
        pad = max(1, size // 16)
        draw.ellipse((pad, pad, size - 1 - pad, size - 1 - pad), fill=(255, 255, 255, 235))
        inset = max(2, size // 5)
        draw.ellipse((inset, inset, size - 1 - inset, size - 1 - inset), fill=rgb + (255,))
        image.save(SRC / f"overlay-{name}-{size}.png")
    Image.open(SRC / f"overlay-{name}-32.png").save(
        SRC / f"overlay-{name}.ico", format="ICO", sizes=[(16, 16), (32, 32)])

logo = Image.open(ROOT / "Assets" / "AppLogo.png").convert("RGBA")
logo.thumbnail((128, 128), Image.LANCZOS)
logo.save(SRC / "logo.png")
print(f"Icons written to {SRC}")
