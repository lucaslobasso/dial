"""Regenerate src/dial.ico (badge: dark disc + white ring/tick glyph). Usage: python tools/make-icons.py [out.ico]
Glyph = navbar logo of the settings page: ring + short vertical tick (knob marker). Per-size stroke tuning below;
the runtime tray glyph (src/TrayIcon.cs) uses the same proportions. Needs Pillow."""
import sys, os
from PIL import Image, ImageDraw

SIZES = [16, 20, 24, 32, 40, 48, 64, 256]
SS = 8
# size: (glyph diameter D, ring stroke, tick width, tick top offset from glyph top, tick length), all in output px
TUNED = {
    16: (12, 1.5, 2, 2.0, 3.5),
    20: (14, 1.5, 2, 2.25, 4),
    24: (16, 2, 2, 2.5, 4.5),
}


def glyph_params(s):
    if s in TUNED:
        return TUNED[s]
    d = s * 0.64
    return (d, d * 0.0875, d * 0.0875, d * 0.125, d * 0.275)  # navbar proportions


def badge(s, edge=True):
    k = SS
    im = Image.new("RGBA", (s * k, s * k), (0, 0, 0, 0))
    dr = ImageDraw.Draw(im)
    rim = edge and s >= 32
    dr.ellipse([0, 0, s * k - 1, s * k - 1], fill=(0x3A, 0x3A, 0x3A, 255) if rim else (0x1F, 0x1F, 0x1F, 255))
    if rim:
        e = k  # 1px edge
        dr.ellipse([e, e, s * k - 1 - e, s * k - 1 - e], fill=(0x1F, 0x1F, 0x1F, 255))
    d, rw, tw, top, ln = glyph_params(s)
    c = s / 2.0
    x0 = y0 = c - d / 2
    dr.ellipse([x0 * k, y0 * k, (x0 + d) * k - 1, (y0 + d) * k - 1], outline=(255, 255, 255, 255), width=round(rw * k))
    rad = tw / 2
    dr.rounded_rectangle([(c - rad) * k, (y0 + top) * k, (c + rad) * k - 1, (y0 + top + ln) * k - 1],
                         radius=rad * k, fill=(255, 255, 255, 255))
    return im.resize((s, s), Image.LANCZOS)


def main():
    out = sys.argv[1] if len(sys.argv) > 1 else os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "src", "dial.ico")
    imgs = [badge(s) for s in SIZES]
    imgs[-1].save(out, format="ICO", sizes=[(s, s) for s in SIZES], append_images=imgs[:-1])
    print("wrote", os.path.abspath(out))


if __name__ == "__main__":
    main()
