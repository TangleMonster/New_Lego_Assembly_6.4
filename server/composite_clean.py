"""Draw the floating ID numbers onto the clean Unity renders at the projected
screen coords (proj.txt), producing stepN_labeled.png = a crisp top-down virtual
target with IDs, to pair with the physical crop."""
import os
from PIL import Image, ImageDraw, ImageFont

CLEAN = "_artifacts/clean"
proj = {}
cur = None
for line in open(os.path.join(CLEAN, "proj.txt")):
    p = line.split()
    if not p: continue
    if p[0] == "S":
        cur = p[1]; proj[cur] = {"ids": {}}
    elif p[0] == "ID":
        proj[cur]["ids"][p[1]] = (int(p[2]), int(p[3]))

try:
    font = ImageFont.truetype("arialbd.ttf", 70)
except Exception:
    font = ImageFont.load_default()

for step, d in proj.items():
    im = Image.open(os.path.join(CLEAN, f"step{step}.png")).convert("RGB")
    dr = ImageDraw.Draw(im)
    for idn, (x, y) in d["ids"].items():
        # white number with a thick black outline, like the in-app label
        for dx in range(-4, 5, 2):
            for dy in range(-4, 5, 2):
                dr.text((x + dx, y + dy), idn, font=font, fill=(0, 0, 0), anchor="mm")
        dr.text((x, y), idn, font=font, fill=(255, 255, 255), anchor="mm")
    im.save(os.path.join(CLEAN, f"step{step}_labeled.png"), quality=95)
    print("labeled step", step, d["ids"])
