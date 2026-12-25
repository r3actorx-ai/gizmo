"""Pictures for the setup window: make_setup_art.py <gizmo.png> <output folder>"""
import sys
from PIL import Image, ImageDraw
icon = Image.open(sys.argv[1]).convert('RGBA'); out = sys.argv[2]
W, H = 492, 942
side = Image.new('RGBA', (W, H), (15, 43, 48, 255)); d = ImageDraw.Draw(side)
i = icon.resize((250, 250), Image.LANCZOS); side.paste(i, ((W - 250) // 2, 190), i)
for n, (colour, lit) in enumerate(zip(((255, 131, 112), (255, 194, 75), (108, 201, 242)), (7, 11, 5))):  # voice, music, you hear
    x = 126 + n * 90
    for k in range(13):
        y = 860 - k * 25
        d.rounded_rectangle((x, y - 15, x + 60, y), 5, fill=colour + (255,) if k < lit else (10, 31, 35, 255))
side.save(out + '/side.png'); icon.resize((176, 176), Image.LANCZOS).save(out + '/small.png')
