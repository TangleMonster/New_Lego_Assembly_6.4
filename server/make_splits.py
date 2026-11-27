"""Split each metacam crop into a VIRTUAL (left) and PHYSICAL (right) zoomed image.
Virtual (gizmo + floating IDs) is consistently on the left/center-left; physical on the
right. Simple overlapping halves + upscale — reliable enough to measure the two-image lift."""
import os
from PIL import Image

SRC = r"D:/CHEN ZIANG/Study/VU/Final Thesis/Ziang Chen/verify_test_imgs/crops"
OUT = "_artifacts/splits"
os.makedirs(OUT, exist_ok=True)
IMGS = ["1781534136", "1781534659", "1781534720", "1781534758", "1781534811", "1781534888"]

# (left_x0,left_x1, right_x0,right_x1, y0,y1) as fractions, hand-tuned per image from
# the viewed crops so each half tightly frames one car.
BOX = {
    "1781534136": (0.22, 0.62, 0.55, 0.95, 0.10, 0.80),
    "1781534659": (0.20, 0.58, 0.50, 0.92, 0.05, 0.70),
    "1781534720": (0.22, 0.60, 0.58, 0.98, 0.10, 0.75),
    "1781534758": (0.18, 0.55, 0.50, 0.92, 0.20, 0.85),
    "1781534811": (0.20, 0.58, 0.55, 0.95, 0.05, 0.70),
    "1781534888": (0.25, 0.62, 0.55, 0.95, 0.05, 0.75),
}

for ts in IMGS:
    im = Image.open(os.path.join(SRC, f"{ts}_metacam_crop.jpg")).convert("RGB")
    W, H = im.size
    lx0, lx1, rx0, rx1, y0, y1 = BOX[ts]
    Y0, Y1 = int(H * y0), int(H * y1)
    v = im.crop((int(W * lx0), Y0, int(W * lx1), Y1))
    p = im.crop((int(W * rx0), Y0, int(W * rx1), Y1))
    up = 3
    v = v.resize((v.width * up, v.height * up), Image.LANCZOS)
    p = p.resize((p.width * up, p.height * up), Image.LANCZOS)
    v.save(os.path.join(OUT, f"{ts}_virtual.jpg"), quality=92)
    p.save(os.path.join(OUT, f"{ts}_physical.jpg"), quality=92)
    print(ts, "virtual", v.size, "physical", p.size)
print("done ->", OUT)
