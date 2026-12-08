"""Draws assets/deckpad.ico: a little deck with 6 coloured keys and a knob."""
import sys
from PIL import Image, ImageDraw

out = sys.argv[1]
S = 1024
img = Image.new("RGBA", (S, S), (0, 0, 0, 0))
d = ImageDraw.Draw(img)
d.rounded_rectangle([40, 150, S - 40, S - 150], radius=150, fill=(30, 32, 38, 255), outline=(90, 96, 110, 255), width=24)
colors = [(21, 101, 192), (239, 108, 0), (46, 125, 50), (106, 27, 154), (198, 40, 40), (0, 131, 143)]
key, gap, x0, y0 = 140, 36, 120, 354
for i, c in enumerate(colors):
    r, col = divmod(i, 3)
    x, y = x0 + col * (key + gap), y0 + r * (key + gap)
    d.rounded_rectangle([x, y, x + key, y + key], radius=34, fill=c + (255,))
cx, cy, kr = 790, S // 2, 112
d.ellipse([cx - kr, cy - kr, cx + kr, cy + kr], fill=(70, 74, 84, 255), outline=(150, 156, 170, 255), width=20)
d.rounded_rectangle([cx - 14, cy - kr + 26, cx + 14, cy - 20], radius=14, fill=(235, 235, 240, 255))
sizes = [16, 20, 24, 32, 40, 48, 64, 128, 256]
img.save(out, format="ICO", sizes=[(s, s) for s in sizes])
img.resize((256, 256), Image.LANCZOS).save(out.replace(".ico", "-preview.png"))
print("wrote", out)
