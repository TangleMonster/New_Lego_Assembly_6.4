"""
Screenshot cropping — narrow the composited capture down to just the LEGO build
region before it is sent to the VLM, so the API's downscale spends resolution on
the models instead of the cluttered desk.

Four independent methods, selectable via crop_to_subject(method=...):

  • "fixed"      — Method 4. Crop to the in-headset viewfinder's KNOWN rectangle.
                   The ScreenshotViewfinder frame is locked to the capture (left)
                   eye, so it always lands at the same place in the metacam frame —
                   so we crop to that one calibrated fraction-rect (the user aimed
                   the build inside it) and optionally tighten to the white paper
                   within. Deterministic + user-aimed: no auto-detection to miss.

  • "heuristic"  — Method 1, WORKING. Pure-CV: find the gray baseplate, then the
                   colored/dark brick blobs on it (excluding the loose-parts pile
                   by hue). Needs no markers. Tuned for "build on a gray baseplate,
                   loose parts are a non-model color (e.g. lime green)".

  • "aruco"      — Method 2, WORKING. Four DICT_4X4_50 markers are PRINTED into the
                   corners of a white A4 sheet the build sits on. Detection unions an
                   accurate + a permissive detector profile across a scale ladder for
                   max recall. From ANY ≥2 visible markers a homography fitted against
                   the measured BOARD_LAYOUT projects the full board into the capture
                   (oblique angles and hands routinely hide the rest) and tightens to
                   the build; from a SINGLE marker it crops to the bright A4 SHEET the
                   marker sits on (UI-panel-safe, unlike the "paper" method). Re-calibrate
                   the layout with `python cropper.py aruco-calibrate` if markers move.

  • "paper"      — Method 3. The build sits on a sheet of white paper laid on the
                   baseplate; crop to that paper. Pure-CV: find the gray baseplate,
                   then the bright low-saturation paper blob inside it, fill the
                   bricks sitting on it back into the region, and crop to its bbox.
                   No markers, no loose-parts-hue assumption — robust as long as the
                   build sits on (lighter-than-baseplate) paper.

Every method degrades safely: if it cannot find the subject it returns None and
crop_to_subject() falls back (aruco → heuristic → full image), so the worst case
is exactly today's behavior (send the whole frame).

Method 1 deps: numpy, scipy, Pillow (all installed).
Method 2 deps: opencv-contrib-python (cv2.aruco) — imported lazily; absent → None.
"""

from __future__ import annotations

import io
import os
from typing import Optional

import numpy as np
from PIL import Image, ImageOps
from scipy import ndimage

# ─────────────────────── shared image helpers ───────────────────────

JPEG_QUALITY = 92


def _decode(img_bytes: bytes) -> np.ndarray:
    """JPEG/PNG bytes → HxWx3 uint8 RGB array. EXIF orientation is applied so
    phone-camera test photos come out upright (metacam bytes carry none → no-op)."""
    return np.asarray(ImageOps.exif_transpose(Image.open(io.BytesIO(img_bytes))).convert("RGB"))


def _encode(rgb: np.ndarray) -> bytes:
    buf = io.BytesIO()
    Image.fromarray(rgb).save(buf, format="JPEG", quality=JPEG_QUALITY)
    return buf.getvalue()


def _rgb_to_hsv(f: np.ndarray):
    """Vectorized RGB→HSV on a float[0..1] HxWx3 array. Returns (h,s,v) in [0,1]."""
    r, g, b = f[..., 0], f[..., 1], f[..., 2]
    mx = f.max(2)
    mn = f.min(2)
    d = mx - mn
    safe = np.where(d == 0, 1.0, d)
    rc = (mx - r) / safe
    gc = (mx - g) / safe
    bc = (mx - b) / safe
    h = np.zeros_like(mx)
    m = d > 1e-6
    h = np.where((mx == r) & m, (bc - gc), h)
    h = np.where((mx == g) & m, (2.0 + rc - bc), h)
    h = np.where((mx == b) & m, (4.0 + gc - rc), h)
    h = (h / 6.0) % 1.0
    s = np.where(mx > 1e-6, d / np.maximum(mx, 1e-6), 0.0)
    return h, s, mx


def _downscaled(rgb: np.ndarray, work: int):
    """Return (small_rgb, scale) where small's long edge ≈ work."""
    H, W = rgb.shape[:2]
    scale = max(H, W) / work
    if scale <= 1:
        return rgb, 1.0
    small = np.asarray(Image.fromarray(rgb).resize(
        (max(1, int(W / scale)), max(1, int(H / scale))), Image.BILINEAR))
    return small, scale


def _pad_and_crop(rgb: np.ndarray, bbox, pad: float):
    H, W = rgb.shape[:2]
    x0, y0, x1, y1 = bbox
    bw, bh = x1 - x0, y1 - y0
    px, py = int(bw * pad), int(bh * pad)
    x0 = max(0, x0 - px); y0 = max(0, y0 - py)
    x1 = min(W, x1 + px); y1 = min(H, y1 + py)
    return rgb[y0:y1, x0:x1], (x0, y0, x1, y1)


def _valid_box(bbox, H, W, min_frac, max_frac, min_ar=0.15, max_ar=7.0) -> bool:
    x0, y0, x1, y1 = bbox
    bw, bh = x1 - x0, y1 - y0
    if bw <= 0 or bh <= 0:
        return False
    frac = (bw * bh) / float(H * W)
    if frac < min_frac or frac > max_frac:
        return False
    ar = bw / bh
    return min_ar <= ar <= max_ar


# ═══════════════════════ Method 1 — heuristic (WORKING) ═══════════════════════

# Tunables (validated on the cleaned-desk metacam captures). Operate on the
# downscaled `WORK`-px image, then scale boxes back to full resolution.
WORK = 1024

# Baseplate = the large mid-gray, low-saturation region the build sits on.
# V floor is kept low and S ceiling generous so DIMMER captures still register the
# gray plate. History: 0.28/0.22 dropped a dark frame to ~1% plate pixels → full;
# 0.18/0.30 still left a shadowed-and-paper-split plate at 4.3% (just under the 5%
# largest-component floor) → full again. 0.14/0.34 lifts it to ~40%. Paper/heuristic
# both gate on this mask, so a miss here makes EVERY method fall back to full.
BP_V_LO, BP_V_HI, BP_S_MAX = 0.14, 0.82, 0.34

# Loose-parts pile is excluded by hue: skip this hue band when picking model
# "anchor" colors. Lime/green ≈ [0.20, 0.50] in normalized hue.  CALIBRATE if the
# user's loose parts are a different color than the models.
PILE_HUE_LO, PILE_HUE_HI = 0.20, 0.50

# Model "anchor" = saturated, non-pile-hue pixels (blue/yellow/orange/red bricks).
ANCHOR_S_MIN, ANCHOR_V_MIN = 0.42, 0.30
# Dark bricks (black physical body) — only kept when CONNECTED to an anchor, so a
# pile's dark wheels (whose only colored neighbor is the excluded green) drop out.
DARK_V_MAX = 0.16

MIN_BLOB_FRAC = 0.0008      # ignore specks (fraction of the work image)
HEUR_PAD = 0.10
MODEL_FRAC_MIN, MODEL_FRAC_MAX = 0.03, 0.65   # accept a model crop in this range
BP_FRAC_MAX = 0.90          # accept a baseplate fallback crop up to this size


def _baseplate_mask(small: np.ndarray):
    f = small.astype(np.float32) / 255.0
    _, s, v = _rgb_to_hsv(f)
    m = (v > BP_V_LO) & (v < BP_V_HI) & (s < BP_S_MAX)
    m = ndimage.binary_opening(m, iterations=2)
    m = ndimage.binary_closing(m, iterations=6)
    m = ndimage.binary_fill_holes(m)
    lbl, n = ndimage.label(m)
    if n == 0:
        return None
    sizes = ndimage.sum(np.ones_like(lbl), lbl, index=range(1, n + 1))
    big = int(np.argmax(sizes)) + 1
    if sizes[big - 1] / m.size < 0.05:
        return None
    return lbl == big


def _bbox_of(mask, scale):
    ys, xs = np.where(mask)
    if xs.size == 0:
        return None
    return (int(xs.min() * scale), int(ys.min() * scale),
            int(xs.max() * scale), int(ys.max() * scale))


def crop_by_heuristic(img_bytes: bytes) -> Optional[tuple[bytes, dict]]:
    """Method 1. Returns (cropped_jpeg, meta) or None if no subject was found."""
    rgb = _decode(img_bytes)
    H, W = rgb.shape[:2]
    small, scale = _downscaled(rgb, WORK)

    bp = _baseplate_mask(small)
    if bp is None:
        return None  # no baseplate → let caller fall back to full image

    f = small.astype(np.float32) / 255.0
    h, s, v = _rgb_to_hsv(f)
    bpd = ndimage.binary_dilation(bp, iterations=3)   # include pieces on the rim

    pile = (h > PILE_HUE_LO) & (h < PILE_HUE_HI)
    anchors = (s > ANCHOR_S_MIN) & (v > ANCHOR_V_MIN) & (~pile) & bpd
    anchors = ndimage.binary_opening(anchors, iterations=1)
    dark = (v < DARK_V_MAX) & bpd

    # Keep dark regions ONLY if connected to a colored anchor (drops the pile's
    # dark wheels, whose only colored neighbor is the excluded green).
    combined = anchors | dark
    combined = ndimage.binary_dilation(combined, iterations=3)
    lbl, n = ndimage.label(combined)
    if n:
        anchor_labels = set(np.unique(lbl[anchors])) - {0}
        sizes = ndimage.sum(np.ones_like(lbl), lbl, index=range(1, n + 1))
        keep_labels = [i for i in anchor_labels
                       if sizes[i - 1] / combined.size >= MIN_BLOB_FRAC]
        subject = np.isin(lbl, keep_labels) if keep_labels else None
    else:
        subject = None

    if subject is not None and subject.any():
        box = _bbox_of(subject, scale)
        if box and _valid_box(box, H, W, MODEL_FRAC_MIN, MODEL_FRAC_MAX):
            crop, used = _pad_and_crop(rgb, box, HEUR_PAD)
            return _encode(crop), {"method": "heuristic", "stage": "models",
                                   "box": used,
                                   "frac": round((used[2]-used[0])*(used[3]-used[1])/(H*W), 3)}

    # Fallback within Method 1: crop to the whole baseplate (still drops the
    # off-board monitor / UI / controller / hand).
    box = _bbox_of(bp, scale)
    if box and _valid_box(box, H, W, 0.05, BP_FRAC_MAX):
        crop, used = _pad_and_crop(rgb, box, 0.03)
        return _encode(crop), {"method": "heuristic", "stage": "baseplate",
                               "box": used,
                               "frac": round((used[2]-used[0])*(used[3]-used[1])/(H*W), 3)}
    return None


# ═══════════════════════ Method 3 — white paper ═══════════════════════
#
# The physical build is assembled on a sheet of white/cream paper laid on the gray
# baseplate. The paper is a large, BRIGHT, LOW-SATURATION rectangle — distinctly
# lighter than the mid-gray plate around it. We crop to that sheet so the VLM's
# downscale spends its pixels on the build + its immediate working area, not the
# whole baseplate or the cluttered desk.
#
# Robustness: bright monitors / UI panels elsewhere in the frame are ALSO white,
# so we only look for paper INSIDE the baseplate region (paper lies on the plate;
# monitors do not). That restriction is what keeps this method from locking onto
# an off-board screen.

# Paper = clearly BRIGHTER than the plate. On real metacam captures the sheet runs
# V≈0.75 vs ~0.23 for the gray plate and ~0.36 for a (cream, dog-pattern) phone
# case beside the board — so a high V floor is the load-bearing discriminator. S is
# kept generous because room lighting tints the "white" sheet warm (S≈0.28); too
# tight an S ceiling (0.22) drops the whole sheet. CALIBRATE PAPER_V_MIN down for a
# dim capture, or up if the baseplate itself is light-colored.
PAPER_V_MIN, PAPER_S_MAX = 0.62, 0.40
PAPER_MIN_FRAC = 0.02       # paper must be at least this fraction of the baseplate
PAPER_PAD = 0.05
PAPER_FRAC_MIN, PAPER_FRAC_MAX = 0.02, 0.85   # accept a paper crop in this range


def crop_by_paper(img_bytes: bytes) -> Optional[tuple[bytes, dict]]:
    """Method 3. Crop to the white paper the build sits on. None → fall back."""
    rgb = _decode(img_bytes)
    H, W = rgb.shape[:2]
    small, scale = _downscaled(rgb, WORK)

    bp = _baseplate_mask(small)
    if bp is None:
        return None  # no baseplate → can't localize the paper safely

    # Search for paper only on/just-around the plate (dilate to catch the rim).
    region = ndimage.binary_dilation(bp, iterations=3)

    f = small.astype(np.float32) / 255.0
    _, s, v = _rgb_to_hsv(f)
    paper = (v > PAPER_V_MIN) & (s < PAPER_S_MAX) & region
    paper = ndimage.binary_opening(paper, iterations=2)   # drop bright specks
    paper = ndimage.binary_closing(paper, iterations=6)   # bridge brick-split sheet

    lbl, n = ndimage.label(paper)
    if n == 0:
        return None
    sizes = ndimage.sum(np.ones_like(lbl), lbl, index=range(1, n + 1))
    big = int(np.argmax(sizes)) + 1
    if sizes[big - 1] / max(1, bp.sum()) < PAPER_MIN_FRAC:
        return None
    sheet = lbl == big

    # The build's bricks sit ON the paper and punch holes in the mask — fill them
    # so the bbox spans the whole sheet (and thus the whole build) rather than a
    # bright margin beside the model.
    sheet = ndimage.binary_fill_holes(sheet)

    box = _bbox_of(sheet, scale)
    if box and _valid_box(box, H, W, PAPER_FRAC_MIN, PAPER_FRAC_MAX):
        crop, used = _pad_and_crop(rgb, box, PAPER_PAD)
        return _encode(crop), {"method": "paper", "stage": "sheet", "box": used,
                               "frac": round((used[2]-used[0])*(used[3]-used[1])/(H*W), 3)}
    return None


# ═══════════════════════ Method 2 — ArUco (4 corner markers) ═══════════════════════
#
# Four DICT_4X4_50 markers are BUILT FROM LEGO 1×1 tiles into the baseplate
# corners (6×6 tiles per marker inside a 1-tile white quiet ring). Detection
# yields their corner pixels; a homography fitted against the MEASURED board
# layout projects the whole board region into the capture even when only two
# markers are visible (grazing view angles and hands hide the rest), and that
# region is cropped AXIS-ALIGNED — no perspective warp, so the 3-D bricks are
# not smeared for the VLM.
#
# detect_corner_markers() is the reusable tracking primitive (id → 4 corner px);
# the Unity model-sync feature will consume the same function.

ARUCO_DICT_NAME = "DICT_4X4_50"
CORNER_IDS = {            # marker id -> logical board corner
    0: "TL",
    1: "TR",
    2: "BL",              # ids 2/3 swapped vs the original plan to match the
    3: "BR",              # as-built board: 2 sits bottom-left, 3 bottom-right
}

# Marker geometry in BOARD UNITS (1 unit = marker 0's side ≈ 48 mm;
# origin = marker 0's first detected corner), 4 corners per id in detection
# order. Re-calibrated 2026-07-05 from the actual print ArUco_A4_4corners.pdf
# (rasterized at 300 DPI, DICT_4X4_50) — an exact, axis-aligned grid. Units are
# ratios, so paper/print scaling doesn't matter. MUST stay in sync with Unity's
# k_boardLayoutUnits (ArUcoTrackingAppCoordinator). If the markers are ever
# rebuilt or moved, re-run
#   python cropper.py aruco-calibrate <photos-seeing-all-4-markers...>
# and paste the block it prints. (The prior 2026-06-13 photo calibration was
# ~2x off in spacing + tilted, which twisted the Unity fused board pose.)
BOARD_LAYOUT = {
    0: ((0.000, 0.000), (1.000, 0.000), (1.000, 1.000), (0.000, 1.000)),
    1: ((2.958, 0.000), (3.959, 0.000), (3.959, 1.000), (2.958, 1.000)),
    2: ((0.000, 4.772), (1.000, 4.772), (1.000, 5.772), (0.000, 5.772)),
    3: ((2.959, 4.772), (3.959, 4.772), (3.959, 5.772), (2.959, 5.772)),
}
BOARD_MARGIN = 0.30       # board-units added around the marker hull before cropping
ARUCO_PAD = 0.04          # fractional pad on the final pixel bbox
DETECT_WORK = 1600        # long-edge px for the fast detection pass
MAX_REPROJ_FRAC = 0.08    # reject a homography whose mean error exceeds this × marker side

# In-board tightening (stage "build"): rectify the board top-down, find everything
# that is NOT the bare gray plate (geometrically excluding the four marker zones),
# crop to the union of those blobs. The whole-board crop leaves the build a small
# fraction of the frame, which wastes the VLM's ~1568px downscale; this stage is
# what makes the pieces large enough to verify. Toggle: CROP_ARUCO_TIGHT env
# (read LIVE via _crop_env, default on); on a miss the full-board crop is kept.
TIGHT_WORK = 600          # rectified board long-edge px (detection resolution)
TIGHT_BLUR_U = 0.15       # gaussian sigma (board units) — wipes stud/shadow texture
TIGHT_BG_U = 2.0          # local background sigma (board units) — absorbs lighting gradients
TIGHT_V_DIFF = 0.20       # build = |V−local plate background| above this …
TIGHT_S_DIFF = 0.16       #         … or S above the plate median's by this
TIGHT_MIN_BLOB = 0.05     # drop blobs under this many board-units² (specks, single studs)
TIGHT_MAX_FRAC = 0.80     # kept build covering more of the board than this → keep board crop
TIGHT_PAD_UNITS = 0.35    # board-units of pad around the kept-build bbox
TIGHT_MARKER_CLEAR = 0.30 # board-units cleared around each marker (quiet ring + slop)

# Build vs loose-parts separation (board units). The builds we want are the big
# connected masses; loose parts/wheels/minifigs parked on the plate are small and
# scattered. Rather than a hand-placed fence (which clips builds set down outside
# it), we PROXIMITY-CLUSTER the blobs — fragments of one dark car that the plate
# splits re-merge, two cars near each other merge, but a loose part >CLUSTER_GAP
# away stays its own cluster — then keep the dominant cluster plus any comparably
# large one (a second car), dropping the small ones. Measured car≈2–8.6 u² vs
# loose≤~1.8 u², so 0.45×largest cleanly splits them while never clipping a build.
CLUSTER_GAP = 0.6         # board-units: blobs closer than this merge into one build
CLUSTER_MIN = 0.5         # a kept cluster must be ≥ this many board-units² (real build)
CLUSTER_KEEP_FRAC = 0.45  # …and ≥ this fraction of the largest cluster (drops loose parts)

# Optional HARD work-zone fence (board units), OFF by default — clustering already
# excludes off-build junk without clipping. Set CROP_ARUCO_ZONE="x0,y0,x1,y1" to
# force a fixed search rectangle (e.g. if loose parts ever sit RIGHT NEXT TO a build,
# within CLUSTER_GAP). "off"/unset = no fence.
ZONE_SLACK = 0.15         # board-units the crop may extend past a hard zone (pad clamp)


# Two detector profiles, UNIONED across a scale ladder in detect_corner_markers:
#   "accurate"   — APRILTAG corner refinement + tight ignored-margin/error-correction,
#                  tuned for the crisp cells of the PRINTED A4 corner markers (best
#                  sub-pixel corners for the homography).
#   "permissive" — looser error-correction + wider ignored-margin, which recovers
#                  faint / shadowed / grazing markers the accurate profile drops
#                  (e.g. the bottom-left marker sitting in the desk's shadow).
# History: the markers were once BUILT FROM LEGO 1×1 tiles, whose cell seams needed a
# large ignored-margin and high error-correction; they are now printed on an A4 sheet
# (cleaner cells), so the accurate profile leads and the permissive one fills misses.
def _detector_params(aruco, profile: str):
    p = (aruco.DetectorParameters() if hasattr(aruco, "DetectorParameters")
         else aruco.DetectorParameters_create())
    if profile == "accurate":
        p.perspectiveRemoveIgnoredMarginPerCell = 0.13
        p.errorCorrectionRate = 0.6
        p.cornerRefinementMethod = aruco.CORNER_REFINE_APRILTAG
    else:  # permissive — recover faint/oblique markers (keeps the old tile settings)
        p.perspectiveRemoveIgnoredMarginPerCell = 0.23
        p.errorCorrectionRate = 0.8
        p.cornerRefinementMethod = aruco.CORNER_REFINE_SUBPIX
    # Markers span ~60 px (far/oblique) to ~220 px (close), so scan a wide adaptive-
    # threshold window range and admit smallish quads.
    p.adaptiveThreshWinSizeMin = 5
    p.adaptiveThreshWinSizeMax = 45
    p.adaptiveThreshWinSizeStep = 8
    p.minMarkerPerimeterRate = 0.02
    return p


def _make_detect(cv2, profile: str):
    """detectMarkers(gray)->(corners,ids,rejected) callable for a profile. OpenCV ≥4.7
    uses ArucoDetector; older uses the free detectMarkers(...) — both are supported."""
    aruco = cv2.aruco
    ar_dict = aruco.getPredefinedDictionary(getattr(aruco, ARUCO_DICT_NAME))
    params = _detector_params(aruco, profile)
    if hasattr(aruco, "ArucoDetector"):
        return aruco.ArucoDetector(ar_dict, params).detectMarkers
    return lambda gray: aruco.detectMarkers(gray, ar_dict, parameters=params)


def _load_aruco():
    """Return (cv2, detect) with the ACCURATE detector, or None if opencv-contrib
    (cv2.aruco) is absent. detect_corner_markers additionally unions in a permissive
    profile; callers that only need cv2 (crop_by_aruco / calibrate) ignore detect."""
    try:
        import cv2  # noqa
    except ImportError:
        return None
    if not hasattr(cv2, "aruco"):
        return None
    if getattr(cv2.aruco, ARUCO_DICT_NAME, None) is None:
        return None
    return cv2, _make_detect(cv2, "accurate")


def _detect_known(detect, gray) -> dict[int, np.ndarray]:
    corners, ids, _ = detect(gray)
    out = {}
    if ids is not None:
        for c, i in zip(corners, ids.flatten()):
            if int(i) in CORNER_IDS:
                out[int(i)] = c.reshape(4, 2).astype(np.float32)
    return out


# Detection scale ladder (downscale factors on the full frame): a marker too large OR
# too small for the adaptive-threshold window at one scale often reads at another. On
# the 2160² captures 1.35 + 2.0 recover EVERY marker that a native full-res (1.0) pass
# does — the accurate/permissive union across just these two scales loses no recall
# while roughly halving detection time (full-res adds ~600ms and zero markers). Corners
# found on a downscaled pass are re-refined at full resolution (cornerSubPix), so
# dropping the 1.0 pass costs no sub-pixel accuracy (homography err stays <1 px).
DETECT_SCALES = (1.35, 2.0)


def detect_corner_markers(rgb: np.ndarray) -> dict[int, np.ndarray]:
    """The ArUco tracking primitive: board-marker id -> 4×2 full-res corner px (in the
    marker's own detection order). Robust recall: the ACCURATE and PERMISSIVE detector
    profiles are UNIONED across DETECT_SCALES, and corners found on a downscaled pass
    are re-refined at full resolution with sub-pixel accuracy. An id already found
    (with its accurate corners) is never overwritten by a later/looser pass."""
    loaded = _load_aruco()
    if loaded is None:
        return {}
    cv2 = loaded[0]
    detects = [_make_detect(cv2, "accurate"), _make_detect(cv2, "permissive")]

    gray = cv2.cvtColor(rgb, cv2.COLOR_RGB2GRAY)
    H, W = gray.shape
    crit = (cv2.TERM_CRITERIA_EPS + cv2.TERM_CRITERIA_MAX_ITER, 30, 0.01)
    found: dict[int, np.ndarray] = {}
    for s in DETECT_SCALES:
        if len(found) >= len(CORNER_IDS):
            break
        g = gray if s <= 1.0 else cv2.resize(
            gray, (max(1, int(round(W / s))), max(1, int(round(H / s)))),
            interpolation=cv2.INTER_AREA)
        for detect in detects:
            for i, pts in _detect_known(detect, g).items():
                if i in found:
                    continue
                pts = (pts * s).astype(np.float32)
                if s > 1.0:                       # re-refine upscaled corners at full res
                    win = max(5, int(round(2 * s)))
                    p = pts.reshape(-1, 1, 2).copy()
                    cv2.cornerSubPix(gray, p, (win, win), (-1, -1), crit)
                    pts = p.reshape(4, 2)
                found[i] = pts
            if len(found) >= len(CORNER_IDS):
                break
    return found


def _marker_side_px(found: dict[int, np.ndarray]) -> float:
    return float(np.mean([np.linalg.norm(p[k] - p[(k + 1) % 4])
                          for p in found.values() for k in range(4)]))


def _board_homography(cv2, found: dict[int, np.ndarray], side_px: float):
    """Homography BOARD_LAYOUT units → image px, least-squares over every corner of
    every detected marker, with per-marker OUTLIER REJECTION: a marker whose corners
    reproject more than the RANSAC threshold away (a fiducial detected on a monitor
    showing a photo of the board, a reflection, a stray printed tag) is dropped and
    the homography refit on the survivors. Returns (H, inlier-mean-err px, inlier_ids)
    or None. Judging err on inliers ONLY is what keeps one false marker from poisoning
    the acceptance test (and the hull fallback) — see crop_by_aruco."""
    ids = sorted(found)
    thr = max(3.0, 0.05 * side_px)
    src = np.float32([BOARD_LAYOUT[i] for i in ids]).reshape(-1, 1, 2)
    dst = np.float32([found[i] for i in ids]).reshape(-1, 1, 2)
    method = cv2.RANSAC if len(ids) >= 3 else 0
    Hm, _ = cv2.findHomography(src, dst, method, thr)
    if Hm is None:
        return None
    proj = cv2.perspectiveTransform(src, Hm).reshape(-1, 2)
    per = np.linalg.norm(proj - dst.reshape(-1, 2), axis=1).reshape(-1, 4).mean(1)
    inliers = [ids[k] for k in range(len(ids)) if per[k] <= thr]
    if 2 <= len(inliers) < len(ids):                  # drop outlier markers, refit clean
        src = np.float32([BOARD_LAYOUT[i] for i in inliers]).reshape(-1, 1, 2)
        dst = np.float32([found[i] for i in inliers]).reshape(-1, 1, 2)
        Hm, _ = cv2.findHomography(src, dst, 0)
        if Hm is None:
            return None
        proj = cv2.perspectiveTransform(src, Hm).reshape(-1, 2)
        err = float(np.mean(np.linalg.norm(proj - dst.reshape(-1, 2), axis=1)))
    else:
        err = float(per[[ids.index(i) for i in inliers]].mean()) if inliers else float(per.mean())
    return Hm, err, inliers


def _work_zone():
    """Optional hard work-zone fence (board units) from a live CROP_ARUCO_ZONE
    override, or None (= no fence; clustering separates build from loose parts)."""
    spec = (_crop_env().get("CROP_ARUCO_ZONE") or "").strip().lower()
    if spec and spec not in ("off", "0", "none", "false"):
        try:
            v = [float(t) for t in spec.replace(" ", "").split(",")]
            if len(v) == 4 and v[0] < v[2] and v[1] < v[3]:
                return tuple(v)
        except ValueError:
            pass
    return None


def _tighten_to_build(cv2, rgb: np.ndarray, Hm: np.ndarray, zone=None):
    """Stage "build": bbox (image px) of everything on the board that is not the
    bare gray plate, or None to keep the whole-board crop. `zone` (board units)
    restricts both the search and the crop to the work area.

    Works in a top-down rectified view of the board (so the marker zones can be
    masked by their exact layout coords and thresholds are scale-free): plate
    color = per-channel median of the unmasked board (the plate dominates it),
    build = pixels deviating in V or S, cleaned up morphologically, blobs under
    TIGHT_MIN_BLOB dropped, union bbox of the rest mapped back through the
    homography. The union (not the largest blob) keeps the physical build AND
    the rendered virtual model when both stand on the plate."""
    xs = [x for quad in BOARD_LAYOUT.values() for x, _ in quad]
    ys = [y for quad in BOARD_LAYOUT.values() for _, y in quad]
    bw, bh = max(xs) - min(xs), max(ys) - min(ys)
    scale = TIGHT_WORK / max(bw, bh)
    W2, H2 = int(round(bw * scale)), int(round(bh * scale))
    S = np.array([[scale, 0, -min(xs) * scale],
                  [0, scale, -min(ys) * scale],
                  [0, 0, 1]], dtype=np.float64)
    M = S @ np.linalg.inv(Hm)                      # image px → rectified px
    rect = cv2.warpPerspective(rgb, M, (W2, H2))

    f = rect.astype(np.float32) / 255.0
    _, s, v = _rgb_to_hsv(f)

    # Visibility: board areas the photo never saw (warped from beyond the frame)
    # must not count as "build". Warp a ones-image and keep only fully-inside px.
    Hf, Wf = rgb.shape[:2]
    seen = cv2.warpPerspective(np.ones((Hf, Wf), np.uint8) * 255, M, (W2, H2))
    valid = seen > 250
    valid = ndimage.binary_erosion(valid, iterations=max(1, int(0.06 * scale)))
    for quad in BOARD_LAYOUT.values():             # clear marker + quiet ring zones
        qx = [p[0] for p in quad]; qy = [p[1] for p in quad]
        x0 = int((min(qx) - TIGHT_MARKER_CLEAR - min(xs)) * scale)
        x1 = int((max(qx) + TIGHT_MARKER_CLEAR - min(xs)) * scale) + 1
        y0 = int((min(qy) - TIGHT_MARKER_CLEAR - min(ys)) * scale)
        y1 = int((max(qy) + TIGHT_MARKER_CLEAR - min(ys)) * scale) + 1
        valid[max(0, y0):y1, max(0, x0):x1] = False
    if zone is not None:                           # fence the search to the work area
        zx0 = max(0, int((zone[0] - min(xs)) * scale))
        zy0 = max(0, int((zone[1] - min(ys)) * scale))
        zx1 = min(W2, int((zone[2] - min(xs)) * scale) + 1)
        zy1 = min(H2, int((zone[3] - min(ys)) * scale) + 1)
        zmask = np.zeros_like(valid)
        zmask[zy0:zy1, zx0:zx1] = True
        valid &= zmask
    if valid.mean() < 0.10:
        return None                                # board barely visible → keep board crop

    # Stud bumps + their shadows are high-frequency texture — blur them away
    # before thresholding, then compare V against a LOCAL (masked-gaussian) plate
    # background so lighting gradients across the board don't read as build.
    blur = TIGHT_BLUR_U * scale
    vm = ndimage.gaussian_filter(np.where(valid, v, 0.0), blur)
    sm = ndimage.gaussian_filter(np.where(valid, s, 0.0), blur)
    wm = ndimage.gaussian_filter(valid.astype(np.float32), blur)
    vb = np.where(wm > 1e-3, vm / np.maximum(wm, 1e-3), 0.0)
    sb = np.where(wm > 1e-3, sm / np.maximum(wm, 1e-3), 0.0)
    # the background is smooth by construction — compute it 8× decimated (the
    # full-res sigma would be ~hundreds of px and dominate the whole crop time)
    ds = 8
    sv = np.where(valid, vb, 0.0)[::ds, ::ds].astype(np.float32)
    sw = valid[::ds, ::ds].astype(np.float32)
    wide = ndimage.gaussian_filter(sv, TIGHT_BG_U * scale / ds)
    wwide = ndimage.gaussian_filter(sw, TIGHT_BG_U * scale / ds)
    vbg_small = np.where(wwide > 1e-3, wide / np.maximum(wwide, 1e-3), 0.0)
    vbg = cv2.resize(vbg_small, (W2, H2), interpolation=cv2.INTER_LINEAR)

    sp = float(np.median(sb[valid]))
    build = ((np.abs(vb - vbg) > TIGHT_V_DIFF) | (sb > sp + TIGHT_S_DIFF)) & valid
    build = ndimage.binary_opening(build, iterations=max(1, int(0.02 * scale)))
    build = ndimage.binary_closing(build, iterations=max(2, int(0.05 * scale)))
    build = ndimage.binary_fill_holes(build)

    # Drop specks, then PROXIMITY-CLUSTER: dilate by CLUSTER_GAP/2 and label, so
    # blobs whose gap < CLUSTER_GAP land in one cluster (a plate-split car's pieces
    # re-merge; two adjacent cars merge; a far loose part stays separate). Score
    # each cluster by its UNDILATED build area, keep the dominant cluster(s).
    lbl, n = ndimage.label(build)
    if n == 0:
        return None
    sizes = ndimage.sum(np.ones_like(lbl), lbl, index=range(1, n + 1))
    speck = TIGHT_MIN_BLOB * scale * scale
    big = np.isin(lbl, [i for i in range(1, n + 1) if sizes[i - 1] >= speck])
    if not big.any():
        return None
    clbl, cn = ndimage.label(ndimage.binary_dilation(
        big, iterations=max(1, int(CLUSTER_GAP / 2 * scale))))
    areas = {c: float(big[clbl == c].sum()) / (scale * scale) for c in range(1, cn + 1)}
    top = max(areas.values())
    floor = max(CLUSTER_MIN, CLUSTER_KEEP_FRAC * top)
    keep = [c for c, a in areas.items() if a >= floor] or [max(areas, key=areas.get)]
    mask = np.isin(clbl, keep) & big                 # undilated build px of kept clusters
    if mask.sum() / valid.sum() > TIGHT_MAX_FRAC:
        return None                                # whole plate flagged → board crop

    ys2, xs2 = np.where(mask)
    pad = TIGHT_PAD_UNITS * scale
    rx0 = max(0.0, xs2.min() - pad); rx1 = min(float(W2), xs2.max() + pad)
    ry0 = max(0.0, ys2.min() - pad); ry1 = min(float(H2), ys2.max() + pad)
    if zone is not None:                           # hard fence: keep pad inside it
        sl = ZONE_SLACK * scale
        rx0 = max(rx0, zx0 - sl); rx1 = min(rx1, zx1 + sl)
        ry0 = max(ry0, zy0 - sl); ry1 = min(ry1, zy1 + sl)
    corners = np.float32([[rx0, ry0], [rx1, ry0], [rx1, ry1], [rx0, ry1]]).reshape(-1, 1, 2)
    pts = cv2.perspectiveTransform(corners, np.linalg.inv(M)).reshape(-1, 2)
    return pts


# ── Marker-seeded A4 sheet (robust anchor + the ≥1-marker fallback) ──────────────
# The four markers are PRINTED on a white A4 sheet, so the sheet is the large, BRIGHT,
# low-saturation region the detected marker(s) sit on. SEEDING the bright-region search
# from the marker centroids — rather than "take the largest bright blob" — is what keeps
# this from locking onto the metacam composite's bright UI panels / piece-list thumbnails
# the way the plain "paper" method does (a panel contains no marker). It works from a
# SINGLE marker — id-0 is routinely occluded by the build and grazing views drop the far
# corners — where the ≥2-marker homography cannot, and it never crops into the dark desk.
SHEET_WORK = 1024
SHEET_V_MIN, SHEET_S_MAX = 0.55, 0.35   # A4 paper is bright + low-sat vs the dark desk
SHEET_SEED_R = 40                        # small-image px searched around a marker for its sheet blob
SHEET_PAD = 0.03


def _marker_seeded_sheet(rgb: np.ndarray, found: dict[int, np.ndarray]):
    """Axis-aligned bbox (4 corner px) of the bright A4 sheet the detected marker(s)
    rest on, or None. Used as a crop candidate and as the ≥1-marker fallback."""
    if not found:
        return None
    small, scale = _downscaled(rgb, SHEET_WORK)
    f = small.astype(np.float32) / 255.0
    _, s, v = _rgb_to_hsv(f)
    bright = (v > SHEET_V_MIN) & (s < SHEET_S_MAX)
    bright = ndimage.binary_closing(bright, iterations=4)   # merge markers/bricks into the sheet
    bright = ndimage.binary_opening(bright, iterations=2)   # drop bright specks
    lbl, n = ndimage.label(bright)
    if n == 0:
        return None
    sh, sw = lbl.shape
    labels: set[int] = set()
    for pts in found.values():
        cx, cy = pts.mean(0) / scale                       # marker centroid in small px
        cy, cx = int(round(cy)), int(round(cx))
        for r in range(0, SHEET_SEED_R + 1, 3):            # nearest bright label around the marker
            y0, y1 = max(0, cy - r), min(sh, cy + r + 1)
            x0, x1 = max(0, cx - r), min(sw, cx + r + 1)
            u = set(np.unique(lbl[y0:y1, x0:x1])) - {0}
            if u:
                labels |= u
                break
    if not labels:
        return None
    mask = ndimage.binary_fill_holes(np.isin(lbl, list(labels)))  # bricks punch holes → fill them
    box = _bbox_of(mask, scale)
    if box is None:
        return None
    x0, y0, x1, y1 = box
    return np.float32([[x0, y0], [x1, y0], [x1, y1], [x0, y1]])


def crop_by_aruco(img_bytes: bytes) -> Optional[tuple[bytes, dict]]:
    """Method 2. Crop to the marker-framed A4 board region; None → fall back.

    Candidates are tried best-first and the first VALID box wins:
      • "build" — ≥2 markers fit the board→image homography (which projects the FULL
                  board even where corners are occluded / too oblique to decode), then
                  CROP_ARUCO_TIGHT (default on) tightens to just the build for max VLM
                  resolution.
      • "sheet" — the bright A4 sheet the marker(s) rest on. The ONLY path when a SINGLE
                  marker is visible (id-0 is routinely hidden by the build; grazing views
                  drop the far corners) and a UI-panel-safe net when the homography is
                  unsound or the tighten fails.
      • "board" — the whole homography-projected board rect (≥2 markers).
      • "hull"  — the ≥3-marker convex hull (2 markers can hull into a thin strip that
                  MISSES the build, so hull needs ≥3).
    """
    loaded = _load_aruco()
    if loaded is None:
        return None
    cv2, _ = loaded

    rgb = _decode(img_bytes)
    H, W = rgb.shape[:2]
    found = detect_corner_markers(rgb)
    if not found:
        return None
    side_px = _marker_side_px(found)

    def _clamped_box(pts):
        x0, y0 = pts.min(0)
        x1, y1 = pts.max(0)
        return (max(0, int(x0)), max(0, int(y0)), min(W, int(x1)), min(H, int(y1)))

    candidates = []           # (stage, corner-pts, min_frac), tried best-first
    err = None
    board_pts = None

    # Homography path (needs ≥2 markers): whole-board projection + tighten-to-build.
    if len(found) >= 2:
        fit = _board_homography(cv2, found, side_px)
        if fit is not None:
            Hm, fit_err, inliers = fit
            found = {i: found[i] for i in inliers}     # drop geometric-outlier / false markers
            # A homography needs ≥2 CONSISTENT inliers: a single surviving inlier
            # extrapolates the far board off ONE marker (lever-arm noise) and its err is
            # misleadingly ~0 (it fits its own 4 corners), so a fit poisoned by a false
            # marker on a monitor/reflection would sneak past the err gate below. <2
            # inliers → leave err unset and fall through to the marker-seeded "sheet"
            # crop (the documented single-marker route) instead of a wrong build/board.
            if len(inliers) >= 2 and fit_err <= MAX_REPROJ_FRAC * side_px:
                err = fit_err
                if (_crop_env().get("CROP_ARUCO_TIGHT") or "1").lower() not in ("0", "false", "no"):
                    zone = _work_zone()
                    try:
                        t = _tighten_to_build(cv2, rgb, Hm, zone)
                    except Exception:
                        t = None                        # tighten must never kill the crop
                    if t is not None:
                        candidates.append(("build", t, 0.005))
                    if zone is not None:
                        # nothing (visible) on the plate → still crop to the work area
                        zr = np.float32([
                            [zone[0] - ZONE_SLACK, zone[1] - ZONE_SLACK],
                            [zone[2] + ZONE_SLACK, zone[1] - ZONE_SLACK],
                            [zone[2] + ZONE_SLACK, zone[3] + ZONE_SLACK],
                            [zone[0] - ZONE_SLACK, zone[3] + ZONE_SLACK]]).reshape(-1, 1, 2)
                        candidates.append(
                            ("zone", cv2.perspectiveTransform(zr, Hm).reshape(-1, 2), 0.01))
                xs = [x for quad in BOARD_LAYOUT.values() for x, _ in quad]
                ys = [y for quad in BOARD_LAYOUT.values() for _, y in quad]
                m = BOARD_MARGIN
                board_rect = np.float32([
                    [min(xs) - m, min(ys) - m], [max(xs) + m, min(ys) - m],
                    [max(xs) + m, max(ys) + m], [min(xs) - m, max(ys) + m],
                ]).reshape(-1, 1, 2)
                # homographies keep lines straight → the projected quad's vertices
                # bound the whole region; clamp its bbox to the frame.
                board_pts = cv2.perspectiveTransform(board_rect, Hm).reshape(-1, 2)

    # Marker-seeded A4 sheet: robust whole-sheet anchor, the ONLY path with 1 marker,
    # and a UI-panel-safe net when tighten/board fall through.
    sheet_pts = _marker_seeded_sheet(rgb, found)
    if sheet_pts is not None:
        candidates.append(("sheet", sheet_pts, 0.02))
    if board_pts is not None:
        candidates.append(("board", board_pts, 0.02))
    # ≥3 markers' own hull still brackets the build if everything above was invalid.
    if len(found) >= 3:
        candidates.append(("hull", np.concatenate(list(found.values()), axis=0), 0.02))

    for stage, pts, min_frac in candidates:
        box = _clamped_box(pts)
        if _valid_box(box, H, W, min_frac, 0.98):
            pad = 0.10 if stage == "hull" else (SHEET_PAD if stage == "sheet" else ARUCO_PAD)
            crop, used = _pad_and_crop(rgb, box, pad)
            meta = {"method": "aruco", "stage": stage, "markers": sorted(found),
                    "box": used,
                    "frac": round((used[2]-used[0])*(used[3]-used[1])/(H*W), 3)}
            if err is not None:
                meta["err_px"] = round(err, 1)
            return _encode(crop), meta
    return None


def calibrate_board_layout(paths) -> bool:
    """Measure BOARD_LAYOUT from photos that see ALL four markers and print a
    paste-ready block. Joint iterative fit: each photo's plane homography is
    estimated from all 16 corners against the evolving mean layout, which kills
    the single-marker lever-arm noise (~0.3 units → ~0.006)."""
    loaded = _load_aruco()
    if loaded is None:
        print("opencv-contrib-python (cv2.aruco) is not installed")
        return False
    cv2, _ = loaded

    ids4 = sorted(CORNER_IDS)
    photos = []
    for p in paths:
        rgb = _decode(open(p, "rb").read())
        found = detect_corner_markers(rgb)
        if set(found) >= set(ids4):
            photos.append(found)
            print(f"{p}: all {len(ids4)} markers")
        else:
            print(f"{p}: only {sorted(found)} — skipped (need all {len(ids4)})")
    if not photos:
        print("no usable photo sees all markers; shoot a more top-down view")
        return False

    unit = np.float32([[0, 0], [1, 0], [1, 1], [0, 1]])
    layout = {}
    for ph in photos:   # init: id-0 frame per photo, averaged
        Hm = cv2.getPerspectiveTransform(ph[ids4[0]], unit)
        for mid in ids4:
            pts = cv2.perspectiveTransform(ph[mid].reshape(-1, 1, 2), Hm).reshape(4, 2)
            layout.setdefault(mid, []).append(pts)
    layout = {k: np.stack(v).mean(0) for k, v in layout.items()}

    for _ in range(4):  # refit each photo against the evolving mean layout
        acc = {k: [] for k in ids4}
        for ph in photos:
            src = np.concatenate([ph[m] for m in ids4]).reshape(-1, 1, 2)
            dst = np.concatenate([layout[m] for m in ids4]).astype(np.float32).reshape(-1, 1, 2)
            Hm, _ = cv2.findHomography(src, dst, 0)
            proj = cv2.perspectiveTransform(src, Hm).reshape(-1, 2)
            for j, m in enumerate(ids4):
                acc[m].append(proj[j*4:(j+1)*4])
        layout = {k: np.stack(v).mean(0) for k, v in acc.items()}
        origin = layout[ids4[0]][0].copy()      # renormalize: id0 c0 at origin,
        side = np.mean([np.linalg.norm(layout[ids4[0]][k] - layout[ids4[0]][(k+1) % 4])
                        for k in range(4)])      # id0 side = 1 unit
        layout = {k: (v - origin) / side for k, v in layout.items()}

    spread = {k: np.stack(v).std(0).max() / side for k, v in acc.items()}
    print(f"\ncross-photo spread per id (units): "
          f"{ {k: round(float(v), 3) for k, v in spread.items()} }")
    print("\nBOARD_LAYOUT = {")
    for mid in ids4:
        pts = ", ".join(f"({x:.3f}, {y:.3f})" for x, y in layout[mid])
        print(f"    {mid}: ({pts}),")
    print("}")
    return True


# ═══════════════════════ Method 4 — fixed viewfinder rect (+ paper) ═══════════════════════
#
# The in-headset viewfinder frame (Unity `ScreenshotViewfinder`) is LOCKED to the
# capture (left) eye — the same eye the metacam screenshot comes from — so it always
# projects to the SAME rectangle in the screenshot, independent of head pose. Rather
# than re-detect it every capture (color collisions, the confirming hand occluding a
# line, etc.), we crop straight to that one CALIBRATED fraction-rect. Because the user
# framed the build inside it, this is deterministic and user-aimed: it sidesteps the
# heuristic/paper "full" and "sub-region-misses-a-model" misses (the build is whatever
# the user put in the box, pile excluded by aim). Optionally tightens to the white
# paper INSIDE the rect.
#
# CALIBRATE ONCE (no server restart needed — read live from env): show the magenta
# frame, capture, read its bbox as image fractions, then set
#   CROP_FIXED_RECT="x0,y0,x1,y1"   (image fractions, 0..1)
# or, since the frame is centred on the eye axis, a centred square via
#   CROP_FIXED_FRAC=0.60            (side as a fraction; CROP_FIXED_CX/CY shift centre)
# CROP_FIXED_PAPER=0 disables the inside-rect paper tighten.

FIXED_FRAC_DEFAULT = 0.60      # centred-square side (fraction of image) before calibration
FIXED_PAD = 0.04               # outward pad on the paper-tightened box (within the rect)
FIXED_PAPER_MIN_FRAC = 0.05    # paper blob must be ≥ this fraction OF THE FIXED RECT to tighten


def _crop_env() -> dict:
    """CROP_FIXED_* settings read LIVE: a fresh parse of server/.env (so the fixed rect
    can be calibrated WITHOUT a server restart — server.py's load_dotenv() only runs at
    startup, freezing os.environ) layered OVER os.environ. Falls back to os.environ
    alone if .env / python-dotenv is unavailable (e.g. the standalone CLI)."""
    env = dict(os.environ)
    try:
        from dotenv import dotenv_values
        path = os.path.join(os.path.dirname(os.path.abspath(__file__)), ".env")
        if os.path.exists(path):
            for k, val in dotenv_values(path).items():
                if val is not None:
                    env[k] = val
    except Exception:
        pass
    return env


def _fixed_rect() -> tuple[float, float, float, float]:
    """The calibrated viewfinder rectangle as (x0,y0,x1,y1) image fractions, read LIVE
    (see _crop_env). CROP_FIXED_RECT wins; else a centred square of side
    CROP_FIXED_FRAC about (CROP_FIXED_CX, CROP_FIXED_CY)."""
    env = _crop_env()

    def f(name: str, default: float) -> float:
        try:
            return float(env.get(name, default))
        except (TypeError, ValueError):
            return default

    spec = (env.get("CROP_FIXED_RECT") or "").strip()
    if spec:
        try:
            v = [float(t) for t in spec.replace(" ", "").split(",")]
            if len(v) == 4 and v[0] < v[2] and v[1] < v[3]:
                return (max(0.0, v[0]), max(0.0, v[1]), min(1.0, v[2]), min(1.0, v[3]))
        except ValueError:
            pass
    frac = min(max(f("CROP_FIXED_FRAC", FIXED_FRAC_DEFAULT), 0.05), 1.0)
    half = frac / 2.0
    cx = f("CROP_FIXED_CX", 0.5)
    cy = f("CROP_FIXED_CY", 0.5)
    return (max(0.0, cx - half), max(0.0, cy - half),
            min(1.0, cx + half), min(1.0, cy + half))


def _paper_bbox_in(region_rgb: np.ndarray):
    """Bounding box of the white-paper sheet within an ALREADY-constrained region
    (the fixed rect) — no baseplate gate, since the search area is already the box.
    Coords are in region_rgb pixel space; None if no confident sheet."""
    small, scale = _downscaled(region_rgb, WORK)
    f = small.astype(np.float32) / 255.0
    _, s, v = _rgb_to_hsv(f)
    paper = (v > PAPER_V_MIN) & (s < PAPER_S_MAX)
    paper = ndimage.binary_opening(paper, iterations=2)   # drop bright specks
    paper = ndimage.binary_closing(paper, iterations=6)   # bridge brick-split sheet
    lbl, n = ndimage.label(paper)
    if n == 0:
        return None
    sizes = ndimage.sum(np.ones_like(lbl), lbl, index=range(1, n + 1))
    big = int(np.argmax(sizes)) + 1
    if sizes[big - 1] / paper.size < FIXED_PAPER_MIN_FRAC:
        return None
    sheet = ndimage.binary_fill_holes(lbl == big)   # bricks punch holes → fill them
    return _bbox_of(sheet, scale)


def crop_by_fixed(img_bytes: bytes, with_paper: bool = True
                  ) -> Optional[tuple[bytes, dict]]:
    """Method 4. Crop to the calibrated fixed viewfinder rect, optionally tightening
    to the white paper inside it. Returns (jpeg, meta) or None for a degenerate rect
    (so the caller can fall back)."""
    rgb = _decode(img_bytes)
    H, W = rgb.shape[:2]
    x0f, y0f, x1f, y1f = _fixed_rect()
    fx0, fy0 = max(0, int(x0f * W)), max(0, int(y0f * H))
    fx1, fy1 = min(W, int(x1f * W)), min(H, int(y1f * H))
    if fx1 - fx0 < 8 or fy1 - fy0 < 8:
        return None  # misconfigured rect → caller falls back

    region = rgb[fy0:fy1, fx0:fx1]

    if with_paper:
        sub = _paper_bbox_in(region)
        if sub is not None:
            crop, used = _pad_and_crop(region, sub, FIXED_PAD)
            box = (fx0 + used[0], fy0 + used[1], fx0 + used[2], fy0 + used[3])
            return _encode(crop), {"method": "fixed", "stage": "fixed+paper", "box": box,
                                   "frac": round((box[2]-box[0])*(box[3]-box[1])/(H*W), 3)}

    box = (fx0, fy0, fx1, fy1)
    return _encode(region), {"method": "fixed", "stage": "fixed", "box": box,
                             "frac": round((fx1-fx0)*(fy1-fy0)/(H*W), 3)}


def _fixed_paper_enabled() -> bool:
    return (_crop_env().get("CROP_FIXED_PAPER") or "1").lower() not in ("0", "false", "no", "")


# ── Calibration: detect the magenta viewfinder frame → CROP_FIXED_RECT ──
# The Unity ScreenshotViewfinder frame is magenta (hue ≈ 0.83). On a calibration capture
# (taken with the frame VISIBLE — set suppressDuringCapture OFF on the component) we
# segment those pixels and return their bbox as image fractions, ready to paste into
# CROP_FIXED_RECT (or its centre into CROP_FIXED_CX/CY). The frame is head-locked, so this
# one measurement holds for every later capture at the same aimOffset.
FRAME_HUE_LO, FRAME_HUE_HI = 0.78, 0.96
FRAME_S_MIN, FRAME_V_MIN = 0.30, 0.30


def detect_frame_rect(img_bytes: bytes):
    """Bbox (x0,y0,x1,y1 as image fractions) of the magenta viewfinder frame, or None.
    Paste the result into CROP_FIXED_RECT; its centre is CROP_FIXED_CX/CY."""
    rgb = _decode(img_bytes)
    small, _ = _downscaled(rgb, 1024)
    sh, sw = small.shape[:2]
    f = small.astype(np.float32) / 255.0
    h, s, v = _rgb_to_hsv(f)
    mask = (h >= FRAME_HUE_LO) & (h <= FRAME_HUE_HI) & (s >= FRAME_S_MIN) & (v >= FRAME_V_MIN)
    ys, xs = np.where(mask)
    if xs.size < 30:
        return None
    x0 = float(np.percentile(xs, 0.5) / sw); x1 = float(np.percentile(xs, 99.5) / sw)
    y0 = float(np.percentile(ys, 0.5) / sh); y1 = float(np.percentile(ys, 99.5) / sh)
    return (round(x0, 3), round(y0, 3), round(x1, 3), round(y1, 3))


# ═══════════════════════ dispatcher ═══════════════════════

def crop_to_subject(img_bytes: bytes, method: str = "heuristic"
                    ) -> tuple[bytes, dict]:
    """
    Crop the capture to the build region.
    `method` ∈ {"off","fixed","heuristic","aruco","paper"}.
    Always returns (bytes, meta); on any failure it returns the ORIGINAL bytes
    so the pipeline never breaks (meta["method"] == "full").
    """
    if not img_bytes or method == "off":
        return img_bytes, {"method": "off"}

    try:
        if method == "fixed":
            r = crop_by_fixed(img_bytes, with_paper=_fixed_paper_enabled())
            if r is not None:
                return r
            r = crop_by_paper(img_bytes)       # degenerate rect → paper, then Method 1
            if r is not None:
                return r
            r = crop_by_heuristic(img_bytes)
            if r is not None:
                return r
        elif method == "aruco":
            r = crop_by_aruco(img_bytes)
            if r is not None:
                return r
            r = crop_by_heuristic(img_bytes)   # fall back to Method 1
            if r is not None:
                return r
        elif method == "paper":
            r = crop_by_paper(img_bytes)
            if r is not None:
                return r
            r = crop_by_heuristic(img_bytes)   # fall back to Method 1
            if r is not None:
                return r
        elif method == "heuristic":
            r = crop_by_heuristic(img_bytes)
            if r is not None:
                return r
    except Exception as e:  # never let cropping take down a verification
        return img_bytes, {"method": "full", "error": str(e)}

    return img_bytes, {"method": "full"}   # nothing found → send whole frame


# ═══════════════════════ Two-image split (resolution lever) ═══════════════════════
#
# The placement capture shows the VIRTUAL TARGET and the PHYSICAL BUILD side-by-side from
# the SAME camera (same angle). Claude downscales EACH image to ~1.15MP, so one image shares
# that budget across both models (~0.5MP each); sending TWO crops gives each model ~1.15MP —
# the only empirically-proven accuracy lever (eval_logs/accuracy_20260628_*). This splits the
# already-cropped build region into two sub-images along its longer axis, at the GAP between
# the two models when one is found, else at the midpoint. Order is arbitrary: the virtual half
# carries the floating ID numbers, so the VLM identifies it — the server need not label them.

SPLIT_OVERLAP = 0.16   # each half extends this fraction past the split line (so a centered model isn't bisected)
SPLIT_MIN_FRAC = 0.40  # the chosen split line must sit within [this, 1-this] of the axis


def _split_axis_profile(img_bytes: bytes):
    """Return (rgb, axis, profile) where axis 0=split-into-left/right (vertical cut),
    1=top/bottom; profile = per-column (or per-row) occupancy of on-plate pixels."""
    rgb = _decode(img_bytes)
    H, W = rgb.shape[:2]
    small, scale = _downscaled(rgb, WORK)
    f = small.astype(np.float32) / 255.0
    _, s, v = _rgb_to_hsv(f)
    plate = (v > BP_V_LO) & (v < BP_V_HI) & (s < BP_S_MAX)
    on = ~plate
    on = ndimage.binary_opening(on, iterations=1)
    axis = 0 if W >= H else 1                       # cut across the longer dimension
    prof = on.sum(axis=0 if axis == 0 else 1).astype(np.float32)  # length = small W or H
    # smooth
    k = max(3, len(prof) // 25)
    ker = np.ones(k) / k
    prof = np.convolve(prof, ker, mode="same")
    return rgb, axis, prof


def split_two(img_bytes: bytes) -> tuple[Optional[list[bytes]], dict]:
    """Split the cropped build region into TWO overlapping sub-images (the two models).
    Returns ([cropA, cropB], meta) or (None, meta) to let the caller send a single image."""
    try:
        rgb, axis, prof = _split_axis_profile(img_bytes)
    except Exception as e:
        return None, {"split": "error", "error": str(e)}
    H, W = rgb.shape[:2]
    n = len(prof)
    lo, hi = int(n * SPLIT_MIN_FRAC), int(n * (1 - SPLIT_MIN_FRAC))
    if hi <= lo:
        return None, {"split": "too-small"}
    band = prof[lo:hi]
    valley = lo + int(np.argmin(band))
    peak = float(prof.max()) or 1.0
    # a "clear gap" = valley occupancy well below the peak; else fall back to midpoint
    cut_small = valley if (prof[valley] <= 0.55 * peak) else (n // 2)
    reason = "gap" if cut_small != n // 2 else "midpoint"
    full = (W if axis == 0 else H)
    cut = int(cut_small / n * full)
    ov = int(full * SPLIT_OVERLAP)
    a0, a1 = 0, min(full, cut + ov)
    b0, b1 = max(0, cut - ov), full
    if axis == 0:
        halves = [rgb[:, a0:a1], rgb[:, b0:b1]]
    else:
        halves = [rgb[a0:a1, :], rgb[b0:b1, :]]
    if min(h.shape[0] for h in halves) < 40 or min(h.shape[1] for h in halves) < 40:
        return None, {"split": "degenerate"}
    # RE-TIGHTEN each half onto its dominant model so the brick fills the frame (the resolution
    # lever needs the model — not baseplate margin — to spend the ~1.15MP downscale budget on).
    crops = [_tighten_half(h) for h in halves]
    return [_encode(c) for c in crops], {
        "split": reason, "axis": "LR" if axis == 0 else "TB",
        "cut_frac": round(cut / full, 2), "valley_ratio": round(float(prof[valley] / peak), 2),
        "sizes": [list(c.shape[:2]) for c in crops]}


def _tighten_half(half: np.ndarray, pad: float = 0.22):
    """Crop a split half onto its model, defined by SATURATED bricks + bright white ID glyphs
    (which the virtual ghost's dark, LOW-saturation SHADOW lacks — so the shadow can't hijack the
    crop). Dark structure connected to those anchors is included; the disconnected shadow is not.
    Pads generously so the chassis ends (beyond the colored plates) are kept. Falls back to the
    whole half if no anchor is found."""
    small, scale = _downscaled(half, WORK)
    f = small.astype(np.float32) / 255.0
    _, s, v = _rgb_to_hsv(f)
    anchors = (s > ANCHOR_S_MIN) & (v > ANCHOR_V_MIN)          # saturated bricks (orange/red/lime/blue)
    anchors |= (v > 0.85) & (s < 0.20)                         # bright white ID digits / gizmo tips
    anchors = ndimage.binary_opening(anchors, iterations=1)
    if not anchors.any():
        return half
    dark = (v < DARK_V_MAX)                                    # dark chassis (and, unfortunately, shadow)
    combined = ndimage.binary_dilation(anchors | dark, iterations=2)
    lbl, n = ndimage.label(combined)
    keep = set(np.unique(lbl[anchors])) - {0}                  # ONLY components touching an anchor
    if not keep:
        return half
    mask = np.isin(lbl, list(keep))
    box = _bbox_of(mask, scale)
    if box is None:
        return half
    crop, _ = _pad_and_crop(half, box, pad)
    return crop if crop.size else half


# ─────────────────────── CLI: validate on real captures ───────────────────────
# Usage:  python cropper.py [heuristic|aruco] img1.jpg img2.jpg ...
if __name__ == "__main__":
    import sys

    args = sys.argv[1:]

    # `calibrate` — read the magenta viewfinder frame off a capture and print CROP_FIXED_RECT.
    if args and args[0] == "calibrate":
        args.pop(0)
        if not args:
            print("usage: python cropper.py calibrate <capture-with-magenta-frame> ...")
            raise SystemExit(2)
        for p in args:
            r = detect_frame_rect(open(p, "rb").read())
            if r:
                cx, cy = round((r[0] + r[2]) / 2, 3), round((r[1] + r[3]) / 2, 3)
                frac = round(max(r[2] - r[0], r[3] - r[1]), 3)
                print(f"{p}:\n  CROP_FIXED_RECT={r[0]},{r[1]},{r[2]},{r[3]}"
                      f"   (or square: CROP_FIXED_CX={cx} CROP_FIXED_CY={cy} CROP_FIXED_FRAC={frac})")
            else:
                print(f"{p}: no magenta frame found — capture with the frame VISIBLE "
                      f"(set ScreenshotViewfinder.suppressDuringCapture OFF)")
        raise SystemExit(0)

    # `aruco-calibrate` — measure BOARD_LAYOUT from photos seeing all 4 markers.
    if args and args[0] == "aruco-calibrate":
        args.pop(0)
        if not args:
            print("usage: python cropper.py aruco-calibrate <photos-seeing-all-4-markers> ...")
            raise SystemExit(2)
        raise SystemExit(0 if calibrate_board_layout(args) else 1)

    meth = "heuristic"
    if args and args[0] in ("fixed", "heuristic", "aruco", "paper", "off"):
        meth = args.pop(0)
    if not args:
        print("usage: python cropper.py [fixed|heuristic|aruco|paper] <image> ...   |   "
              "python cropper.py calibrate <image> ...   |   "
              "python cropper.py aruco-calibrate <image> ...")
        raise SystemExit(2)
    for p in args:
        data = open(p, "rb").read()
        out, meta = crop_to_subject(data, meth)
        outp = p.rsplit(".", 1)[0] + f"_crop_{meta.get('stage', meta['method'])}.jpg"
        with open(outp, "wb") as f:
            f.write(out)
        print(f"{p}: {meta} -> {outp} ({len(out)//1024} KB)")
