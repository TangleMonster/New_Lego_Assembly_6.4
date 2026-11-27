"""A (zero-training): use the existing ArUco board primitives to RECTIFY each full-res
4096^2 metacam into a crisp TOP-DOWN view of the baseplate. Removes the oblique
perspective, so (1) the physical build becomes angle-matched to a top-down virtual
render, and (2) the stud grid becomes analyzable by classical CV. Reuses
cropper.detect_corner_markers + _board_homography (no perspective smear beyond the
board plane)."""
import os
import numpy as np
import cv2
from PIL import Image

import cropper

SRC = r"D:/CHEN ZIANG/Study/VU/Final Thesis/Ziang Chen/verify_test_imgs"
OUT = "_artifacts/rect"
os.makedirs(OUT, exist_ok=True)
IMGS = ["1781534136", "1781534659", "1781534720", "1781534758", "1781534811", "1781534888"]
RECT_LONG = 2600  # rectified board long edge px (high-res for the VLM)

xs = [x for q in cropper.BOARD_LAYOUT.values() for x, _ in q]
ys = [y for q in cropper.BOARD_LAYOUT.values() for _, y in q]
bw, bh = max(xs) - min(xs), max(ys) - min(ys)
scale = RECT_LONG / max(bw, bh)
W2, H2 = int(round(bw * scale)), int(round(bh * scale))
S = np.array([[scale, 0, -min(xs) * scale],
              [0, scale, -min(ys) * scale],
              [0, 0, 1]], dtype=np.float64)

for ts in IMGS:
    rgb = cropper._decode(open(f"{SRC}/{ts}_metacam.jpg", "rb").read())
    found = cropper.detect_corner_markers(rgb)
    if len(found) < 2:
        print(f"{ts}: only {len(found)} markers — cannot rectify"); continue
    side = cropper._marker_side_px(found)
    res = cropper._board_homography(cv2, found, side)
    if res is None:
        print(f"{ts}: homography failed"); continue
    Hm, err, inliers = res
    M = S @ np.linalg.inv(Hm)
    rect = cv2.warpPerspective(rgb, M, (W2, H2))
    Image.fromarray(rect).save(f"{OUT}/{ts}_rect.jpg", quality=92)
    print(f"{ts}: markers={sorted(found)} inliers={inliers} reproj_err={err:.1f}px -> {W2}x{H2}")
print("rectified ->", OUT)
