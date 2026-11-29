#!/usr/bin/env python3
"""Draws the Family Screen Warden shield and writes the Windows artwork into windows/assets/:

  app.ico              the program and installer icon (16, 20, 24, 32, 40, 48, 64, 128, 256 px)
  installer-side.bmp   the picture on the installer's first and last page (164 x 314)
  installer-small.bmp  the small picture at the top right of the installer's other pages (55 x 58)
  shield.svg           the shield itself, for reference

Needs Python 3 with Pillow (pip install pillow). Run it again only when the logo changes:
    python3 windows/tools/make-icons.py
The shield is the logo's SVG, drawn here with Pillow (the outline, the S-shaped circuit line and its two end dots).
"""
import io
import struct
from pathlib import Path
from PIL import Image, ImageDraw

BG = (0x04, 0x06, 0x0F)
GREEN = (0x34, 0xD3, 0x99)
OUT = Path(__file__).resolve().parent.parent / "assets"

SVG = """<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 120 140"><path d="M60 8 L112 26 V68 C112 100 90 122 60 132 C30 122 8 100 8 68 V26 Z" fill="none" stroke="#34d399" stroke-width="9" stroke-linejoin="round"/><path d="M82 46 H46 V68 H74 V92 H38" fill="none" stroke="#34d399" stroke-width="8" stroke-linecap="round" stroke-linejoin="round"/><circle cx="82" cy="46" r="6" fill="#04060f" stroke="#34d399" stroke-width="4"/><circle cx="38" cy="92" r="6" fill="#04060f" stroke="#34d399" stroke-width="4"/></svg>
"""


def bezier(p0, p1, p2, p3, n=40):
    pts = []
    for i in range(1, n + 1):
        t = i / n
        u = 1 - t
        pts.append((u ** 3 * p0[0] + 3 * u * u * t * p1[0] + 3 * u * t * t * p2[0] + t ** 3 * p3[0],
                    u ** 3 * p0[1] + 3 * u * u * t * p1[1] + 3 * u * t * t * p2[1] + t ** 3 * p3[1]))
    return pts


# The shield's outline in the logo's own units (a 120 x 140 box), as a closed line.
OUTLINE = [(60, 8), (112, 26), (112, 68)] + bezier((112, 68), (112, 100), (90, 122), (60, 132)) \
    + bezier((60, 132), (30, 122), (8, 100), (8, 68)) + [(8, 26), (60, 8)]
CIRCUIT = [(82, 46), (46, 46), (46, 68), (74, 68), (74, 92), (38, 92)]
DOTS = [(82, 46), (38, 92)]


def shield(height, dot_fill=BG, simple=False):
    """The shield, `height` pixels tall, on a see-through background. simple: outline only (for the tiniest sizes)."""
    ss = 8 if height < 200 else 4  # draw big, then shrink: smooth edges
    s = height * ss / 140.0
    w, h = round(120 * s), round(140 * s)
    im = Image.new("RGBA", (w, h), (0, 0, 0, 0))
    d = ImageDraw.Draw(im)

    def stroke(points, width):
        pts = [(x * s, y * s) for x, y in points]
        d.line(pts, fill=GREEN + (255,), width=max(1, round(width * s)), joint="curve")
        r = width * s / 2
        for x, y in pts:  # round joins and round ends
            d.ellipse((x - r, y - r, x + r, y + r), fill=GREEN + (255,))

    stroke(OUTLINE, 13 if simple else 9)
    if simple:
        stroke([(80, 50), (44, 50), (44, 70), (76, 70), (76, 92), (40, 92)], 13)
    else:
        stroke(CIRCUIT, 8)
        for x, y in DOTS:
            r_out, r_in = 8 * s, 4 * s
            d.ellipse((x * s - r_out, y * s - r_out, x * s + r_out, y * s + r_out), fill=GREEN + (255,))
            d.ellipse((x * s - r_in, y * s - r_in, x * s + r_in, y * s + r_in), fill=dot_fill + (255,))
    return im.resize((round(120 * height / 140), height), Image.LANCZOS)


def tile(size):
    """The app icon at one size: the shield on a rounded dark square."""
    ss = 4
    big = Image.new("RGBA", (size * ss, size * ss), (0, 0, 0, 0))
    ImageDraw.Draw(big).rounded_rectangle((0, 0, size * ss - 1, size * ss - 1), radius=round(size * ss * 0.2), fill=BG + (255,))
    im = big.resize((size, size), Image.LANCZOS)
    # The small sizes fill more of the square and drop the two dots, so the shield still reads at 16 px.
    sh = shield(max(8, round(size * (0.9 if size < 32 else 0.72))), simple=size < 32)
    im.alpha_composite(sh, ((size - sh.width) // 2, (size - sh.height) // 2))
    return im


def panel(w, h, shield_height):
    im = Image.new("RGBA", (w, h), BG + (255,))
    sh = shield(shield_height)
    im.alpha_composite(sh, ((w - sh.width) // 2, (h - sh.height) // 2))
    return im.convert("RGB")


def write_ico(path, images):
    """A standard .ico: plain bitmaps up to 128 px (what every Windows tool reads) and a PNG for 256 px."""
    blobs = []
    for im in images:
        n = im.width
        if n >= 256:
            buf = io.BytesIO()
            im.save(buf, format="PNG")
            blobs.append(buf.getvalue())
            continue
        # A 32-bit bottom-up bitmap (blue, green, red, alpha), then the 1-bit mask (all zero: the alpha does the work).
        pixels = im.transpose(Image.FLIP_TOP_BOTTOM).tobytes("raw", "BGRA")
        mask = bytes(((n + 31) // 32 * 4) * n)
        header = struct.pack("<IiiHHIIiiII", 40, n, n * 2, 1, 32, 0, len(pixels) + len(mask), 0, 0, 0, 0)
        blobs.append(header + pixels + mask)
    out = struct.pack("<HHH", 0, 1, len(images))
    offset = 6 + 16 * len(images)
    for im, blob in zip(images, blobs):
        n = im.width
        out += struct.pack("<BBBBHHII", n % 256, n % 256, 0, 0, 1, 32, len(blob), offset)
        offset += len(blob)
    path.write_bytes(out + b"".join(blobs))


def main():
    OUT.mkdir(parents=True, exist_ok=True)
    sizes = [16, 20, 24, 32, 40, 48, 64, 128, 256]
    images = [tile(n) for n in sizes]
    # Every size is drawn on its own (not shrunk from the biggest), so the small ones stay sharp.
    write_ico(OUT / "app.ico", images)
    panel(164, 314, 150).save(OUT / "installer-side.bmp")
    panel(55, 58, 44).save(OUT / "installer-small.bmp")
    (OUT / "shield.svg").write_text(SVG, encoding="utf-8")
    print("Wrote", ", ".join(p.name for p in sorted(OUT.iterdir())))


if __name__ == "__main__":
    main()
