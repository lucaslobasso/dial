# Draws src/dial.ico: a knob (ring + pointer) in the Windows accent-ish blue. python docs/icon.py
import os
from PIL import Image, ImageDraw

def frame(size):
    s = size * 4  # supersample
    im = Image.new("RGBA", (s, s), (0, 0, 0, 0))
    d = ImageDraw.Draw(im)
    pad = s * 0.06
    d.ellipse([pad, pad, s - pad, s - pad], fill=(32, 32, 32, 255), outline=(96, 205, 255, 255), width=max(4, int(s * 0.09)))
    # pointer from centre towards 1 o'clock
    c = s / 2
    w = max(4, int(s * 0.1))
    d.line([c, c, c + s * 0.18, c - s * 0.26], fill=(96, 205, 255, 255), width=w)
    d.ellipse([c - w * 0.6, c - w * 0.6, c + w * 0.6, c + w * 0.6], fill=(96, 205, 255, 255))
    return im.resize((size, size), Image.LANCZOS)

out = os.path.join(os.path.dirname(__file__), "..", "src", "dial.ico")
big = frame(256)
big.save(out, sizes=[(16, 16), (20, 20), (24, 24), (32, 32), (40, 40), (48, 48), (64, 64), (256, 256)])
print("wrote", os.path.abspath(out))
