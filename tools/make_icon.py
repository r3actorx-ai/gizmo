"""Draws Gizmo's icon: a volume knob whose dial and pointer form a G. Run from the project folder."""
from PIL import Image, ImageDraw, ImageChops
import math
S = 2048
def mix(a, b, t): return tuple(int(a[i] + (b[i] - a[i]) * t) for i in range(3))
def make(small):
    grad = Image.new('RGB', (256, 256)); px = grad.load()
    for y in range(256):
        for x in range(256): px[x, y] = mix((255, 205, 84), (255, 122, 92), min(1, (x * .35 + y * .9) / 300))
    im = Image.new('RGBA', (S, S), (0, 0, 0, 0))
    tile = Image.new('L', (S, S), 0); ImageDraw.Draw(tile).rounded_rectangle((40, 40, S - 40, S - 40), radius=470, fill=255)
    im.paste(grad.resize((S, S), Image.BICUBIC).convert('RGBA'), (0, 0), tile)
    c, R, w = S / 2, (680 if small else 620), (310 if small else 250)
    g = Image.new('L', (S, S), 0); d = ImageDraw.Draw(g)
    d.arc((c - R, c - R, c + R, c + R), 0, 318, fill=255, width=w)
    r, e = R - w / 2, math.radians(318)
    d.ellipse((c + r * math.cos(e) - w / 2, c + r * math.sin(e) - w / 2, c + r * math.cos(e) + w / 2, c + r * math.sin(e) + w / 2), fill=255)
    x0 = c + 40
    d.ellipse((x0 - w / 2, c - w / 2, x0 + w / 2, c + w / 2), fill=255)
    d.rectangle((x0, c - w / 2, c + R, c + w / 2), fill=255)
    dial = Image.new('L', (S, S), 0); ImageDraw.Draw(dial).ellipse((c - R, c - R, c + R, c + R), fill=255)
    im.paste((12, 42, 47, 255), (0, 0), ImageChops.multiply(g, dial))
    if not small:
        k = w * .24; ImageDraw.Draw(im).ellipse((x0 - k, c - k, x0 + k, c + k), fill=(255, 214, 110, 255))
    return im
big, small = make(False), make(True)
sizes = [16, 20, 24, 32, 40, 48, 64, 128, 256]
ims = [(small if s <= 32 else big).resize((s, s), Image.LANCZOS) for s in sizes]
ims[-1].save('src/Gizmo/Assets/gizmo.ico', format='ICO', append_images=ims[:-1], sizes=[(s, s) for s in sizes])
big.resize((512, 512), Image.LANCZOS).save('src/Gizmo/Assets/gizmo.png')
