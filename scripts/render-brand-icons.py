"""Render the original ArenaDesktop icon family with Pillow 13.0 on Windows."""

from __future__ import annotations

import argparse
import io
import os
from pathlib import Path
import struct

from PIL import Image, ImageDraw, ImageFont

ROOT = Path(__file__).resolve().parents[1]


def png(image: Image.Image) -> bytes:
    out = io.BytesIO()
    image.save(out, format="PNG", optimize=True)
    return out.getvalue()


def ico(frames: dict[int, bytes]) -> bytes:
    # Explicit, complete PNG frames: PortableApps extracts the 16, 32,
    # and 256 px entries verbatim, so do not let a writer rescale them.
    entries = bytearray(struct.pack("<HHH", 0, 1, len(frames)))
    offset = 6 + 16 * len(frames)
    for size, contents in frames.items():
        dimension = size if size < 256 else 0
        entries.extend(struct.pack("<BBBBHHII", dimension, dimension, 0, 0, 1, 32,
                                   len(contents), offset))
        offset += len(contents)
    return bytes(entries) + b"".join(frames.values())


def font(filename: str, size: int) -> ImageFont.FreeTypeFont:
    return ImageFont.truetype(
        str(Path(os.environ.get("WINDIR", r"C:\Windows")) / "Fonts" / filename), size
    )


SIZES = (16, 20, 24, 32, 40, 48, 64, 128, 256)
APP_ICON = "src/ArenaDesktop/arena.ico"
ARTWORK = "assets/arena.png"
ARTWORK_SIZE = 512
OTHER_FRAMES = {"packaging/paf/App/AppInfo/appicon_128.png": 128}
INK = "#113949"
CYAN = "#58E9F4"


def mark(size: int) -> Image.Image:
    # Keep a wider gap and a stronger center stroke on the 16 px glyph.
    units = 16 if size == 16 else 32
    scale = 4 * size / units
    image = Image.new("RGBA", (size * 4, size * 4))
    draw = ImageDraw.Draw(image)
    if units == 16:
        left = [(1.1, 4), (3.2, 2.5), (7.1, 7.3), (7.1, 8.7), (3.2, 13.5),
                (1.1, 12), (4.3, 8)]
        face = [(2, 4.05), (3.1, 3.35), (6.4, 7.7), (6.4, 8.3), (3.1, 12.65),
                (2, 11.95), (5.1, 8)]
    else:
        left = [(2, 8), (6.2, 4.6), (14.8, 14.5), (14.8, 17.5), (6.2, 27.4),
                (2, 24), (8.9, 16)]
        face = [(3.9, 8.2), (6.1, 6.4), (13.5, 15.1), (13.5, 16.9), (6.1, 25.6),
                (3.9, 23.8), (10.6, 16)]
    def points(coords: list[tuple[float, float]], mirror: bool) -> list[tuple[int, int]]:
        return [(round((units - x if mirror else x) * scale), round(y * scale))
                for x, y in coords]
    for mirror in (False, True):
        draw.polygon(points(left, mirror), fill=INK)
        draw.polygon(points(face, mirror), fill=CYAN)
    return image.resize((size, size), Image.Resampling.LANCZOS)


def banner() -> bytes:
    image = Image.new("RGB", (328, 628), "#1A2029")
    draw = ImageDraw.Draw(image)
    draw.rectangle((0, 359, 327, 627), fill="#10161F")
    draw.rectangle((0, 558, 327, 627), fill="#123443")
    draw.rectangle((0, 558, 327, 560), fill=CYAN)
    icon = mark(188)
    image.paste(icon, ((328 - icon.width) // 2, 65), icon)
    draw.text((164, 319), "ArenaDesktop", fill="#EFF8FC",
              font=font("segoeuib.ttf", 42), anchor="mm")
    draw.text((164, 362), "Portable", fill="#B9CDD7", font=font("segoeui.ttf", 23), anchor="mm")
    draw.text((164, 590), "arena.ai, on your desktop", fill="#EFF8FC",
              font=font("segoeui.ttf", 20), anchor="mm")
    out = io.BytesIO()
    image.save(out, format="BMP")
    return out.getvalue()


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--check", action="store_true", help="compare the checked-in assets")
    args = parser.parse_args()
    frames = {size: png(mark(size)) for size in SIZES}
    outputs = {
        APP_ICON: ico(frames),
        ARTWORK: png(mark(ARTWORK_SIZE)),
        "assets/paf-installer-banner.bmp": banner(),
        **{path: frames[size] for path, size in OTHER_FRAMES.items()},
    }
    for name, expected in outputs.items():
        path = ROOT / name
        if args.check:
            if path.read_bytes() != expected:
                parser.exit(1, f"{name} does not match the artwork source.\n")
        else:
            path.write_bytes(expected)
    print(f"{len(outputs)} assets {'checked' if args.check else 'written'}; "
          f"{len(frames)} independent ICO frames: {', '.join(map(str, frames))}.")


if __name__ == "__main__":
    main()
