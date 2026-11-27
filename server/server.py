import asyncio
import base64
import difflib
import hashlib
import hmac
import json
import os
import re
import shutil
import socket
import subprocess
import sys
import tempfile
import time
from typing import Optional

import anthropic as anthropic_sdk
from dotenv import load_dotenv
from fastapi import FastAPI, File, Form, UploadFile, WebSocket, WebSocketDisconnect
from fastapi.middleware.cors import CORSMiddleware
from fastapi.responses import JSONResponse, Response
from openai import AsyncOpenAI
from pydantic import BaseModel

import cropper
import rag as rag_module
import study_logging
from study_logging import study_log
import study_monitor

# ─────────────────────── Config ───────────────────────

load_dotenv()

# Both optional so a deployment can run on a domestic provider alone (see
# OPENAI_COMPAT_PROVIDERS below); a call through a keyless provider fails with a
# clear "needs X in server/.env" error instead of blocking startup.
OPENROUTER_API_KEY = os.environ.get("OPENROUTER_API_KEY", "")
ANTHROPIC_API_KEY  = os.environ.get("ANTHROPIC_API_KEY", "")
LM_STUDIO_BASE_URL = "http://localhost:1234/v1"

# Network ports. HTTP_PORT is where FastAPI serves. DISCOVERY_PORT is a tiny UDP listener that answers LAN
# broadcast probes from the Quest client with this PC's IP + HTTP_PORT, so a shipped APK auto-finds the server
# on the participant's home WiFi (remote deployment — the server has an unknown DHCP address). Both must match
# the Unity side (ServerConfig port / CompositionRoot discoveryPort). Env-overridable; open both in the firewall.
HTTP_PORT      = int(os.environ.get("HTTP_PORT", "8000"))
DISCOVERY_PORT = int(os.environ.get("DISCOVERY_PORT", "8001"))

# OpenAI-compatible endpoints of China-mainland model providers, for deployments where
# openrouter.ai blocks the region for Claude/GPT/Gemini and api.anthropic.com is unsupported
# (participant-home deployment). A provider is usable only when its key env is set in .env;
# clients are created lazily on first call. Select at runtime via
#   PUT /model/ {"name": "qwen3-vl-plus", "provider": "dashscope"}
# or at startup via the VLM_MODEL / VLM_PROVIDER env defaults.
OPENAI_COMPAT_PROVIDERS = {
    "openrouter": {"base_url": "https://openrouter.ai/api/v1",                      "key_env": "OPENROUTER_API_KEY"},
    "lm_studio":  {"base_url": LM_STUDIO_BASE_URL,                                  "key_env": None},
    "dashscope":  {"base_url": "https://dashscope.aliyuncs.com/compatible-mode/v1", "key_env": "DASHSCOPE_API_KEY"},   # 阿里云百炼 (Qwen3-VL…)
    "zhipu":      {"base_url": "https://open.bigmodel.cn/api/paas/v4",              "key_env": "ZHIPU_API_KEY"},       # 智谱开放平台 (GLM-4.6V…)
    "moonshot":   {"base_url": "https://api.moonshot.cn/v1",                        "key_env": "MOONSHOT_API_KEY"},    # 月之暗面 (Kimi K2.x)
    "volcengine": {"base_url": "https://ark.cn-beijing.volces.com/api/v3",          "key_env": "ARK_API_KEY"},         # 火山方舟 (Doubao/Seed)
    "stepfun":    {"base_url": "https://api.stepfun.com/v1",                        "key_env": "STEPFUN_API_KEY"},     # 阶跃星辰 (Step-3.x)
    "qianfan":    {"base_url": "https://qianfan.baidubce.com/v2",                   "key_env": "QIANFAN_API_KEY"},     # 百度千帆 (ERNIE-4.5-VL — 2026-07-04 verify champion)
    "lmuai":      {"base_url": "https://api.lmuai.com/v1",                          "key_env": "LMUAI_API_KEY"},       # third-party relay (GPT-5.5 etc.) — DEV/EXPLORATION ONLY: reverse pool, injects 6-10k tokens/req, ToS + participant-image privacy → NOT for the study
}

# Crop the composited capture down to the build region before sending it to the
# VLM (spends the API's downscale budget on the models, not the cluttered desk).
#   "off"       — send the full frame (legacy behavior)
#   "fixed"     — Method 4: crop to the head-locked ScreenshotViewfinder's calibrated
#                 rectangle (user frames the build in it), then paper-tighten inside.
#                 Rect read live from CROP_FIXED_FRAC / CROP_FIXED_RECT (see cropper.py).
#   "heuristic" — Method 1: gray-baseplate + colored-brick CV crop (no markers)
#   "aruco"     — Method 2: ArUco board markers (scaffold; falls back to heuristic)
#   "paper"     — Method 3: crop to the white paper the build sits on (falls back
#                 to heuristic)
CROP_METHOD = os.environ.get("CROP_METHOD", "heuristic")

# Valid crop methods. The active one (CROP_METHOD) can be changed at runtime via
# POST /crop-method — the Unity debug panel pushes the operator's selection here.
CROP_METHODS = ("off", "fixed", "heuristic", "aruco", "paper")

# Keep each verify's screenshot + its "<screenshot>_crop.jpg" on disk instead of
# deleting them after the VLM call. ON by default for crop debugging (inspect why a
# crop hit/missed). Set KEEP_CAPTURES=0 to restore the privacy auto-delete.
KEEP_CAPTURES = os.environ.get("KEEP_CAPTURES", "1").lower() not in ("0", "false", "no", "")

UPLOAD_DIR = "uploads"
os.makedirs(UPLOAD_DIR, exist_ok=True)

# Folder of FIXED test screenshots for the /debug/verify-placement endpoint, so the
# error-detection pipeline can be exercised without a headset. Drop reference frames
# here (or reuse kept captures in uploads/). Override with DEBUG_IMAGE_DIR.
DEBUG_IMAGE_DIR = os.environ.get("DEBUG_IMAGE_DIR", "debug_images")
os.makedirs(DEBUG_IMAGE_DIR, exist_ok=True)

# Capture the headset's composited view (passthrough + virtual content) by
# Max square resolution the metacam screenshot service will actually produce.
# metacam v197+ (2026-07) clamps requests PER-AXIS at 3840 wide × 2160 high (the
# 4K video frame), so the largest SQUARE it returns is 2160×2160 — anything bigger
# silently comes back 16:9 3840×2160, breaking the square-frame geometry the
# viewfinder + CROP_FIXED calibration assume. Probed on-device 2026-07-04
# (2160²→2160², 3072²→3072×2160, 4096²/8128²→3840×2160). Pre-197 allowed 8128².
METACAM_MAX_SCREENSHOT = 2160

# After a /capture-screenshot stores a sharp metacam frame, the Meta SDK's LlmAgent
# often auto-captures a low-res passthrough frame and POSTs it to /upload-image,
# OVERWRITING the metacam in the shared verify slot (the cropper/VLM then sees the
# blurry frame → crops fall back to {'method': 'full'}). Within this window after a
# capture, a passthrough auto-upload is saved to disk but NOT allowed to take over
# the verify slot, so verification always runs on the sharp metacam screenshot.
METACAM_PRIORITY_WINDOW = 12.0  # seconds

# triggering HorizonOS's own metacam screenshot service over adb — the same
# privileged path MQDH/hzdb use, but with plain adb so no MQDH install is
# needed. Requires developer mode + adb. Override ADB_PATH / pin ADB_DEVICE.
ADB_PATH   = os.environ.get(
    "ADB_PATH",
    r"C:\Program Files\Meta Quest Developer Hub\resources\bin\adb.exe"
    if os.name == "nt"
    else "/Applications/Meta Quest Developer Hub.app/Contents/Resources/bin/adb",
)
ADB_DEVICE      = os.environ.get("ADB_DEVICE", "")   # empty = auto-pick the single attached device (see .env)
SCREENSHOT_DIR  = "/sdcard/Oculus/Screenshots/"

# ─────────────────────── State ───────────────────────

state: dict = {
    "current_step":     1,
    "sub_step":         [],           # within-submodel sub-step path (1-based per nesting level); advisory —
                                       # coordinates/instructions/verify stay per top-level current_step
    "lego_model":       "car_easy",   # active LEGO model id (selects coordinates + RAG collection)
    "model":            {"name": os.environ.get("VLM_MODEL", "ernie-4.5-turbo-vl"),
                         "provider": os.environ.get("VLM_PROVIDER", "qianfan")},
    "last_image_bytes": None,
    "last_image_mime":  "image/jpeg",
    "last_image_fname": None,
    "metacam_priority_ts": 0.0,   # time.time() of the last /capture-screenshot
    "pending_cleanup":  [],       # extra files (e.g. superseded passthrough) to delete on WS cleanup
    "upload_stats":     {"total": 0, "successful": 0, "failed": 0, "total_bytes": 0},
}

# ─────────────────────── Stored Coordinates ───────────────────────
#
# Per-piece representative coordinates are a property of the (fixed) GLB model —
# the top-most +Y mesh vertex of each piece in step-local space — so they never
# change at runtime. Instead of the Unity client re-uploading them before every
# placement check, they are exported ONCE (POST /coordinates/store, run from the
# Unity "Export All Step Coordinates" context menu) into coordinates.json and
# loaded here. Regenerate the file whenever the model geometry changes.

COORDINATES_PATH = os.path.join(os.path.dirname(__file__), "coordinates.json")
_stored_coordinates: dict[int, list[dict]] = {}
# The file the currently-loaded coordinates came from / will be written back to. Set by
# load_coordinates so /coordinates/store targets the active model and never clobbers another's file.
_active_coords_path: str = COORDINATES_PATH


def _coords_path(model_id: Optional[str]) -> str:
    """Coordinates file for a model id. Default/None/'car_easy' → the existing coordinates.json
    (zero migration); other models → coordinates_<model_id>.json."""
    if model_id in (None, "", "car_easy"):
        return COORDINATES_PATH
    return os.path.join(os.path.dirname(__file__), f"coordinates_{model_id}.json")


def load_coordinates(model_id: Optional[str] = None) -> int:
    """(Re)load a model's coordinates into memory and track the active file. A missing file is not an
    error — an unauthored model just has no coordinates (verify degrades gracefully). Returns step count."""
    global _stored_coordinates, _active_coords_path
    _active_coords_path = _coords_path(model_id)
    name = os.path.basename(_active_coords_path)
    try:
        with open(_active_coords_path, "r", encoding="utf-8") as f:
            data = json.load(f)
        _stored_coordinates = {
            int(s["step"]): s.get("pieces", []) for s in data.get("steps", [])
        }
        print(f"[Coords] loaded {len(_stored_coordinates)} steps from {name}")
    except FileNotFoundError:
        _stored_coordinates = {}
        print(f"[Coords] {name} not found — run the Unity export for this model to create it")
    except Exception as e:
        _stored_coordinates = {}
        print(f"[Coords] failed to load {name}: {e}")
    return len(_stored_coordinates)


def get_step_coordinates(step_num: int) -> list[dict]:
    """The stored representative coordinates for a step, or [] if none."""
    return _stored_coordinates.get(int(step_num), [])


load_coordinates()

# ─────────────────────── API Clients ───────────────────────

openrouter_client = (AsyncOpenAI(api_key=OPENROUTER_API_KEY,
                                 base_url="https://openrouter.ai/api/v1")
                     if OPENROUTER_API_KEY else None)

lm_studio_client = AsyncOpenAI(
    api_key="lm-studio",
    base_url=LM_STUDIO_BASE_URL,
)

_openai_compat_clients: dict[str, AsyncOpenAI] = {
    "lm_studio": lm_studio_client,
}
if openrouter_client is not None:
    _openai_compat_clients["openrouter"] = openrouter_client


def get_openai_compat_client(provider: str) -> AsyncOpenAI:
    """Lazily-built AsyncOpenAI client for any OPENAI_COMPAT_PROVIDERS entry. Raises a
    clear error (surfaced as chat feedback) when the provider is unknown or its key
    env isn't set, instead of a confusing 401 from the endpoint."""
    client = _openai_compat_clients.get(provider)
    if client is not None:
        return client
    spec = OPENAI_COMPAT_PROVIDERS.get(provider)
    if spec is None:
        raise ValueError(f"unknown provider '{provider}' — expected one of "
                         f"{sorted(OPENAI_COMPAT_PROVIDERS)} or 'anthropic'")
    key = os.environ.get(spec["key_env"]) if spec["key_env"] else "local"
    if not key:
        raise ValueError(f"provider '{provider}' needs {spec['key_env']} in server/.env")
    client = AsyncOpenAI(api_key=key, base_url=spec["base_url"])
    _openai_compat_clients[provider] = client
    return client

# ─────────────────────── App ───────────────────────

app = FastAPI(title="Lego Assembly VLM Server")

app.add_middleware(
    CORSMiddleware,
    allow_origins=["*"],
    allow_methods=["*"],
    allow_headers=["*"],
)

# ─────────────────────── Prompts ───────────────────────

# Free-form chat prompt — the 'chat' intent (assembly Q&A). Spoken answer, no JSON, no
# forced photo. (Command intents never reach a model; verify uses the placement prompts.)
CHAT_PROMPT_TEMPLATE = """You are a friendly LEGO assembly assistant helping a user build in AR.
The user is currently on Step {step_num}. For context, that step's instructions are:
{instructions}

Answer the user's question conversationally and concisely (1-3 sentences), in the user's own
language. This is a SPOKEN assistant: reply in plain text only — no markdown, no lists, no JSON."""

# Verification prompt (thesis A.3.2) — single composited screenshot, no reference image
VERIFICATION_PROMPT_TEMPLATE = """You are a LEGO assembly verification expert.
Your task is to determine if the user's physical LEGO build matches the target design for Step {step_num}.

Step {step_num} instructions:
{instructions}

Image provided (ONE screenshot from the user's AR app, showing TWO models SIDE BY SIDE):
- One side is the CORRECT virtual target model, rendered by the app — treat it as the
  ground truth for this step.
- The other side is the user's ACTUAL physical LEGO build, seen through the headset's
  passthrough camera.

ANALYSIS APPROACH:
1. Study the virtual target model to understand the correct assembly for this step.
2. Examine the physical build for structural elements, piece placement and connections.
3. The two models may be drawn at slightly different orientations — compare structure
   relative to the build, not by absolute camera angle.
4. IGNORE COLOR: the physical bricks are frequently different colors than the virtual
   render. Judge each piece ONLY by its shape, stud count (size), orientation and position
   relative to the rest of the build — never flag a piece, and never pass/fail the step,
   based on color differences.

PASS CONDITIONS (step_complete: true):
- User's assembly shows the same structure as the reference
- All required pieces are in correct positions (be flexible with photo angles)
- Pieces appear properly connected and stable
- 75%+ confidence that assembly is structurally correct

FAIL CONDITIONS (step_complete: false):
- Required pieces are absent or incorrectly placed
- Assembly doesn't match the target design
- Photos are too blurry/dark to verify

RESPONSE REQUIREMENTS:
- Tone: Encouraging and constructive
- Length: Maximum 100 words
- Clearly identify missing pieces or connections if incomplete
- No emojis

Respond ONLY with this JSON:
{{
  "step_complete": true/false,
  "missing_pieces": ["..."],
  "required_actions": ["..."],
  "confidence": <1-10>,
  "feedback": "spoken response to user"
}}"""


# Placement-verification prompt (coordinate-aware) — used when the client uploads
# per-piece coordinates via /coordinates before a compare. The model must locate
# any MISPLACED piece and report where it actually sits by CHOOSING a coordinate
# from the provided list (a misplaced piece occupies another piece's slot), so the
# Unity client can reproduce the wrong placement and animate the piece home.
PLACEMENT_VERIFICATION_PROMPT_TEMPLATE = """You are a LEGO assembly placement-verification expert.
Your task is to determine, for Step {step_num}, whether any piece in the user's physical
LEGO build has been placed in the WRONG location.

Step {step_num} instructions:
{instructions}

Image provided (ONE screenshot from the user's AR app, showing TWO models SIDE BY SIDE):
- One side is the CORRECT virtual target model, rendered by the app — treat it as the
  ground truth for where every piece belongs. Each piece in this virtual model has a BOLD
  NUMERIC ID floating over it; that number is the piece's "id" in the coordinate list below.
  This virtual model also carries a small COLORED 3-ARROW GIZMO (red, green, blue arrows) at
  its center that marks the coordinate axes IN THE IMAGE — read all directions from it (see
  COORDINATE SYSTEM below). The gizmo is drawn ONLY on the virtual model.
- The other side is the user's ACTUAL physical LEGO build, seen through the headset's
  passthrough camera. The physical build has NO id labels and NO gizmo.

CRITICAL — IGNORE COLOR: the physical bricks are frequently DIFFERENT colors from the
virtual render (a piece shown yellow in the target may be orange in the build, blue may be
gray, etc.). Color is NOT a correctness signal and NOT a reliable way to match pieces.
Match and judge pieces ONLY by their shape, stud count (size), orientation, and position
RELATIVE to the rest of the build. Never report a piece as wrong just because its color
differs from the target, and never let a color difference stop you from deciding whether a
piece sits in the right place.
Your job is to compare the physical build against the virtual target and find any piece
sitting in the wrong location.

Pieces in this step and their CORRECT coordinates (step-local space).
Each coordinate marks the CENTER (centroid) of that piece, which stays the same
no matter how the piece is rotated:
{coord_list}

COORDINATE SYSTEM — READ EVERY DIRECTION FROM THE GIZMO, NOT FROM THE CAMERA ANGLE. The
virtual target carries a 3-ARROW COLOR GIZMO at the build's center: one RED, one GREEN, one
BLUE arrow. Each arrow is one axis; the ARROWHEAD points along it, and the SIGN of each axis
is FIXED as follows — follow this exactly, it is the whole purpose of the gizmo:
- RED arrow = x (LEFT-RIGHT, the short width axis). The red ARROWHEAD points toward +x
  (POSITIVE x); the opposite way is -x. Left and right sides mirror across x≈0.
- GREEN arrow = y (FRONT-BACK, the long length axis). The green ARROWHEAD points toward -y
  (NEGATIVE y); the opposite way is +y. A piece shifted the way the green arrow POINTS has a
  MORE NEGATIVE y than its slot.
- BLUE arrow = z (UP-DOWN, the vertical / stud axis a piece rotates about). The blue ARROWHEAD
  points toward -z (NEGATIVE z); the opposite way is +z. Pieces in the same layer share nearly
  the same z; change z ONLY if a piece clearly sits on a different level, otherwise keep
  z = its correct_coord.
The gizmo is on the VIRTUAL model only. To read a direction on the PHYSICAL build, first align
the physical build with the virtual model in your mind (match a shared landmark), then apply
the SAME three arrow directions to it.
- SCALE: about 20 coordinate units = one stud pitch along x or y (one stud row/column over);
  about 8 units = one plate of height, 24 units = one brick, along z. These units match the
  coordinates listed above.
Turn an observed offset into numbers with the arrows + this scale. Example: a piece sitting ~2
stud rows in the GREEN-ARROWHEAD direction from where it belongs is about -40 on y (green = -y);
~1 stud in the RED-ARROWHEAD direction is about +20 on x. Then CROSS-CHECK against the listed
coordinates — they are exact same-space anchors. Writing wrong_coord equal to correct_coord on
an axis is a POSITIVE claim that the piece is not shifted along that axis; only do that when you
truly see no shift there.

ANALYSIS APPROACH (do these in order; never skip a measurement):
1. SPOT THE FAULT. Compare the physical build to the virtual target and find each piece whose
   CENTER is shifted from its slot, OR whose ROTATION is off, OR both. Those are the pieces you
   will report. Center error and rotation error are SEPARATE independent faults — a piece may
   have one, the other, or both; never let one hide the other. Also note any piece that is
   entirely ABSENT from the physical build — that is a MISSING piece, reported in
   "missing_pieces" (see COMPLETENESS CHECK below), never as a misplaced piece.
2. PIN THE ID — do this BEFORE any measurement and treat it as the authoritative key. For each
   faulty piece, read the BOLD FLOATING ID NUMBER over that SAME piece in the virtual target;
   that number is its piece_id. Then take piece_name and correct_coord FROM that id's row in
   the list above — never choose them independently of the id. Two pieces that look identical
   (e.g. two same-size plates) can be told apart ONLY by this id plus their position relative
   to the rest of the build — match the physical piece to the id by position, not by color.
3. DIRECTION (use the GIZMO). Decide which gizmo arrow direction(s) the piece's center is
   shifted toward — along or opposite the red / green / blue arrowheads (see COORDINATE
   SYSTEM) — and write that in the piece's "observations".
4. CENTER + ROTATION. From step 3's arrow directions and the ~20-units-per-stud scale, estimate
   the piece's actual CENTER as wrong_coord (cross-check against the listed coordinates as
   anchors). SEPARATELY estimate the ROTATION as the nearest quarter-turn about the vertical
   (blue) axis. The two are independent — a piece may be shifted, rotated, or both.
5. ATTACH TO THE ID. Report wrong_coord and rotation_error_deg under the EXACT piece_id from
   step 2, with the piece_name and correct_coord from that same id's row. Before finalizing,
   re-check that piece_id, piece_name and correct_coord all come from ONE row of the list, and
   that you have not swapped two pieces.
The two models may be drawn at slightly different camera angles — judge center and rotation
RELATIVE to the rest of the build, not by absolute screen position.

RULES FOR REPORTING A MISPLACED PIECE:
- "observations" = FILL THIS FIRST, before any coordinate. In one or two sentences describe,
  in plain spatial words, where the piece's CENTER actually sits and how it is turned: which
  stud row/column it occupies, which edge or part it abuts, how many studs and toward WHICH
  GIZMO ARROW (red/green/blue, and whether along or opposite the arrowhead) it sits from where
  it belongs, and the quarter-turn you see. DERIVE
  wrong_coord and rotation_error_deg below FROM this description — never jump straight to the
  numbers, and never leave this empty.
- "piece_id" = the BOLD FLOATING NUMBER shown over the misplaced piece in the virtual model;
  this is the AUTHORITATIVE key (the client moves exactly this id's object). "piece_name" and
  "correct_coord" MUST be the values from THAT id's row in the list — never report a name or
  coordinate that belongs to a different id. When two pieces look identical, the id is the ONLY
  thing that distinguishes them, so confirm you read the number off the piece you actually mean
  (cross-check by its position relative to the build, e.g. which gizmo-arrow side it sits on).
- "correct_coord" = that piece's own coordinate (center) from the list above.
- "wrong_coord"   = the ACTUAL CENTER you estimated in approach step 3, in the SAME
  step-local coordinate space as the list. ALWAYS report your genuine centroid estimate
  here, whether or not the piece is also rotated — never copy correct_coord as a shortcut.
  Report a value equal to correct_coord ONLY when you actually estimate the center to sit
  there. Calibrate using the listed coordinates as reference anchors (origin, scale, axes).
  If the center sits exactly in another listed piece's slot, use that slot's coordinate;
  otherwise estimate the real center — it need NOT come from the list.
- "rotation_error_deg" = the ACTUAL ROTATION you estimated in approach step 4: how far the
  physical piece is turned about the vertical (stud) axis relative to the correct
  orientation in the virtual target, as ONE of exactly these four values: 0, 90, 180, or 270
  (counter-clockwise, viewed from above). Estimate this INDEPENDENTLY of wrong_coord. Pick
  the single closest quarter-turn — never an in-between angle. Use 0 only when the
  orientation genuinely looks correct; if you cannot tell the orientation, use 0.
- BOTH faults at once: a piece that is shifted AND rotated must report a wrong_coord that
  differs from correct_coord AND a nonzero rotation_error_deg. Fill the two fields
  independently — a nonzero rotation never forces wrong_coord to equal correct_coord, and a
  shifted center never forces rotation_error_deg to 0.
- A piece counts as correct only when its center is right AND its orientation is right; if
  either is off, report it. If every piece passes BOTH checks, return an empty "wrong_pieces"
  list.

COMPLETENESS CHECK (run this IN ADDITION to the misplacement analysis — the step must pass BOTH):
- MISSING pieces: a piece that exists in the virtual target (it carries a floating id) but is
  entirely ABSENT from the physical build is MISSING. List it in "missing_pieces" by its id and
  name from the coordinate list. Never put an absent piece in "wrong_pieces" and never invent a
  wrong_coord for it.
- STRUCTURE: the physical build must show the same overall structure as the virtual target —
  every piece properly connected and fully seated, the assembly stable (be flexible with photo
  angles; judge structure relative to the build, not by absolute camera angle).
- VISIBILITY: if the image is too blurry or dark to judge, or either model is not clearly in
  view, do not guess — lower "confidence", say what you could not see in "feedback", and put a
  re-capture request in "required_actions".
The step is correct ONLY when no piece is misplaced (center AND rotation both right), no
required piece is missing, and the overall structure matches the target.

RESPONSE REQUIREMENTS:
- Tone: Encouraging and constructive. Max 100 words for feedback. No emojis.

Respond ONLY with this JSON:
{{
  "wrong_pieces": [
    {{"observations": "<where the center sits and how it is turned — in studs / edges / front-back, written BEFORE the numbers>",
      "piece_id": <int>, "piece_name": "<name>",
      "correct_coord": [x, y, z], "wrong_coord": [x, y, z],
      "rotation_error_deg": <0|90|180|270>}}
  ],
  "missing_pieces": ["..."],
  "required_actions": ["..."],
  "confidence": <1-10>,
  "feedback": "spoken response to user"
}}"""


# Production placement prompt — SKEPTICAL PER-PIECE AUDIT (replaces the earlier "lean"
# prompt). The lean prompt RUBBER-STAMPED: on a 6-image eval of deliberately-wrong builds
# it returned empty wrong_pieces at confidence 7-8 on ALL six (0/6), describing the virtual
# target / instructions instead of auditing the real bricks — silently passing wrong builds.
# This version forces a per-piece "piece_checks" pass over the PHYSICAL build, frames the
# task as guilty-until-proven-correct, forbids instruction-parroting, and separates the
# shift-vs-rotation fault naming. On single-frame captures it stops the false-passes (verdicts
# fall to low confidence -> re-capture rather than a wrong PASS); the biggest accuracy lever,
# however, is feeding the virtual + physical as TWO angle-matched zoomed images (see
# verify_prompts/cand_audit_2img_v2.txt and verify_bench_2img.py) — single far-apart frames
# are perception-limited. See DEV_LOG / memory "placement_verify_optimization".
#
# Still STATIC + CACHEABLE: rules + orientation frame are identical every call (one Anthropic
# prompt-cache block); the per-step data (step / instructions / coords) is the user message.
# The head is model-agnostic except for two spots: the wrong-END example in the SHIFT rule
# ({wrong_end}) and the trailing DIRECTIONS+SCALE paragraph (landmarks + gizmo axis meanings +
# which coordinate axis is vertical), which differ per LEGO model — see PLACEMENT_MODEL_BLOCKS.
PLACEMENT_RULES_HEAD_TEMPLATE = """You are a LEGO AR placement-verification expert. ONE screenshot shows TWO LEGO models side by side on the same gray baseplate:
- VIRTUAL TARGET = the correct reference rendered by the app. Each piece belonging to THIS step carries a BOLD FLOATING NUMERIC ID. A small COLORED 3-ARROW GIZMO is also drawn — but it may be small and is often OFF TO ONE SIDE or near a corner, NOT necessarily on the build, so do not rely on it being centered. The floating IDs and the gizmo appear ONLY on the virtual target.
- PHYSICAL BUILD = the user's real bricks (NO floating IDs, NO gizmo). THIS is the build you are grading. It may be MORE complete than the virtual target (extra pieces from later steps) and is usually photographed at a different angle/scale.

YOUR JOB: find every piece in the PHYSICAL build that, compared with the virtual target, is mis-rotated, shifted to the wrong center, or missing. The physical build often contains a deliberately introduced fault — a piece turned 90 or 180 degrees, or slid one or more studs (sometimes onto the wrong END of the car). Treat the build as GUILTY-UNTIL-PROVEN-CORRECT: assume a fault may be present and prove each piece right by looking at the actual bricks, not by trusting the overall shape. Flag ONLY what you can actually SEE deviate.

ANTI-SHORTCUT RULES (the most common failure is to glance, see a plausible car, and pass it — DO NOT do this):
- The step instructions and the virtual target describe the CORRECT state. NEVER conclude a piece is fine merely because the instructions say so or the build "looks like a car". Your task is to catch where the PHYSICAL bricks DEVIATE from the target.
- Inspect the PHYSICAL build directly, piece by piece. Match each ID's piece by SHAPE / STUD COUNT / its place in the build — NOT by color (physical colors frequently differ from the render; never pass or fail on color).
- SYMMETRIC PAIRS (the #1 cause of false flags): many steps add a mirror-image left/right pair. Judge EACH piece of the pair ON ITS OWN against the target. It is normal and correct for ONLY ONE of a pair to be wrong — when you find one wrong, that is NOT evidence its partner is wrong. Before flagging the second piece of a pair, state explicitly what YOU SEE deviate on that specific piece; if you cannot, mark it ok. Never flag both just because they look alike or "to be safe".

HOW TO NAME THE FAULT (most mistakes happen here — follow exactly):
- SHIFT (wrong center): the piece sits in a different SPOT than the target — a different section, the wrong END of the car ({wrong_end}), or 1+ studs over. Set rotation_error_deg = 0 (unless it is ALSO turned) and report wrong_coord where you actually see the piece. Being on the wrong end is a SHIFT, NOT a rotation.
- ROTATE 90/270: the piece's LONG AXIS points a different way than in the target (lengthwise / front-back vs crosswise / left-right). Only a long, rectangular piece shows this.
- ROTATE 180: a SLOPE / WEDGE / asymmetric piece whose sloped face or feature points the OPPOSITE way. A flat symmetric piece that merely moved is SHIFTED, not rotated.
- CENTER and ROTATION are INDEPENDENT — check BOTH for every piece, every time.
- DECISION GATE (apply before writing rotation_error_deg): does the piece's LONG AXIS point the SAME way as in the target (both lengthwise, or both crosswise)? If YES, rotation_error_deg MUST be 0 — any wrongness is a SHIFT, not a rotation. Only set 90/270 when the long axis genuinely turned a quarter, and 180 only for a slope/asymmetric feature that faces the opposite way. A piece that is merely in the wrong place or on the wrong END is SHIFTED with rotation_error_deg = 0."""

# Per-LEGO-model text for the placement head. `wrong_end` fills the SHIFT rule's example;
# `directions_scale` is the trailing DIRECTIONS+SCALE paragraph. The two models' coordinate
# frames DIFFER (60399: y=length/+y=front, z=vertical; 77243: z=length/+z=front(nose),
# y=vertical) so the gizmo-arrow meanings and the vertical axis are per-model.
# NOTE: gizmo arrow signs user-confirmed 2026-07-04 for BOTH models: the arrows point along
# the POSITIVE coordinate axes (red=+x, green=+y, blue=+z), matching the piece-coordinate
# frame directly. (Supersedes car_easy's older empirical red=+x/green=-y/blue=-z calibration —
# the gizmo has changed since.)
PLACEMENT_MODEL_BLOCKS = {
    "car_easy": {
        "wrong_end": "front near the steering wheel vs rear at the wing",
        "directions_scale": (
            "DIRECTIONS: judge front/back/left/right from the model's own LANDMARKS, not the camera — the front is the narrow steering-wheel end, the back is the rear-wing end; left/right are the long sides with the axle pegs (see ORIENTATION FRAME). To read a direction on the PHYSICAL build, mentally align it onto the virtual target by matching a shared landmark (e.g. the steering wheel = front), then compare. The GIZMO, WHEN clearly legible, confirms the axes (signs FIXED): red arrowhead = +x (left-right / width), green arrowhead = +y (front-back / length, pointing toward the FRONT / steering-wheel end), blue arrowhead = +z (pointing UP; the vertical spin axis). But the gizmo is often tiny or off in a corner — if you cannot read its arrows, rely on the landmarks above; do NOT invent a direction from an unreadable gizmo. Same layer = ~same z.\n"
            "SCALE (same units as the coordinate list in the user message): ~20 units = 1 stud pitch (x or y); ~8 units = 1 plate, ~24 units = 1 brick (z)."
        ),
    },
    "car_hard": {
        "wrong_end": "front at the pointed nose with the flat front wing vs rear at the rear wing",
        "directions_scale": (
            "DIRECTIONS: judge front/back/left/right from the model's own LANDMARKS, not the camera — the front is the pointed NOSE end carrying the flat front wing, the back is the REAR-WING end; the black HALO hoop arcs over the cockpit opening in the rear half; left/right are the long sidepod sides (see ORIENTATION FRAME). To read a direction on the PHYSICAL build, mentally align it onto the virtual target by matching a shared landmark (e.g. the nose/front wing = front, the halo = cockpit), then compare. The GIZMO, WHEN clearly legible, confirms the axes (signs FIXED): red arrowhead = +x (left-right / width), green arrowhead = +y (pointing UP; the vertical spin axis), blue arrowhead = +z (front-back / length, pointing toward the NOSE / front). But the gizmo is often tiny or off in a corner — if you cannot read its arrows, rely on the landmarks above; do NOT invent a direction from an unreadable gizmo. Same layer = ~same y.\n"
            "SCALE (same units as the coordinate list in the user message): ~20 units = 1 stud pitch (x or z); ~8 units = 1 plate, ~24 units = 1 brick (y)."
        ),
    },
}

# Tail holds the mandatory per-piece procedure + JSON schema. Plain string (NOT a .format
# template) so the JSON braces stay single — per-step data is injected via the user message.
PLACEMENT_RULES_TAIL = """MANDATORY PROCEDURE — produce one "piece_checks" entry for EVERY id in the coordinate list BEFORE naming any wrong piece. For each id:
1. LOCATE the piece in the PHYSICAL build (state what part of the build it sits on).
2. ORIENTATION: does its long axis run lengthwise (front-back) or crosswise (left-right)? If a slope/wedge, which way does it face? Compare to the target's piece with that id. (long axis flipped = rotated 90; slope/feature facing opposite = rotated 180)
3. POSITION: which section/end it occupies vs the target. Wrong end, or 1+ studs off = shifted.
4. VERDICT: ok | rotated | shifted | missing, with rotation_error_deg (0/90/180/270 CCW about the vertical axis) and, if shifted, the estimated center (wrong_coord) from the gizmo arrows + scale, anchored to the listed coords.

Then every id whose verdict is rotated/shifted goes in "wrong_pieces"; every absent id in "missing_pieces" (id + name), NEVER in wrong_pieces (and never invent a wrong_coord for it). If — after genuinely checking each piece — all are correct in BOTH orientation and center, return an empty "wrong_pieces" list.

For each wrong piece: "piece_id" = the FLOATING NUMBER over it (the authoritative key the client moves); take "piece_name" and "correct_coord" from THAT id's row in the list; "wrong_coord" = your genuine center estimate (equals correct_coord ONLY if the center truly is not shifted); "rotation_error_deg" = the independent quarter-turn.

CONFIDENCE: be honest and self-critical. Use HIGH confidence (8-10) ONLY if you could clearly see and measure each physical piece. If the physical build is small, blurry, or steeply angled and you are guessing, use LOW confidence (<=4), say what you could not see in "feedback", and request a closer capture in "required_actions" — do NOT pass the step by default when you cannot actually see it.

Tone: encouraging, constructive. feedback short (<= ~50 words), no emojis. confidence is 1-10.

Respond ONLY with this JSON:
{
  "piece_checks": [
    {"id": <int>, "orientation": "<lengthwise|crosswise|slope-facing-... vs target>", "position": "<where it sits vs target>", "verdict": "ok|rotated|shifted|missing", "rotation_error_deg": <0|90|180|270>}
  ],
  "wrong_pieces": [
    {"piece_id": <int>, "piece_name": "<name>",
     "correct_coord": [x, y, z], "wrong_coord": [x, y, z],
     "rotation_error_deg": <0|90|180|270>}
  ],
  "missing_pieces": ["..."],
  "required_actions": ["..."],
  "confidence": <1-10>,
  "feedback": "spoken response to user"
}"""


def build_static_placement_system() -> str:
    """
    The fully-static placement system prompt = rules + the shared orientation frame + the
    JSON schema. Identical across all steps and users for a given LEGO model (rules head,
    landmarks/axes block and orientation frame are all fixed per model), so it is the
    prompt-cache key. Built fresh per call but byte-stable per model, so it caches.
    """
    blk = PLACEMENT_MODEL_BLOCKS.get(state.get("lego_model")) or PLACEMENT_MODEL_BLOCKS["car_easy"]
    head = (PLACEMENT_RULES_HEAD_TEMPLATE.format(wrong_end=blk["wrong_end"])
            + "\n\n" + blk["directions_scale"])
    orient = rag_module.get_orientation_frame()
    parts = [head]
    if orient:
        parts.append(
            "ORIENTATION FRAME (how front/back/left/right are defined for this model):\n"
            + orient
        )
    parts.append(PLACEMENT_RULES_TAIL)
    return "\n\n".join(parts)


def build_step_data_block(step_num: int, instructions: str, coord_list: str,
                          user_text: str) -> str:
    """The per-step VARIABLE half (goes in the user turn, NOT the cached system)."""
    return (
        f"Current step: Step {step_num}.\n"
        f"Step instructions:\n{instructions}\n\n"
        f"Piece coordinate list (id, name, correct center) for this step:\n{coord_list}\n\n"
        f"Task: {user_text or 'verify placement'}"
    )


# ─────────────────────── Intent Classification ───────────────────────

# Canonical control actions the Unity client can execute locally — NO model is ever called
# for these (the whole point of the command intent).
COMMAND_ACTIONS = {
    "next", "prev", "zoom in", "zoom out",
    "rotate left", "rotate right", "toggle ids", "current step",
}

# Whole-utterance alias table (thesis A.3.1, evolved): an exact normalized match here is a
# command, dispatched with ZERO model latency. Anything not in the table falls through to the
# small classifier model. Keys are normalized (lowercase, alpha-only, single-spaced).
COMMAND_ALIASES: dict[str, str] = {
    # next
    "next": "next", "next step": "next", "go next": "next", "forward": "next",
    "go forward": "next", "go on": "next", "proceed": "next", "continue": "next",
    # prev
    "previous": "prev", "previous step": "prev", "prev": "prev", "go back": "prev",
    "back": "prev", "last step": "prev", "go previous": "prev",
    # zoom
    "zoom in": "zoom in", "zoom out": "zoom out", "enlarge": "zoom in",
    "bigger": "zoom in", "make it bigger": "zoom in", "shrink": "zoom out",
    "smaller": "zoom out", "make it smaller": "zoom out",
    # rotate
    "rotate left": "rotate left", "rotate right": "rotate right",
    "turn left": "rotate left", "turn right": "rotate right",
    "spin left": "rotate left", "spin right": "rotate right", "rotate": "rotate right",
    # piece-id labels
    "show ids": "toggle ids", "hide ids": "toggle ids", "toggle ids": "toggle ids",
    "show id": "toggle ids", "show numbers": "toggle ids", "show labels": "toggle ids",
    "ids": "toggle ids",
    # repeat / show current step
    "current step": "current step", "repeat": "current step", "again": "current step",
    "show again": "current step", "highlight": "current step",
    "show current step": "current step",
}

# Small, fast, accurate model for intent classification (never the heavy VLM). Independent of
# the active VLM provider — override with CLASSIFIER_MODEL / CLASSIFIER_PROVIDER (the latter
# for deployments where OpenRouter itself is unreachable, e.g. China mainland).
CLASSIFIER_MODEL    = os.environ.get("CLASSIFIER_MODEL", "qwen3-30b-a3b-instruct-2507")
CLASSIFIER_PROVIDER = os.environ.get("CLASSIFIER_PROVIDER", "dashscope")

CLASSIFY_SYSTEM = """You classify ONE user utterance from a LEGO AR assembly assistant into exactly one intent. Reply with ONLY compact JSON — no prose, no markdown.

Classify by INTENT, not by keywords. Decide what the user WANTS to happen.

Intents:
- "command": an IMPERATIVE telling the app to act on the virtual model NOW — next/previous step, rotate the view, zoom in/out, toggle piece-id labels, or repeat/show the current step. For a command ALSO return "action", one of:
  "next","prev","zoom in","zoom out","rotate left","rotate right","toggle ids","current step".
- "verify": the user wants to confirm whether their PHYSICAL build is correct / matches the current step (e.g. "is this right?", "check my build", "did I place it correctly", "verify this").
- "chat": anything else — a question, a request for information/advice, or free-form talk needing a spoken answer (e.g. "what piece is this?", "why does it go there?", "how many steps are left?").

CRITICAL: a control word (next, back, rotate, zoom, check…) appearing INSIDE A QUESTION does NOT make it a command. A question or request for information is "chat" (unless it asks whether the build is correct → "verify"). Imperatives are commands; questions are not.

Schema: {"category":"command|verify|chat","action":"<action, ONLY when category=command>"}
Examples:
"next step" => {"category":"command","action":"next"}
"turn it to the right" => {"category":"command","action":"rotate right"}
"show the piece numbers" => {"category":"command","action":"toggle ids"}
"is my build correct?" => {"category":"verify"}
"what color is the long brick?" => {"category":"chat"}
"what comes next?" => {"category":"chat"}
"how do I rotate this?" => {"category":"chat"}
"should I check this now?" => {"category":"chat"}"""


def _normalize_utterance(text: str) -> str:
    """Lowercase, drop punctuation/digits, collapse whitespace, strip polite lead/trail — so
    'Next, please!' and 'next' map to the same alias key."""
    t = (text or "").strip().lower()
    t = re.sub(r"[^a-z\s]", " ", t)                       # drop punctuation/digits first…
    t = re.sub(r"\s+", " ", t).strip()
    t = re.sub(r"^(please|hey|ok|okay|now)\s+", "", t)    # …so 'Next, please!' → 'next'
    t = re.sub(r"\s+(please|thanks|thank you)$", "", t)
    return t.strip()


def match_command_alias(text: str) -> Optional[str]:
    """Whole-utterance exact match against COMMAND_ALIASES → canonical action, else None.
    Whole-utterance (not substring) keeps 'what comes next?' out of the command bucket."""
    return COMMAND_ALIASES.get(_normalize_utterance(text))


async def classify_with_haiku(user_text: str) -> dict:
    """Fast intent classification via the small CLASSIFIER_MODEL. Returns
    {'category': 'command'|'verify'|'chat', 'action': <action, when command>}. Any error or
    unparseable reply degrades to 'chat' so the user still gets a response."""
    try:
        messages = [{"role": "system", "content": CLASSIFY_SYSTEM},
                    {"role": "user",   "content": user_text}]
        raw  = await call_openai_compat(CLASSIFIER_PROVIDER, CLASSIFIER_MODEL, messages,
                                        temperature=0.0, max_tokens=40)
        data = parse_json_response(raw)
    except Exception as e:
        print(f"[Classify] {CLASSIFIER_MODEL} error: {e} — defaulting to chat")
        return {"category": "chat"}
    category = data.get("category")
    if category not in ("command", "verify", "chat"):
        return {"category": "chat"}
    if category == "command":
        action = data.get("action")
        if action not in COMMAND_ACTIONS:
            action = map_text_to_message_type(user_text)
        return {"category": "command", "action": action}
    return {"category": category}


async def classify_message(user_text: str) -> dict:
    """Unified intent classifier shared by BOTH the text (WS) and voice (/transcribe) paths.
    Two-stage for latency: (1) a deterministic whole-utterance alias match dispatches common
    control phrases with zero model cost; (2) everything else goes to the small fast model —
    never the heavy VLM. Returns {'category', 'action'?, 'route', 'latency_ms'} (the last two
    are study-logging annotations: route 'alias'|'classifier' + classifier latency)."""
    text = (user_text or "").strip()
    if not text:
        return {"category": "command", "action": "current step",
                "route": "alias", "latency_ms": 0.0}
    action = match_command_alias(text)
    if action:
        return {"category": "command", "action": action,
                "route": "alias", "latency_ms": 0.0}
    t0 = time.perf_counter()
    result = await classify_with_haiku(text)
    result["route"]      = "classifier"
    result["latency_ms"] = (time.perf_counter() - t0) * 1000.0
    return result


def map_text_to_message_type(user_text: str) -> str:
    """Map natural language to a message_type for regular commands."""
    text_lower = user_text.lower()
    if any(w in text_lower for w in ["next", "forward", "proceed"]):
        return "next"
    if any(w in text_lower for w in ["prev", "previous", "back", "go back"]):
        return "prev"
    if any(p in text_lower for p in ["toggle ids", "show ids", "hide ids", "show id",
                                     "show number", "show label", "piece id"]):
        return "toggle ids"
    if "zoom in" in text_lower:
        return "zoom in"
    if "zoom out" in text_lower:
        return "zoom out"
    if "rotate left" in text_lower or "left" in text_lower:
        return "rotate left"
    if "rotate right" in text_lower or "right" in text_lower:
        return "rotate right"
    return "current step"


# Siri-style activation. In the client's always-on (Active) listening mode, only
# utterances that OPEN with this wake word are acted on. Override with WAKE_WORD
# (empty string disables wake-word detection server-side). Kept lowercase.
WAKE_WORD = os.environ.get("WAKE_WORD", "lego").strip().lower()

# Frequent faster-whisper mishearings of "lego" that should still wake the assistant.
WAKE_ALIASES = {"lego", "legos", "leggo", "lega", "legoland", "eggo",
                "nago", "lago", "leco", "letgo", "laygo", "legal", "thatgo"}

# Greeting fillers tolerated BEFORE the wake word ("hey lego, zoom in").
WAKE_FILLERS = {"hey", "hi", "hello", "ok", "okay", "oh", "so", "alright",
                "all", "right"}


def strip_wake_word(text: str) -> tuple[bool, str]:
    """
    Detect a leading wake word and return (wake_detected, command_text).

    Matches only at the START of the utterance (Siri-style "Hey Siri …"), so merely
    mentioning the word mid-sentence doesn't trigger it. Tolerates ASR noise via an
    alias set plus a fuzzy ratio. On a hit the wake word is stripped and the remaining
    text (the actual command, possibly empty for a bare "lego") is returned with its
    original casing; on a miss the original text comes back unchanged.
    """
    if not WAKE_WORD:
        return False, text
    stripped = (text or "").strip()
    tokens = re.findall(r"[a-z']+", stripped.lower())
    if not tokens:
        return False, text
    # Skip up to two leading greeting fillers ("hey lego …", "all right lego …").
    start = 0
    while start < 2 and start + 1 < len(tokens) and tokens[start] in WAKE_FILLERS:
        start += 1

    def matches(word: str) -> bool:
        return (word == WAKE_WORD or word in WAKE_ALIASES
                or difflib.SequenceMatcher(None, word, WAKE_WORD).ratio() >= 0.7)

    # Try the single token, then the next token fused in ("let go" → "letgo").
    if matches(tokens[start]):
        consumed = start + 1
    elif start + 1 < len(tokens) and matches(tokens[start] + tokens[start + 1]):
        consumed = start + 2
    else:
        return False, text
    # Drop the consumed word(s) (plus punctuation/whitespace), keep the command.
    remainder = stripped
    for _ in range(consumed):
        remainder = re.sub(r"^\W*[A-Za-z']+\W*", "", remainder, count=1)
    return True, remainder.strip()


async def detect_command(user_text: str) -> dict:
    """
    Classify a spoken utterance (voice path) into the unified intent + a single 'command'
    string the Unity client acts on. Mirrors the text path's classify_message exactly, so
    voice and chat behave identically:
      • command → the concrete action (next/prev/zoom .../toggle ids/current step) — client
        executes locally, no VLM.
      • verify  → command "check": client runs its capture + placement-verify flow.
      • chat    → command "chat": client forwards the transcript over the WS chat channel.
    Empty / unrecognised speech yields command "none". The 'intent' key carries the category.
    """
    text = (user_text or "").strip()
    if not text:
        return {"intent": "none", "message_type": "current step", "command": "none",
                "route": "alias", "classifier_latency_ms": 0.0}
    result   = await classify_message(text)
    category = result["category"]
    route    = result.get("route")
    cls_ms   = result.get("latency_ms")
    if category == "command":
        action = result.get("action") or "current step"
        return {"intent": "command", "message_type": action, "command": action,
                "route": route, "classifier_latency_ms": cls_ms}
    if category == "verify":
        return {"intent": "verify", "message_type": "check", "command": "check",
                "route": route, "classifier_latency_ms": cls_ms}
    return {"intent": "chat", "message_type": "chat", "command": "chat",
            "route": route, "classifier_latency_ms": cls_ms}


# ─────────────────────── Speech-to-Text (faster-whisper) ───────────────────────

# Lazily-loaded faster-whisper model (loads on first /transcribe call so the server
# still starts without the package / model present). The DEPLOYED DEVICE decides the
# model — see _resolve_whisper_config for the benchmark-backed rationale.
_whisper_model = None


def _cuda_available() -> bool:
    """True iff a CUDA device is visible to ctranslate2 (faster-whisper's backend)."""
    try:
        import ctranslate2
        return ctranslate2.get_cuda_device_count() > 0
    except Exception:
        return False


def _register_cuda_dlls() -> None:
    """ctranslate2 needs cuBLAS/cuDNN. The pip wheels (nvidia-cublas-cu12 /
    nvidia-cudnn-cu12) install them under site-packages/nvidia/*/bin but do NOT put
    them on PATH. Register those dirs. On Windows ct2's native loader honors PATH,
    NOT os.add_dll_directory — so the PATH-prepend is what actually makes it load.
    (Verified while building server/asr_bench.py.)"""
    if os.name != "nt":
        return
    try:
        import nvidia
        bins = []
        for base in list(getattr(nvidia, "__path__", [])):
            for sub in ("cublas", "cudnn"):
                d = os.path.join(base, sub, "bin")
                if os.path.isdir(d):
                    bins.append(d)
                    os.add_dll_directory(d)
        if bins:
            os.environ["PATH"] = os.pathsep.join(bins) + os.pathsep + os.environ.get("PATH", "")
    except Exception as e:
        print(f"[Whisper] CUDA dll register warning: {e}")


def _resolve_whisper_config() -> tuple[str, str, str]:
    """Pick (model, device, compute) — the DEPLOYED DEVICE decides the model.

    Benchmark-backed choice (2026-07-02; harness server/asr_bench.py, results in
    server/eval_logs/asr_results.md + asr_latency_cpu_vs_gpu.md, write-up in DEV_LOG):

      * CUDA present -> small.en on GPU (float16). FSC WER 2.54% @ ~195 ms p50.
        The transcript feeds BOTH the short-command path AND the full-sentence Q&A
        path (_handle_chat sends it VERBATIM to the VLM), so full-sentence WER
        matters — and on GPU small.en's low WER is free (~11x faster than CPU,
        every model <300 ms), so there is no accuracy-for-speed trade to make.
      * CPU only     -> base.en (int8). ~831 ms p50 @ 4.33% WER — the CPU knee:
        small.en on CPU is ~2.2 s (too slow to feel responsive), medium/distil are
        5-6 s. base.en trades a little accuracy for sub-second response when there
        is no GPU. (tiny.en is faster but 6.06% WER hurts the Q&A path.)

    Also established: Whisper >> non-Whisper (Vosk 9.5% WER) -> Whisper justified;
    English-only `.en` beats the old multilingual `small` default at equal cost.
    Any field is env-overridable: WHISPER_DEVICE / WHISPER_MODEL / WHISPER_COMPUTE."""
    device = os.environ.get("WHISPER_DEVICE") or ("cuda" if _cuda_available() else "cpu")
    model = os.environ.get("WHISPER_MODEL") or ("small.en" if device == "cuda" else "base.en")
    compute = os.environ.get("WHISPER_COMPUTE") or ("float16" if device == "cuda" else "int8")
    return model, device, compute


def _whisper_warmup(model) -> None:
    """Run one tiny transcribe so a broken CUDA env (missing cuBLAS/cuDNN) fails HERE,
    at load time, and can fall back to CPU — instead of silently on the user's first
    voice command (ct2 loads cuBLAS lazily at encode time, not at construction)."""
    import numpy as np
    segs, _ = model.transcribe(np.zeros(16000, dtype=np.float32), language="en", beam_size=1)
    for _ in segs:
        pass


def get_whisper_model():
    global _whisper_model
    if _whisper_model is not None:
        return _whisper_model
    from faster_whisper import WhisperModel  # imported lazily
    model, device, compute = _resolve_whisper_config()
    if device == "cuda":
        _register_cuda_dlls()
    print(f"[Whisper] loading '{model}' (device={device}, compute={compute})…")
    try:
        m = WhisperModel(model, device=device, compute_type=compute)
        if device == "cuda":
            _whisper_warmup(m)  # force cuBLAS/cuDNN load now; fall back to CPU if it fails
        _whisper_model = m
    except Exception as e:
        if device == "cuda":
            print(f"[Whisper] CUDA path failed ({e}); falling back to base.en on CPU")
            _whisper_model = WhisperModel("base.en", device="cpu", compute_type="int8")
        else:
            raise
    print("[Whisper] model loaded")
    return _whisper_model


# ─────────────────────── Image Pre-processing ───────────────────────

LAST_CROP_PATH = os.path.join(UPLOAD_DIR, "_last_crop.jpg")


def _prepare_image(image: Optional[bytes], mime: str) -> tuple[Optional[bytes], str]:
    """
    Crop the capture to the LEGO build region (per CROP_METHOD) before it goes to
    the VLM. Returns (image_bytes, mime). Falls back to the original frame on any
    miss so verification never breaks.

    ALWAYS writes the exact bytes sent to the VLM to LAST_CROP_PATH (stable,
    never auto-deleted) and records `state["last_crop_meta"]`, so the Unity debug
    panel can fetch GET /last-crop and show precisely what the model saw — whether
    that was a tight crop or the full frame (meta.method == "full").
    """
    if not image:
        return image, mime
    cropped, meta = cropper.crop_to_subject(image, CROP_METHOD)
    print(f"[Crop] {meta}")
    state["last_crop_meta"] = meta

    is_full = meta.get("method") in ("full", "off")
    sent_bytes = image if is_full else cropped
    sent_mime  = mime if is_full else "image/jpeg"

    # Persist exactly what the VLM receives (crop or full) for the panel preview.
    try:
        with open(LAST_CROP_PATH, "wb") as f:
            f.write(sent_bytes)
    except OSError:
        pass
    # Per-capture copy of EXACTLY what the VLM saw (the crop, or the full frame on a
    # miss), saved as "<screenshot>_crop.jpg" next to the original. Written EVERY
    # time — including full — so there is always a record to inspect why a crop
    # hit or missed.
    fn = state.get("last_image_fname")
    if fn:
        try:
            with open(os.path.splitext(fn)[0] + "_crop.jpg", "wb") as f:
                f.write(sent_bytes)
        except OSError:
            pass
    return sent_bytes, sent_mime


# ─────────────────────── Message Builders ───────────────────────

def build_openai_messages(system: str, user_text: str,
                           user_image: Optional[bytes], user_mime: str) -> list:
    content = []
    if user_image:
        b64 = base64.b64encode(user_image).decode()
        content.append({"type": "image_url",
                         "image_url": {"url": f"data:{user_mime};base64,{b64}"}})
    content.append({"type": "text", "text": user_text})
    return [{"role": "system", "content": system},
            {"role": "user",   "content": content}]


def build_anthropic_messages(user_text: str,
                              user_image: Optional[bytes], user_mime: str) -> list:
    content = []
    if user_image:
        b64 = base64.b64encode(user_image).decode()
        content.append({"type": "image",
                         "source": {"type": "base64", "media_type": user_mime, "data": b64}})
    content.append({"type": "text", "text": user_text})
    return [{"role": "user", "content": content}]


def build_openai_messages_cached(static_system: str, data_text: str,
                                 user_image: Optional[bytes], user_mime: str) -> list:
    """
    Cache-optimized variant: the static system is sent as a single ephemeral prompt-cache
    block (Anthropic via OpenRouter honours cache_control), and the per-step data + image go
    in the user turn. Identical static system across calls → cache hit → cheaper + faster.
    """
    content = []
    if user_image:
        b64 = base64.b64encode(user_image).decode()
        content.append({"type": "image_url",
                         "image_url": {"url": f"data:{user_mime};base64,{b64}"}})
    content.append({"type": "text", "text": data_text})
    return [
        {"role": "system",
         "content": [{"type": "text", "text": static_system,
                      "cache_control": {"type": "ephemeral"}}]},
        {"role": "user", "content": content},
    ]


# ─────────────────────── Provider Calls ───────────────────────

async def call_openrouter(model: str, messages: list,
                          temperature: Optional[float] = None,
                          max_tokens: int = 5120) -> str:
    kwargs = {"model": model, "messages": messages, "max_tokens": max_tokens}
    if temperature is not None:
        kwargs["temperature"] = temperature
    resp = await get_openai_compat_client("openrouter").chat.completions.create(**kwargs)
    return resp.choices[0].message.content or ""


async def call_lm_studio(model: str, messages: list,
                         temperature: Optional[float] = None,
                         max_tokens: int = 512) -> str:
    kwargs = {"model": model, "messages": messages, "max_tokens": max_tokens}
    if temperature is not None:
        kwargs["temperature"] = temperature
    resp = await lm_studio_client.chat.completions.create(**kwargs)
    return resp.choices[0].message.content or ""


def _strip_cache_control(messages: list) -> list:
    """Remove Anthropic prompt-cache markers for endpoints that don't know them. Only
    Anthropic-via-OpenRouter honours cache_control; strict OpenAI-compatible endpoints
    (DashScope, Zhipu…) can 400 on the unknown field. A system message left as pure text
    blocks is flattened back to a plain string for maximum compatibility."""
    out = []
    for m in messages:
        c = m.get("content")
        if isinstance(c, list):
            parts = [({k: v for k, v in p.items() if k != "cache_control"}
                      if isinstance(p, dict) else p) for p in c]
            if m.get("role") == "system" and all(
                    isinstance(p, dict) and p.get("type") == "text" for p in parts):
                out.append({**m, "content": "\n".join(p["text"] for p in parts)})
                continue
            c = parts
        out.append({**m, "content": c})
    return out


async def call_openai_compat(provider: str, model: str, messages: list,
                             temperature: Optional[float] = None,
                             max_tokens: int = 5120) -> str:
    """One chat-completions call against any OpenAI-compatible provider (openrouter,
    lm_studio, or a domestic endpoint from OPENAI_COMPAT_PROVIDERS)."""
    if provider == "openrouter":
        return await call_openrouter(model, messages,
                                     temperature=temperature, max_tokens=max_tokens)
    client = get_openai_compat_client(provider)
    kwargs = {"model": model, "messages": _strip_cache_control(messages),
              "max_tokens": max_tokens}
    if temperature is not None:
        kwargs["temperature"] = temperature
    resp = await client.chat.completions.create(**kwargs)
    return resp.choices[0].message.content or ""


async def call_anthropic_raw(system: str, model: str,
                              user_text: str, user_image: Optional[bytes],
                              user_mime: str) -> str:
    client   = anthropic_sdk.AsyncAnthropic(api_key=ANTHROPIC_API_KEY)
    messages = build_anthropic_messages(user_text, user_image, user_mime)
    resp     = await client.messages.create(
        model=model, system=system, messages=messages, max_tokens=512,
    )
    return resp.content[0].text


async def call_anthropic_cached(static_system: str, model: str, data_text: str,
                                user_image: Optional[bytes], user_mime: str,
                                temperature: float = 0.0, max_tokens: int = 1536) -> str:
    """Native-Anthropic placement call with the static system marked for prompt caching."""
    client  = anthropic_sdk.AsyncAnthropic(api_key=ANTHROPIC_API_KEY)
    content = []
    if user_image:
        b64 = base64.b64encode(user_image).decode()
        content.append({"type": "image",
                         "source": {"type": "base64", "media_type": user_mime, "data": b64}})
    content.append({"type": "text", "text": data_text})
    resp = await client.messages.create(
        model=model,
        system=[{"type": "text", "text": static_system,
                 "cache_control": {"type": "ephemeral"}}],
        messages=[{"role": "user", "content": content}],
        max_tokens=max_tokens, temperature=temperature,
    )
    return resp.content[0].text


# ─────────────────────── JSON Parser ───────────────────────

def parse_json_response(raw: str) -> dict:
    clean = raw.strip()
    # Models (esp. gemini) often wrap the JSON in prose and/or a ```json fence,
    # e.g. "Great progress!\n```json\n{...}\n```". Strip a leading fence if the
    # whole reply is fenced, then fall back to the outermost {...} object so we
    # still recover structured fields (wrong_pieces, etc.) from a prose-prefixed
    # reply instead of silently dropping them.
    if clean.startswith("```"):
        parts = clean.split("```")
        clean = parts[1] if len(parts) > 1 else clean
        if clean.startswith("json"):
            clean = clean[4:]
    clean = clean.strip()
    candidates = [clean]
    start, end = clean.find("{"), clean.rfind("}")
    if start != -1 and end > start:
        candidates.append(clean[start:end + 1])
    # Trailing-comma tolerance: a stray comma before } or ] is the most common reason an
    # otherwise-valid reply fails json.loads and silently 0-scores. Try a de-trailed variant
    # of each candidate too (cheap, only used if the strict parse already failed).
    detrailed = [re.sub(r",(\s*[}\]])", r"\1", c) for c in candidates]
    for candidate in candidates + detrailed:
        try:
            return json.loads(candidate)
        except Exception:
            continue
    return {"feedback": raw, "message_type": "current step",
            "step": state["current_step"], "is_complete": True}


# ─────────────────────── VLM Dispatcher ───────────────────────

# Minimum self-reported confidence (1-10) for a verify/placement result to count
# as a real PASS. Below this the model is treated as UNSURE — the build is
# reported as UNVERIFIED (is_complete=false) rather than silently accepted, so a
# "please give a clearer view" reply can no longer advance the user past a wrong
# build.
MIN_VERIFY_CONFIDENCE = 6


def _coerce_confidence(val) -> float:
    """Confidence comes back as an int, but some models/routes return it as a string ("8") or
    "8/10" — a bare `val >= MIN_VERIFY_CONFIDENCE` then raises TypeError and aborts the whole
    placement check. Coerce to a number (first integer found); unparseable → 0 (treated UNSURE)."""
    if isinstance(val, (int, float)):
        return float(val)
    if isinstance(val, str):
        m = re.search(r"-?\d+(\.\d+)?", val)
        if m:
            return float(m.group())
    return 0.0


def _with_orientation(instructions: str) -> str:
    """
    Prepend the shared orientation-frame text (stored once in the RAG store) to a
    step's instructions, so every compare/verify prompt carries the same
    front/back/left/right framing without repeating it in each step's document.
    """
    frame = rag_module.get_orientation_frame()
    if frame:
        return f"Orientation frame: {frame}\n\n{instructions}"
    return instructions


async def call_vlm(user_text: str, intent_override: Optional[str] = None) -> dict:
    """
    Three-way intent pipeline, shared by the text (WS) and voice paths:
      • command → a direct control of the virtual model. The client executes it locally;
                  NO model of any kind is invoked here.
      • verify  → coordinate-aware placement check (the production VLM path). Hard-gated on
                  an image: with no photo we return a 'need_photo' prompt instead of calling
                  the VLM, so the client can ask the user to capture first.
      • chat    → free-form Q&A answered by the VLM (no forced photo).

    `intent_override` lets the CLIENT bypass classification when it is authoritative for the
    hand-off — e.g. a pending-verify re-send carrying intent="verify" after the user finally
    attached a photo (the text was already classified verify; don't pay the classifier again).
    """
    text = (user_text or "").strip()

    if intent_override in ("command", "verify", "chat"):
        category = intent_override
        action   = match_command_alias(text) or map_text_to_message_type(text)
        study_log("chat/classify", category=category, action=action,
                  route="override", classify_latency_ms=0.0)
    else:
        result   = await classify_message(text)
        category = result["category"]
        action   = result.get("action")
        study_log("chat/classify", category=category, action=action,
                  route=result.get("route"),
                  classify_latency_ms=result.get("latency_ms"))

    if category == "command":
        return _command_reply(action or "current step")
    if category == "verify":
        return await _verify_or_request_photo(text)
    return await _handle_chat(text)


# Canned (model-free) acknowledgements for command replies. NON-EMPTY by design: the Unity
# client's ParseBackendMessage only fires OnAssemblyAction when feedback is non-empty, so an
# empty string would silently drop the command and hang the WS wait. Zero model latency.
_COMMAND_FEEDBACK = {
    "next":         "Next step.",
    "prev":         "Previous step.",
    "zoom in":      "Zooming in.",
    "zoom out":     "Zooming out.",
    "rotate left":  "Rotating left.",
    "rotate right": "Rotating right.",
    "toggle ids":   "Toggling piece numbers.",
    "current step": "Showing the current step.",
}


def _command_reply(action: str) -> dict:
    """No-VLM reply for a direct virtual-model control command. The client acts on
    `message_type` locally; the feedback is a fixed string (no model is called)."""
    return {
        "feedback":     _COMMAND_FEEDBACK.get(action, "Okay."),
        "message_type": action,   # next / prev / zoom in|out / rotate left|right / toggle ids / current step
        "step":         state["current_step"],
        "is_complete":  True,
    }


async def _verify_or_request_photo(user_text: str) -> dict:
    """Verify path with a hard image gate. No photo → ask the user to capture (no VLM);
    photo present → coordinate-aware placement check."""
    if not state.get("last_image_bytes"):
        print("[Route] verify requested with no image — asking for a photo")
        return {
            "feedback":     "Take a photo of your build first, then I'll check this step.",
            "message_type": "need_photo",
            "step":         state["current_step"],
            "is_complete":  False,
        }
    # Coordinates are a hard requirement — fail loudly on a missing/stale coordinates.json
    # instead of silently degrading, so a forgotten re-export is caught at the first check.
    step_num = state["current_step"]
    if not get_step_coordinates(step_num):
        print(f"[Route] placement BLOCKED — no coordinates for step {step_num}")
        return {
            "feedback": (f"Placement check can't run: step {step_num} has no stored "
                         f"coordinates. Re-run the Unity 'Export All Step Coordinates' "
                         f"menu to regenerate coordinates.json, then check again."),
            "message_type":         "placement",
            "step":                 step_num,
            "is_complete":          False,
            "wrong_pieces":         [],
            "missing_pieces":       [],
            "required_actions":     ["Export step coordinates from Unity ('Export All "
                                     "Step Coordinates'), then re-run the check."],
            "confidence":           0,
        }
    return await _handle_placement(user_text)


async def _handle_chat(user_text: str) -> dict:
    """Free-form assembly Q&A. Answered by the VLM with the current step's instructions as
    context; does NOT force a photo (but includes one if the client already captured it).
    Returns plain spoken text with message_type 'chat' so the client just displays it."""
    provider = state["model"]["provider"]
    model    = state["model"]["name"]
    step_num = state["current_step"]
    image, mime = _prepare_image(state["last_image_bytes"], state["last_image_mime"])

    step_data    = rag_module.query_by_step(step_num)
    instructions = step_data.get("document", f"Step {step_num} instructions.") if step_data else f"Step {step_num}."
    system       = CHAT_PROMPT_TEMPLATE.format(step_num=step_num, instructions=instructions)

    t0 = time.perf_counter()
    if provider != "anthropic":
        messages = build_openai_messages(system, user_text, image, mime)
        raw = await call_openai_compat(provider, model, messages,
                                       temperature=0.3, max_tokens=4096)  # 4096: reasoning models (gpt-5.5) burn budget thinking; 512 returned empty
    else:
        raw = await call_anthropic_raw(system, model, user_text, image, mime)
    study_log("chat/vlm_call", step=step_num, provider=provider, model=model,
              has_image=bool(image), vlm_latency_ms=(time.perf_counter() - t0) * 1000.0)

    return {
        "feedback":     raw.strip(),
        "message_type": "chat",
        "step":         step_num,
        "is_complete":  True,
    }


async def _handle_compare(user_text: str) -> dict:
    """
    Holistic verification — thesis A.3.2 BASELINE, kept only for control
    experiments. Production checks all go through _handle_placement; this handler
    is reached solely by an explicit "compare" in the message (see call_vlm).
    """
    provider  = state["model"]["provider"]
    model     = state["model"]["name"]
    step_num  = state["current_step"]
    user_image, user_mime = _prepare_image(state["last_image_bytes"],
                                           state["last_image_mime"])

    # Query RAG for the current step's instruction text (single composited
    # screenshot carries the virtual target side-by-side with the build — no
    # reference image is sent).
    step_data     = rag_module.query_by_step(step_num)
    instructions  = step_data.get("document", f"Step {step_num} instructions.") if step_data else f"Step {step_num}."
    instructions  = _with_orientation(instructions)

    system = VERIFICATION_PROMPT_TEMPLATE.format(
        step_num=step_num,
        instructions=instructions,
    )

    t0 = time.perf_counter()
    if provider != "anthropic":
        messages = build_openai_messages(system, user_text, user_image, user_mime)
        raw = await call_openai_compat(provider, model, messages)
    else:
        raw = await call_anthropic_raw(system, model, user_text, user_image, user_mime)
    study_log("verify/compare_call", step=step_num, provider=provider, model=model,
              vlm_latency_ms=(time.perf_counter() - t0) * 1000.0, raw_reply=raw)

    data = parse_json_response(raw)

    # Normalise verification response → unified response format. Gate the pass on
    # confidence as well: a low-confidence "looks ok" is unsure, not a pass, and
    # must not advance the user to the next step.
    confidence    = _coerce_confidence(data.get("confidence"))
    step_complete = bool(data.get("step_complete", False)) and confidence >= MIN_VERIFY_CONFIDENCE
    feedback      = data.get("feedback", "")
    if not feedback:
        if step_complete:
            feedback = f"Step {step_num} looks correct! You can proceed to the next step."
        else:
            missing = ", ".join(data.get("missing_pieces", []))
            feedback = f"Step {step_num} needs some corrections. {missing}"

    return {
        "feedback":             feedback,
        "message_type":         "next" if step_complete else "check",
        "step":                 step_num,
        "is_complete":          step_complete,
        "missing_pieces":       data.get("missing_pieces", []),
        "required_actions":     data.get("required_actions", []),
        "confidence":           confidence,
    }


async def _handle_placement(
    user_text: str,
    *,
    image_bytes:     Optional[bytes] = None,
    image_mime:      Optional[str]   = None,
    step:            Optional[int]   = None,
    system_override: Optional[str]   = None,
    _debug:          Optional[dict]  = None,
) -> dict:
    """
    Coordinate-aware placement check. Uses the per-step coordinates stored in
    coordinates.json (see load_coordinates) so the VLM can name the misplaced piece
    and pick the (wrong) slot it actually occupies — letting the Unity client
    reproduce + animate the fix.

    The keyword-only params let the /debug/verify-placement endpoint drive this with a
    FIXED image / step / system prompt WITHOUT touching global state; they all default
    to the live `state`, so the production WS path is byte-for-byte unchanged. When
    `_debug` is supplied it is filled with the exact system prompt + raw VLM reply.
    """
    provider   = state["model"]["provider"]
    model      = state["model"]["name"]
    step_num   = step if step is not None else state["current_step"]
    user_image, user_mime = _prepare_image(
        image_bytes if image_bytes is not None else state["last_image_bytes"],
        image_mime  if image_mime  is not None else state["last_image_mime"],
    )

    # Study logging: archive the EXACT bytes going to the VLM NOW — uploads/_last_crop.jpg
    # is a mutable slot overwritten by later verifies and /crop-test, so it can't be
    # trusted after the fact. The eid keys the archive file + the verify/call event.
    verify_eid = study_logging.next_eid()
    verify_crop_path = study_logging.archive_verify_bytes(verify_eid, user_image)

    pieces = get_step_coordinates(step_num)

    # Format the coordinate list for the prompt: one line per piece.
    coord_list = "\n".join(
        f"id={p.get('id')} name={p.get('name')} coord=("
        f"{', '.join(f'{c:.4f}' for c in p.get('coord', []))})"
        for p in pieces
    ) or "(no coordinates provided)"

    # Step instructions help with piece-name disambiguation. NOTE: the shared orientation
    # frame is now baked into the cached STATIC system prompt (build_static_placement_system),
    # so the per-step instructions here are the RAW step document — no orientation prepend.
    step_data    = rag_module.query_by_step(step_num)
    instructions = step_data.get("document", f"Step {step_num} instructions.") if step_data else f"Step {step_num}."

    # LEAN + CACHEABLE structure: a static rules+orientation system (the prompt-cache key,
    # identical every call) + a per-step user data block (step / instructions / coords). A
    # debug system_override replaces the static rules but still gets the per-step data block.
    static_system = system_override or build_static_placement_system()
    data_block    = build_step_data_block(step_num, instructions, coord_list, user_text)
    if _debug is not None:
        _debug["system"]       = static_system
        _debug["data_block"]   = data_block
        _debug["coord_list"]   = coord_list
        _debug["instructions"] = instructions

    t0 = time.perf_counter()
    if provider != "anthropic":
        messages = build_openai_messages_cached(static_system, data_block, user_image, user_mime)
        raw = await call_openai_compat(provider, model, messages,
                                       temperature=0.0, max_tokens=4096)  # 4096: reasoning models (gpt-5.5) burn budget thinking
    else:
        raw = await call_anthropic_cached(static_system, model, data_block,
                                          user_image, user_mime,
                                          temperature=0.0, max_tokens=1536)
    vlm_ms = (time.perf_counter() - t0) * 1000.0

    if _debug is not None:
        _debug["raw"] = raw
    data = parse_json_response(raw)

    wrong_pieces = data.get("wrong_pieces", []) or []

    # Snap the discrete rotation field to {0, 90, 180, 270} so the client always gets a
    # clean quarter-turn (the VLM occasionally returns an in-between angle or a string).
    for wp in wrong_pieces:
        if not isinstance(wp, dict):
            continue
        try:
            deg = int(round(float(wp.get("rotation_error_deg", 0) or 0) / 90.0)) * 90 % 360
        except (TypeError, ValueError):
            deg = 0
        wp["rotation_error_deg"] = deg

    missing      = data.get("missing_pieces", []) or []
    required     = data.get("required_actions", []) or []
    confidence   = _coerce_confidence(data.get("confidence"))

    # A placement check only PASSES when the model is BOTH confident AND found no
    # problem. The old rule (step_complete = len(wrong_pieces) == 0) meant a model
    # that simply couldn't tell — low confidence, empty wrong_pieces, "please give
    # a clearer view" — was reported as complete, silently advancing the user past
    # a build that was actually wrong. Treat an unconfident reply as UNVERIFIED
    # (is_complete=false) instead of a pass.
    has_issue     = bool(wrong_pieces or missing)
    verified      = confidence >= MIN_VERIFY_CONFIDENCE
    step_complete = verified and not has_issue

    study_log("verify/call",
              eid=verify_eid, step=step_num, lego_model=state.get("lego_model"),
              debug=(_debug is not None),
              crop_meta=state.get("last_crop_meta"),
              vlm_latency_ms=vlm_ms, provider=provider, model=model,
              raw_reply=raw,
              parsed={"is_complete":            step_complete,
                      "confidence_raw":         data.get("confidence"),
                      "confidence_gate_passed": verified,
                      "wrong_pieces":           wrong_pieces,
                      "missing_pieces":         missing,
                      "required_actions":       required},
              prompt_sha256=hashlib.sha256(
                  (static_system + "\n\n" + data_block).encode("utf-8")).hexdigest(),
              crop_path=verify_crop_path,
              frame_path=state.get("last_image_fname"))

    feedback = data.get("feedback", "")
    if not feedback:
        if wrong_pieces:
            names = ", ".join(str(w.get("piece_name", "?")) for w in wrong_pieces)
            feedback = f"Step {step_num}: {names} appears to be misplaced. Watch it move to the correct spot."
        elif missing:
            issues = ", ".join(str(x) for x in missing)
            feedback = f"Step {step_num}: the build doesn't match the target yet — {issues}."
        elif not verified:
            feedback = (f"Step {step_num}: couldn't verify the placement with confidence. "
                        f"Reposition the camera so both the numbered virtual model and your "
                        f"physical build are clearly in view, then check again.")
        else:
            feedback = f"Step {step_num}: every piece is in the right place."

    # When the model wasn't confident, make sure the client gets an explicit
    # "re-capture" hint rather than an empty action list it could read as "done".
    if not verified and not required:
        required = ["Reposition the camera for a clearer, closer view of both models, then re-check."]

    return {
        "feedback":             feedback,
        "message_type":         "placement",   # client animates wrong_pieces, or advances on an all-correct pass
        "step":                 step_num,
        "is_complete":          step_complete,
        "wrong_pieces":         wrong_pieces,
        "missing_pieces":       missing,
        "required_actions":     required,
        "confidence":           confidence,
    }


# ─────────────────────── Study Logging ───────────────────────

def _coords_provenance() -> dict:
    """md5 + step count of the ACTIVE model's coordinates file (config provenance)."""
    md5 = None
    try:
        with open(_active_coords_path, "rb") as f:
            md5 = hashlib.md5(f.read()).hexdigest()
    except OSError:
        pass
    return {"file": os.path.basename(_active_coords_path), "md5": md5,
            "steps": len(_stored_coordinates)}


def _rag_provenance() -> dict:
    """Active-collection status + per-collection step counts (id list only — no
    embedding work, so cheap). Any chroma-version quirk degrades to an error field."""
    out: dict = {"active": rag_module.rag_status()}
    try:
        client = rag_module._ensure_client()
        counts = {}
        for col in client.list_collections():   # objects (<0.6) or names (>=0.6)
            c = client.get_collection(col) if isinstance(col, str) else col
            counts[getattr(c, "name", str(col))] = sum(
                1 for i in c.get(include=[])["ids"] if i.startswith("step_"))
        out["step_counts"] = counts
    except Exception as e:
        out["step_counts_error"] = str(e)
    return out


def _study_provenance() -> dict:
    """Full config snapshot recorded in each session/start event, so every session is
    reproducible: code version + every runtime knob that shapes the pipeline's behavior."""
    import fastapi
    prov: dict = {}

    def put(key, fn):
        try:
            prov[key] = fn()
        except Exception as e:
            prov[key] = f"<error: {e}>"

    put("git_sha", lambda: subprocess.run(
        ["git", "rev-parse", "HEAD"], cwd=os.path.dirname(os.path.abspath(__file__)),
        capture_output=True, text=True, timeout=10).stdout.strip() or None)
    put("vlm_model",             lambda: dict(state["model"]))
    put("classifier",            lambda: {"model": CLASSIFIER_MODEL,
                                          "provider": CLASSIFIER_PROVIDER})
    put("whisper",               lambda: dict(zip(("model", "device", "compute"),
                                                  _resolve_whisper_config())))
    put("crop_method",           lambda: CROP_METHOD)
    put("min_verify_confidence", lambda: MIN_VERIFY_CONFIDENCE)
    put("wake_word",             lambda: WAKE_WORD)
    put("keep_captures",         lambda: KEEP_CAPTURES)
    put("lego_model",            lambda: state["lego_model"])
    put("coordinates",           _coords_provenance)
    put("rag",                   _rag_provenance)
    put("versions",              lambda: {"python": sys.version,
                                          "fastapi": fastapi.__version__})
    return prov


app.include_router(study_logging.router)
app.include_router(study_monitor.router)
study_logging.set_provenance_provider(_study_provenance)


@app.on_event("startup")
async def _study_logging_startup():
    # Reattach a session left active by a mid-session restart (loop now available
    # for the expiry timer); logs session/server_restart when it does.
    study_logging.on_startup()


@app.on_event("startup")
async def _whisper_warm_startup():
    # Eagerly load Whisper at boot so the FIRST voice command doesn't eat the
    # one-time model-load + cuBLAS/cuDNN warmup cost. Runs in a background thread
    # so the server starts accepting requests immediately; get_whisper_model is a
    # single-load singleton (later /transcribe calls just reuse it) and already
    # falls back CUDA->CPU on failure, so this never blocks or crashes startup.
    asyncio.create_task(asyncio.to_thread(get_whisper_model))


# ─────────────────────── LAN discovery (remote deployment) ───────────────────────
#
# The shipped Quest APK can't hard-code the server's address (participant-home WiFi hands the server PC an
# unknown DHCP IP). The client broadcasts a UDP probe "LEGO_DISCOVER_V1|<nonce>" on DISCOVERY_PORT; we reply
# (unicast) with our IP + HTTP_PORT, SIGNED with HMAC-SHA256 over a shared secret so a random/malicious LAN
# peer can't impersonate the server and MITM all VLM traffic (uploaded camera frames included). The secret is
# obfuscation-grade (also embedded in the APK) — it stops accidental cross-talk and non-secret-knowing peers.
# Wire protocol v1 must match ServerDiscovery.cs (probe format, ServiceTag, secret, HMAC input layout).

_DISCOVERY_MAGIC   = "LEGO_DISCOVER_V1"                    # probe prefix (before the |nonce)
_DISCOVERY_SERVICE = "lego-vlm-server"                    # reply tag (client validates)
_DISCOVERY_SECRET  = b"LEGO_AR_DISCO_2026_v1_9f2ac41b"    # MUST byte-match ServerDiscovery.SharedSecret
_DISCOVERY_MIN_REPLY_INTERVAL = 0.25                      # s — per-peer reply rate cap (flood guard)

_discovery_transport = None                               # kept alive for the app's lifetime
_discovery_ip_cache = {}                                  # peer_ip -> our local IP toward it (avoids per-packet socket work)
_discovery_last_reply = {}                                # peer_ip -> monotonic time of last reply (rate limit)


def _local_ip_toward(peer_ip: str) -> str:
    """The local IPv4 that routes toward peer_ip — picks the correct NIC on a multi-homed host. UDP 'connect'
    sends no packet, it only selects the outgoing interface. Returns "" on failure so the client falls back to
    the datagram source IP (its own view of us) rather than being handed an unreachable loopback address."""
    s = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
    try:
        s.connect((peer_ip, 9))
        return s.getsockname()[0]
    except Exception:
        return ""
    finally:
        s.close()


def _discovery_sign(nonce: str, ip: str) -> str:
    """Hex HMAC-SHA256 over "nonce|ip|http_port" — the exact layout ServerDiscovery.ParseReply re-computes."""
    msg = f"{nonce}|{ip}|{HTTP_PORT}".encode("utf-8")
    return hmac.new(_DISCOVERY_SECRET, msg, hashlib.sha256).hexdigest()


class _DiscoveryProtocol(asyncio.DatagramProtocol):
    """Answers authenticated client probes with a signed {"service","ip","http_port","nonce","auth"} reply."""

    def connection_made(self, transport):
        self._transport = transport

    def datagram_received(self, data, addr):
        try:
            if not data:
                return
            try:
                text = data.decode("utf-8", errors="ignore")
            except Exception:
                return
            parts = text.split("|", 1)
            if len(parts) != 2 or parts[0] != _DISCOVERY_MAGIC:
                return  # not our probe (stray broadcast / missing nonce) — ignore
            nonce = parts[1].strip()
            if not nonce or len(nonce) > 64:
                return

            peer = addr[0]
            now = time.monotonic()
            last = _discovery_last_reply.get(peer, 0.0)
            if now - last < _DISCOVERY_MIN_REPLY_INTERVAL:
                return  # rate-limit a flood/broadcast-storm so it can't monopolize the event loop
            _discovery_last_reply[peer] = now

            ip = _discovery_ip_cache.get(peer)
            if ip is None:
                ip = _local_ip_toward(peer)
                _discovery_ip_cache[peer] = ip

            reply = json.dumps({
                "service":   _DISCOVERY_SERVICE,
                "ip":        ip,                       # "" ⇒ client uses the datagram source IP (still HMAC-gated)
                "http_port": HTTP_PORT,
                "nonce":     nonce,
                "auth":      _discovery_sign(nonce, ip),
            }, ensure_ascii=True).encode("utf-8")
            self._transport.sendto(reply, addr)
            if last == 0.0:
                print(f"[discovery] probe from {peer} → advertising {ip or '(source-ip)'}:{HTTP_PORT}")
        except Exception as e:
            print(f"[discovery] error handling probe from {addr}: {e}")


@app.on_event("startup")
async def _discovery_startup():
    # Bind the UDP discovery listener. Best-effort: a bind failure (port busy / blocked) logs and leaves the
    # app serving HTTP normally — the client falls back to its cached / serialized host.
    global _discovery_transport
    try:
        loop = asyncio.get_running_loop()
        _discovery_transport, _ = await loop.create_datagram_endpoint(
            _DiscoveryProtocol,
            local_addr=("0.0.0.0", DISCOVERY_PORT),
            allow_broadcast=True,
        )
        print(f"[discovery] listening on UDP 0.0.0.0:{DISCOVERY_PORT} (replies http_port={HTTP_PORT})")
    except Exception as e:
        print(f"[discovery] NOT started on UDP {DISCOVERY_PORT}: {e}")


@app.on_event("shutdown")
async def _discovery_shutdown():
    global _discovery_transport
    if _discovery_transport is not None:
        _discovery_transport.close()
        _discovery_transport = None


# ─────────────────────── HTTP Endpoints ───────────────────────

@app.get("/health")
async def health():
    return {"status": "ok", "timestamp": time.time()}

@app.get("/current_step")
async def get_current_step():
    return {"current_step": state["current_step"], "sub_step": state["sub_step"]}

@app.get("/increment_step")
async def increment_step():
    state["current_step"] += 1
    study_log("nav/legacy_step", dir="inc", step=state["current_step"])
    return {"current_step": state["current_step"]}

@app.get("/decrement_step")
async def decrement_step():
    if state["current_step"] > 1:
        state["current_step"] -= 1
    study_log("nav/legacy_step", dir="dec", step=state["current_step"])
    return {"current_step": state["current_step"]}


class PositionRequest(BaseModel):
    step: int                       # TOP-LEVEL step (1-based) — the server's step space
    sub_step: list[int] = []        # within-submodel sub-step path (1-based per nesting level); [] when flat
    model_id: str | None = None     # client's active lego model — lets the server self-heal after a restart

@app.post("/position")
async def set_position(req: PositionRequest):
    """
    Record the client's ABSOLUTE position: the top-level step plus the within-submodel sub-step path. Used by
    the Unity client every time the user advances/retreats one sub-step. `current_step` (which drives
    coordinates / instructions / verify) only changes when the top-level `step` does — sub-step navigation
    within a submodel keeps the same `current_step` and only updates `sub_step` (advisory; no sub-step
    coordinates are authored yet). Absolute, so out-of-order POSTs from rapid navigation self-heal.

    `model_id` self-heals the lego_model global: it lives in the in-process state dict, so a mid-session
    server restart silently reverts it to the default while the client (already past its ModelSwitched)
    never re-POSTs /lego_model — every subsequent event then carries the wrong model label (observed in
    the 2026-07-09 pilot: a whole hard-car run logged as car_easy). Unlike POST /lego_model this does NOT
    reset the step — the client is mid-assembly and this very request carries its true position.
    """
    if req.model_id and req.model_id != state.get("lego_model"):
        state["lego_model"] = req.model_id
        coll = rag_module.set_active_model(req.model_id)
        steps = load_coordinates(req.model_id)
        print(f"[LegoModel] self-healed from /position → {req.model_id} "
              f"(collection={coll}, coord_steps={steps})")
        study_log("config/lego_model_selfheal", id=req.model_id, coordinate_steps=steps)
    if req.step >= 1:
        state["current_step"] = req.step
    state["sub_step"] = list(req.sub_step or [])
    study_log("nav/position", step=state["current_step"], sub_step=state["sub_step"],
              lego_model=state.get("lego_model"))
    return {"current_step": state["current_step"], "sub_step": state["sub_step"]}

class ModelRequest(BaseModel):
    name: str
    provider: str

@app.put("/model/")
async def set_model(req: ModelRequest):
    valid = sorted(OPENAI_COMPAT_PROVIDERS) + ["anthropic"]
    if req.provider not in valid:
        return JSONResponse(status_code=422, content={
            "ok": False, "error": f"unknown provider '{req.provider}' — one of {valid}"})
    # lmuai is DEV/EXPLORATION ONLY (reverse pool, participant-image privacy — see OPENAI_COMPAT_PROVIDERS).
    # Old APK builds still sync gpt-5.5/lmuai before every chat/verify; refuse the switch (keeping the
    # study default) unless the researcher explicitly opts in with ALLOW_DEV_RELAY=1 in server/.env.
    # ok:True so the headset proceeds normally instead of error-looping on the sync.
    if req.provider == "lmuai" and os.environ.get("ALLOW_DEV_RELAY") != "1":
        print(f"[Model] REFUSED {req.name} (lmuai is dev-only; set ALLOW_DEV_RELAY=1 to enable) — "
              f"keeping {state['model']['name']} ({state['model']['provider']})")
        study_log("config/vlm_model_refused", name=req.name, provider=req.provider)
        return {"ok": True, "model": state["model"],
                "note": "lmuai is dev-only; set ALLOW_DEV_RELAY=1 in server/.env to enable"}
    state["model"] = {"name": req.name, "provider": req.provider}
    print(f"[Model] → {req.name} ({req.provider})")
    study_log("config/vlm_model", name=req.name, provider=req.provider)
    return {"ok": True, "model": state["model"]}


class LegoModelRequest(BaseModel):
    model_id: str

@app.post("/lego_model")
async def set_lego_model(req: LegoModelRequest):
    """
    Switch the active LEGO model: select its coordinates file + RAG instruction collection and reset the
    step to 1. NOTE the distinct concept from PUT /model/ (which sets the VLM model). The handler body is
    fully synchronous (no awaits between the global mutations) so a switch applies atomically on the single
    event-loop thread. An unauthored model (no coordinates_<id>.json / empty collection) is fine — verify
    degrades to the "export coordinates" message rather than failing.
    """
    state["lego_model"] = req.model_id
    coll  = rag_module.set_active_model(req.model_id)
    steps = load_coordinates(req.model_id)
    state["current_step"] = 1
    state["sub_step"] = []
    has_instr = rag_module.rag_status().get("step_count", 0) > 0
    print(f"[LegoModel] → {req.model_id} (collection={coll}, coord_steps={steps}, has_instructions={has_instr})")
    study_log("config/lego_model", id=req.model_id, coordinate_steps=steps,
              has_instructions=has_instr)
    return {"ok": True, "lego_model": req.model_id, "collection": coll,
            "coordinate_steps": steps, "has_instructions": has_instr, "current_step": 1}


class CoordItem(BaseModel):
    id:    int
    name:  str
    coord: list[float]   # [x, y, z] in step-local space

class CoordPayload(BaseModel):
    step:   int
    pieces: list[CoordItem]

class StoreCoordPayload(BaseModel):
    steps: list[CoordPayload]

@app.post("/coordinates/store")
async def store_coordinates(payload: StoreCoordPayload):
    """
    Persist ALL steps' representative coordinates to coordinates.json (run ONCE
    from the Unity "Export All Step Coordinates" context menu). Coordinates are a
    fixed property of the GLB model, so this replaces the old per-check upload.
    Re-run after the model geometry changes. The file is reloaded into memory
    immediately, so no server restart is needed for the new coords to take effect.
    """
    # Write to the ACTIVE model's file (switch to a model before exporting its coordinates) so a
    # non-default export never clobbers car_easy's coordinates.json.
    model_id = state.get("lego_model")
    path = _coords_path(model_id)
    data = {"steps": [p.model_dump() for p in payload.steps]}
    with open(path, "w", encoding="utf-8") as f:
        json.dump(data, f, indent=2, ensure_ascii=False)
    loaded = load_coordinates(model_id)
    total_pieces = sum(len(s.pieces) for s in payload.steps)
    print(f"[Coords] stored {len(payload.steps)} steps ({total_pieces} pieces) → {os.path.basename(path)}")
    return {"ok": True, "model": model_id, "steps": loaded, "pieces": total_pieces}

@app.get("/coordinates")
async def get_coordinates():
    """Inspect the currently loaded per-step coordinates (debug)."""
    return {"steps": sorted(_stored_coordinates.keys()),
            "counts": {s: len(p) for s, p in sorted(_stored_coordinates.items())}}


@app.get("/instructions/{step_num}")
async def get_instructions(step_num: int, sub: Optional[str] = None):
    """
    Per-step instruction text + structured parts for the Unity Step-Summary panel. Reads the ACTIVE model's
    RAG collection (selected via /lego_model), so a model switch + step is all the client needs. Returns
    ok=False with empty fields (not a 404) when the step has no authored instructions, so the client can
    degrade gracefully instead of erroring. `parts` is the canonical [{color, name, part_id, quantity}] list.

    When the client is navigating INSIDE a submodel it passes the current leaf/slide scene node
    (?sub=step_14_01_02); we then return just that sub-step's authored text instead of the whole merged step,
    so the Step-Summary panel tracks each sub-step. If the node isn't found (flat steps, unauthored slides,
    or an older store with no `substeps` field) we fall back to the merged top-level entry — nothing
    regresses. `sub_matched` tells the client which of the two it got.
    """
    orientation = rag_module.get_orientation_frame()
    data = rag_module.query_by_step(step_num)
    if not data:
        return {"ok": False, "step": step_num, "sub": sub, "sub_matched": False,
                "document": "", "instruction": "", "parts": [], "orientation": orientation}
    try:
        parts = json.loads(data.get("parts", "[]"))
    except Exception:
        parts = []

    if sub:
        try:
            substeps = json.loads(data.get("substeps", "[]"))
        except Exception:
            substeps = []
        match = next((s for s in substeps if s.get("node") == sub), None)
        if match:
            sub_parts = match.get("parts") or parts
            sub_instruction = match.get("instruction", "")
            parts_line = match.get("parts_line", "")
            document = (f"Step {step_num} · {sub}.\n"
                        + (f"Parts: {parts_line}.\n" if parts_line else "")
                        + f"Instruction: {sub_instruction}")
            return {"ok": True, "step": step_num, "sub": sub, "sub_matched": True,
                    "document": document, "instruction": sub_instruction,
                    "parts": sub_parts, "orientation": orientation}

    return {"ok": True, "step": step_num, "sub": sub, "sub_matched": False,
            "document":    data.get("document", ""),
            "instruction": data.get("instruction", ""),
            "parts":       parts,
            "orientation": orientation}


def _guess_image_mime(path: str) -> str:
    return {".png": "image/png", ".jpg": "image/jpeg", ".jpeg": "image/jpeg",
            ".webp": "image/webp", ".gif": "image/gif",
            ".bmp": "image/bmp"}.get(os.path.splitext(path)[1].lower(), "image/jpeg")


def _resolve_debug_image(name: Optional[str]) -> Optional[str]:
    """
    Locate a fixed test image by absolute path or by name under the common dirs
    (uploads/, debug_images/, the server dir). With no name, fall back to
    $DEBUG_TEST_IMAGE, then debug_images/ or uploads/ test_metacam.jpg (the
    conventional fixed test frame), then uploads/_last_crop.jpg.
    """
    here = os.path.dirname(__file__)
    if name:
        candidates = [name,
                      os.path.join(UPLOAD_DIR, name),
                      os.path.join(DEBUG_IMAGE_DIR, name),
                      os.path.join(here, name)]
    else:
        candidates = [os.environ.get("DEBUG_TEST_IMAGE", ""),
                      os.path.join(DEBUG_IMAGE_DIR, "test_metacam.jpg"),
                      os.path.join(UPLOAD_DIR, "test_metacam.jpg"),
                      os.path.join(UPLOAD_DIR, "_last_crop.jpg")]
    for c in candidates:
        if c and os.path.isfile(c):
            return c
    return None


class DebugVerifyPayload(BaseModel):
    step:          int           = 1
    image:         Optional[str] = None   # path or filename (looked up under uploads/, debug_images/, server/)
    prompt:        Optional[str] = None   # overrides the user message (default "verify placement")
    system_prompt: Optional[str] = None   # verbatim override of the detection SYSTEM prompt (prompt iteration)
    crop_method:   Optional[str] = None   # override CROP_METHOD for this call (off|fixed|heuristic|aruco|paper)


@app.post("/debug/verify-placement")
async def debug_verify_placement(req: DebugVerifyPayload):
    """
    DEBUG: run the placement-verification (error-detection) pipeline against a FIXED
    image + prompt — no headset / Unity needed. Reuses the exact production path
    (_handle_placement → real prompt + coordinates + crop + parse + rotation snap), so
    what you see here is what a live verify would produce.

    Body: {step, image?, prompt?, system_prompt?, crop_method?}.
      step           which step's coordinates + instructions to verify against.
      image          path or filename (looked up under uploads/, debug_images/, server/);
                     omit to use $DEBUG_TEST_IMAGE / test_metacam.jpg / _last_crop.jpg.
      prompt         overrides the user message (default "verify placement").
      system_prompt  verbatim override of the detection SYSTEM prompt (prompt iteration).
      crop_method    override CROP_METHOD for this one call (off|fixed|heuristic|aruco|paper).

    Returns the full result (feedback, wrong_pieces incl. rotation_error_deg, confidence,
    …) plus a `debug` block: the resolved image, the exact system prompt sent, and the
    RAW VLM reply (pre-parse) so you can see precisely what the model said. The crop the
    VLM saw is also written to uploads/_last_crop.jpg (GET /last-crop).
    """
    img_path = _resolve_debug_image(req.image)
    if not img_path:
        return JSONResponse(status_code=404, content={
            "error":      "test image not found",
            "looked_for": req.image or "(default)",
            "hint":       f"drop a file under {DEBUG_IMAGE_DIR}/ or {UPLOAD_DIR}/, "
                          f"pass an absolute path, or set DEBUG_TEST_IMAGE",
        })
    with open(img_path, "rb") as f:
        img_bytes = f.read()

    prompt = req.prompt or "verify placement"
    dbg: dict = {}

    # Point _prepare_image's per-capture crop copy at the fixed image, restoring the
    # live fname afterwards so a real verify is not confused. crop_method is swapped on
    # the module global the cropper reads (single-user debug server), then restored.
    global CROP_METHOD
    prev_fname, prev_crop = state.get("last_image_fname"), CROP_METHOD
    state["last_image_fname"] = img_path
    if req.crop_method is not None:
        CROP_METHOD = req.crop_method
    try:
        result = await _handle_placement(
            prompt,
            image_bytes=img_bytes,
            image_mime=_guess_image_mime(img_path),
            step=req.step,
            system_override=req.system_prompt,
            _debug=dbg,
        )
    finally:
        CROP_METHOD = prev_crop
        state["last_image_fname"] = prev_fname

    print(f"[Debug] verify-placement step={req.step} image={os.path.basename(img_path)} "
          f"→ wrong_pieces={len(result.get('wrong_pieces', []))} conf={result.get('confidence')}")

    return {
        "ok": True,
        "debug": {
            "image":         img_path,
            "image_bytes":   len(img_bytes),
            "step":          req.step,
            "has_coords":    bool(get_step_coordinates(req.step)),
            "model":         state["model"],
            "crop_method":   req.crop_method or prev_crop,
            "crop_meta":     state.get("last_crop_meta"),
            "user_text":     prompt,
            "system_prompt": dbg.get("system"),
            "coord_list":    dbg.get("coord_list"),
            "raw_reply":     dbg.get("raw"),
        },
        "result": result,
    }

@app.post("/upload-image")
async def upload_image(
    file:      UploadFile = File(...),
    source:    str        = Form("unknown"),
    timestamp: str        = Form(""),
):
    stats = state["upload_stats"]
    stats["total"] += 1
    try:
        data = await file.read()
        fname = f"{int(time.time())}_{file.filename}"
        fpath = os.path.join(UPLOAD_DIR, fname)
        with open(fpath, "wb") as f:
            f.write(data)
        stats["successful"] += 1
        stats["total_bytes"] += len(data)

        # If a sharp metacam screenshot was just captured, a passthrough auto-upload
        # must NOT clobber the verify slot — keep the metacam, save this frame for
        # cleanup, and bail out before touching last_image_*.
        since_capture = time.time() - state.get("metacam_priority_ts", 0.0)
        if since_capture < METACAM_PRIORITY_WINDOW:
            state["pending_cleanup"].append(fpath)
            print(f"[Image] {fname} ({len(data)//1024} KB) from {source} — "
                  f"IGNORED for verify (metacam captured {since_capture:.1f}s ago)")
            study_log("capture/upload", source=source, filename=fname,
                      client_ts=timestamp, server_ts=time.time(),
                      used_for_verify=False)
            return {"ok": True, "filename": fname, "size": len(data),
                    "used_for_verify": False}

        state["last_image_bytes"] = data
        state["last_image_mime"]  = file.content_type or "image/jpeg"
        state["last_image_fname"] = fpath
        print(f"[Image] {fname} ({len(data)//1024} KB) from {source}")
        # client_ts (device wall clock) ↔ server_ts pairs are a free clock-offset series.
        study_log("capture/upload", source=source, filename=fname,
                  client_ts=timestamp, server_ts=time.time(), used_for_verify=True)
        return {"ok": True, "filename": fname, "size": len(data)}
    except Exception as e:
        stats["failed"] += 1
        study_log("capture/upload", source=source, filename=getattr(file, "filename", None),
                  client_ts=timestamp, server_ts=time.time(),
                  used_for_verify=False, error=str(e))
        return JSONResponse(status_code=500, content={"error": str(e)})


@app.get("/crop-method")
async def get_crop_method():
    """Return the active server-side crop method (the one every verify uses)."""
    return {"crop_method": CROP_METHOD, "allowed": list(CROP_METHODS)}


@app.post("/crop-method")
async def set_crop_method(method: str = Form(...)):
    """
    Set the active crop method for ALL subsequent verifies. _prepare_image reads
    the global CROP_METHOD, so this changes what every real VLM call is cropped to
    (off|fixed|heuristic|aruco|paper). The Unity debug panel pushes the operator's
    mode selection here (on startup for its default, and on each toggle). Sticky:
    it persists until changed again. Returns the resolved method.
    """
    global CROP_METHOD
    m = (method or "").strip().lower()
    if m not in CROP_METHODS:
        return JSONResponse(
            status_code=400,
            content={"error": f"unknown crop method '{method}'",
                     "allowed": list(CROP_METHODS)})
    if m != CROP_METHOD:
        print(f"[Crop] method {CROP_METHOD} -> {m} (set via /crop-method)")
        CROP_METHOD = m
    study_log("config/crop_method", method=CROP_METHOD)
    return {"ok": True, "crop_method": CROP_METHOD}


@app.post("/crop-test")
async def crop_test(
    file:   Optional[UploadFile] = File(None),
    source: str                  = Form("capture_test"),
    method: str                  = Form(""),
):
    """
    Debug helper: crop a frame and return the CROPPED JPEG directly, WITHOUT
    invoking the VLM. Lets the Unity debug panel preview exactly what the cropper
    produces. The crop meta (method/stage/box/frac) is echoed in the X-Crop-Meta
    header. `method` overrides CROP_METHOD for this one call
    (off|fixed|heuristic|aruco|paper); blank uses the server default.

    Frame source:
      • with `file`    — crop the uploaded frame (also saved to uploads/).
      • without `file` — crop the LATEST stored image (the verify slot), i.e. the
        metacam screenshot a preceding POST /capture-screenshot stored. This is
        the production-parity path: it crops the same image a real verify would.

    The crop is saved next to the original as "<name>_crop.jpg" and to
    uploads/_last_crop.jpg so GET /last-crop matches.
    """
    if file is not None:
        data = await file.read()
        if not data:
            return JSONResponse(status_code=400, content={"error": "empty file"})
        # Persist the original frame so it remains inspectable on disk.
        fpath = None
        try:
            fname = f"{int(time.time())}_{file.filename}"
            fpath = os.path.join(UPLOAD_DIR, fname)
            with open(fpath, "wb") as f:
                f.write(data)
            state["last_image_fname"] = fpath
        except OSError:
            fpath = None
    else:
        data  = state.get("last_image_bytes")
        fpath = state.get("last_image_fname")
        if not data:
            return JSONResponse(status_code=400,
                                content={"error": "no stored image — capture a screenshot first"})

    use_method = method or CROP_METHOD
    cropped, meta = cropper.crop_to_subject(data, use_method)
    state["last_crop_meta"] = meta
    print(f"[CropTest] {meta} from {source}")

    # Persist the crop for /last-crop parity and next to the original frame.
    try:
        with open(LAST_CROP_PATH, "wb") as f:
            f.write(cropped)
    except OSError:
        pass
    if fpath:
        try:
            with open(os.path.splitext(fpath)[0] + "_crop.jpg", "wb") as f:
                f.write(cropped)
        except OSError:
            pass

    return Response(
        content=cropped,
        media_type="image/jpeg",
        headers={"X-Crop-Meta": json.dumps(meta), "Cache-Control": "no-store"},
    )

@app.post("/transcribe")
async def transcribe(
    file:     UploadFile = File(...),
    language: str        = Form(""),    # "" = auto-detect; e.g. "zh", "en"
    source:   str        = Form("quest3_voice"),
):
    """
    Speech-to-text + command detection. Accepts a recorded audio clip (WAV/PCM),
    transcribes it locally with faster-whisper, classifies it into an actionable
    command (no VLM call), and returns both so the client can print the heard
    text + detected command. Does NOT touch the image/chat state.
    """
    data = await file.read()
    suffix = os.path.splitext(file.filename or "")[1] or ".wav"
    # Archive the received clip into the session's audio/ dir (only when a session is
    # active AND was started with record_audio) — before the temp file is deleted.
    voice_eid  = study_logging.next_eid()
    audio_path = study_logging.archive_audio_bytes(voice_eid, data, suffix)
    tmp = tempfile.NamedTemporaryFile(delete=False, suffix=suffix)
    tmp.write(data)
    tmp.close()
    t_asr = time.perf_counter()
    try:
        model = await asyncio.to_thread(get_whisper_model)
        lang = language.strip() or None

        def _run():
            segments, info = model.transcribe(
                tmp.name, language=lang, task="transcribe", vad_filter=True,
                # Bias decoding toward the wake word ("Nago"/"Lago"/"LECO" → "lego").
                hotwords=WAKE_WORD or None,
            )
            text = "".join(seg.text for seg in segments).strip()
            return text, info.language

        transcript, detected_lang = await asyncio.to_thread(_run)
        asr_ms = (time.perf_counter() - t_asr) * 1000.0
    except ImportError:
        return JSONResponse(status_code=500, content={
            "ok": False,
            "error": "faster-whisper not installed on server. Run: pip install faster-whisper",
        })
    except Exception as e:
        study_log("voice/error", eid=voice_eid, error=str(e),
                  asr_latency_ms=(time.perf_counter() - t_asr) * 1000.0)
        return JSONResponse(status_code=500, content={"ok": False, "error": str(e)})
    finally:
        try:
            os.unlink(tmp.name)
        except OSError:
            pass

    # Wake-word gate: classify the command on the text AFTER the wake word so
    # "lego zoom in" maps as cleanly as "zoom in". The client decides whether to
    # act based on `wake_detected` (Siri-style activation in always-on mode).
    wake_detected, command_text = strip_wake_word(transcript)
    cmd = await detect_command(command_text if wake_detected else transcript)
    print(f"[Voice] ({detected_lang}) \"{transcript}\""
          f"{' [wake]' if wake_detected else ''} → {cmd['command']}")
    _w_model, _w_device, _ = _resolve_whisper_config()
    study_log("voice/utterance", eid=voice_eid,
              asr_latency_ms=asr_ms, whisper_model=_w_model, device=_w_device,
              transcript=transcript, language=detected_lang,
              wake_detected=wake_detected,
              # `intent`/`command` are ALWAYS classified (the client needs the real command for
              # armed two-breath follow-ups, which arrive with wake_detected=false). But the server
              # can't see the client's wake window, so a wake_detected=false classification is
              # SPECULATIVE — it may be pure ambient speech the client will discard. `addressed`
              # marks the honest "the server saw a wake word on THIS utterance" signal; filter
              # analytics on addressed=true to avoid counting unaddressed speech as real chats.
              addressed=wake_detected,
              command_text=command_text if wake_detected else transcript,
              intent=cmd["intent"], command=cmd["command"],
              route=cmd.get("route"),
              classifier_latency_ms=cmd.get("classifier_latency_ms"),
              audio_path=audio_path)
    return {
        "ok":            True,
        "transcript":    transcript,
        "language":      detected_lang,
        "intent":        cmd["intent"],
        "message_type":  cmd["message_type"],
        "command":       cmd["command"],
        "wake_word":     WAKE_WORD,
        "wake_detected": wake_detected,
        "command_text":  command_text if wake_detected else transcript,
    }


def _resolve_adb_device() -> str:
    """
    Return the adb `-s` selector to use for a capture. An explicit ADB_DEVICE pin
    always wins. When it's empty (the documented "auto-pick the single attached
    device" default) resolve it live from `adb devices`:
      • 0 online  → "" (let the real command surface adb's own "no devices" error)
      • 1 online  → that serial
      • 2+ online → prefer a USB serial over a WiFi ip:port (USB is faster and more
                    reliable for the big metacam pull), warn that the rest are ignored.

    This is what makes the auto-pick promise actually hold when a headset is
    reachable over BOTH USB and WiFi at once (very common after `adb tcpip`), which
    otherwise makes a bare `adb exec-out` fail with "more than one device/emulator"
    → HTTP 500 on /capture-screenshot. Only the "device" state counts, so an
    offline/unauthorized second entry is skipped automatically.
    """
    if ADB_DEVICE:
        return ADB_DEVICE
    try:
        proc = subprocess.run([ADB_PATH, "devices"], capture_output=True, timeout=10)
    except Exception:
        return ""   # adb missing/hung — let the real command raise the clear error
    online = [
        parts[0]
        for line in proc.stdout.decode(errors="replace").splitlines()[1:]
        if len(parts := line.split()) >= 2 and parts[1] == "device"
    ]
    if len(online) <= 1:
        return online[0] if online else ""
    usb = [d for d in online if ":" not in d]   # WiFi selectors are "ip:port"
    chosen = usb[0] if usb else online[0]
    print(f"[adb] {len(online)} devices online {online}; auto-picked {chosen} "
          f"— pin ADB_DEVICE in .env to override")
    return chosen


def _adb(*args: str) -> subprocess.CompletedProcess:
    cmd = [ADB_PATH]
    dev = _resolve_adb_device()
    if dev:
        cmd += ["-s", dev]
    cmd += list(args)
    return subprocess.run(cmd, check=True, capture_output=True, timeout=30)


def _capture_via_adb(out_path: str, width: int, height: int) -> None:
    """
    Trigger HorizonOS's metacam screenshot over adb and write the composited JPEG
    to out_path. Blocking; run via asyncio.to_thread.

    LATENCY: the whole trigger → wait-for-file → wait-for-encode → fetch → cleanup
    runs in a SINGLE `adb exec-out` device-side script. The old path host-polled
    with `adb shell ls` / `adb shell stat` every 0.25s (up to ~80 separate adb.exe
    spawns on a big capture; each spawn is ~50-150ms on Windows) plus a separate
    `pull` and `rm`. Here the poll loop lives on the device (100ms, zero host
    process-spawn cost) and the finished JPEG streams straight back on stdout via
    `exec-out` (no LF/CRLF mangling), so the cost collapses to one adb invocation.

    NOTE: the metacam service reads the extras 'screenshot_width' /
    'screenshot_height' — NOT 'width' / 'height'. Output is a square, single-eye
    composited frame as long as both axes stay within the device clamp
    (v197+: 3840 wide × 2160 high → largest square = METACAM_MAX_SCREENSHOT
    = 2160); larger requests silently come back 16:9 3840×2160, so clamp.
    """
    width  = max(1, min(int(width),  METACAM_MAX_SCREENSHOT))
    height = max(1, min(int(height), METACAM_MAX_SCREENSHOT))

    # Device-side: record the newest existing file, trigger metacam, poll (100ms)
    # for a NEW file, then poll for its size to go non-zero and hold steady across
    # two reads (metacam registers the filename before it finishes encoding the
    # JPEG — the bigger the capture, the longer it stays a 0-byte placeholder),
    # then cat the bytes to stdout and delete it. Errors are flagged on stderr.
    d = SCREENSHOT_DIR
    script = (
        f'd={d}; '
        f'b=$(ls -t "$d" 2>/dev/null | head -1); '
        f'am start-service -n com.oculus.metacam/.capture.CaptureService '
        f'-a TAKE_SCREENSHOT --ei screenshot_width {width} --ei screenshot_height {height} '
        f'>/dev/null 2>&1; '
        f'n=; i=0; '
        f'while [ $i -lt 200 ]; do '
        f'c=$(ls -t "$d" 2>/dev/null | head -1); '
        f'if [ -n "$c" ] && [ "$c" != "$b" ]; then n=$c; break; fi; '
        f'sleep 0.1; i=$((i+1)); done; '
        f'if [ -z "$n" ]; then echo NOFILE 1>&2; exit 2; fi; '
        f'p=-1; i=0; '
        f'while [ $i -lt 200 ]; do '
        f's=$(stat -c %s "$d$n" 2>/dev/null); '
        f'if [ "$s" -gt 0 ] 2>/dev/null && [ "$s" = "$p" ]; then break; fi; '
        f'p=$s; sleep 0.1; i=$((i+1)); done; '
        f'if [ "$p" -le 0 ] 2>/dev/null; then echo EMPTY 1>&2; exit 3; fi; '
        f'cat "$d$n"; rm -f "$d$n"'
    )

    cmd = [ADB_PATH]
    dev = _resolve_adb_device()
    if dev:
        cmd += ["-s", dev]
    cmd += ["exec-out", script]

    proc = subprocess.run(cmd, capture_output=True, timeout=45)
    out = proc.stdout or b""

    # `adb exec-out` does NOT propagate the device command's exit code (adb's own
    # returncode is 0 as long as the transport succeeded) and folds the device-side
    # stderr into this stdout stream, so the NOFILE/EMPTY sentinels can arrive here
    # on stdout with returncode 0. Detect them explicitly — trusting rc alone would
    # write the literal bytes b"NOFILE\n" out as a 7-byte "JPEG" and return it 200
    # (silently feeding the VLM a garbage frame instead of surfacing "headset off").
    serr = (proc.stderr or b"").decode(errors="replace")
    sentinel = out.strip() if len(out) < 32 else b""   # only tiny output can be a flag
    if sentinel == b"NOFILE" or "NOFILE" in serr:
        raise RuntimeError("screenshot file did not appear (headset asleep/off-head?)")
    if sentinel == b"EMPTY" or "EMPTY" in serr:
        raise RuntimeError("screenshot stayed empty (headset asleep/off-head?)")
    if proc.returncode != 0 or not out:
        err = serr.strip() or f"rc={proc.returncode}"
        raise RuntimeError(f"adb capture failed: {err}")
    if len(out) < 512 or out[:2] != b"\xff\xd8":   # composited JPEG is always >>512B, SOI=FFD8
        raise RuntimeError(f"capture returned {len(out)} bytes, not a JPEG "
                           f"(headset off-head/asleep?)")

    with open(out_path, "wb") as f:
        f.write(out)


@app.post("/capture-screenshot")
async def capture_screenshot(width: int = 1440, height: int = 1440):
    """
    Capture the headset's composited view (passthrough + virtual content) by
    triggering HorizonOS's metacam screenshot service over adb, store it as the
    latest image (same slot the compare/verify path reads), and persist a copy
    to UPLOAD_DIR. Gives the agent a sharp on-demand frame instead of the blurry
    PCA upload. Requires the headset to be awake.

    Square output. Defaults to 1440x1440 (the metacam native default); pass
    ?width=&height= to go higher, up to METACAM_MAX_SCREENSHOT (2160x2160, the
    largest square metacam v197+ still honours) — larger values are clamped here
    so the frame STAYS SQUARE (the device would otherwise return 16:9 3840x2160).
    Returns the raw JPEG so a client can capture + preview in one request;
    filename and size are echoed in X-Filename / X-Size.
    """
    stats = state["upload_stats"]
    stats["total"] += 1
    fname = f"{int(time.time())}_metacam.jpg"
    fpath = os.path.join(UPLOAD_DIR, fname)
    t0 = time.perf_counter()
    try:
        await asyncio.to_thread(_capture_via_adb, fpath, width, height)
        with open(fpath, "rb") as f:
            data = f.read()
        state["last_image_bytes"] = data
        state["last_image_mime"]  = "image/jpeg"
        state["last_image_fname"] = fpath
        state["metacam_priority_ts"] = time.time()   # protect this frame from passthrough overwrite
        stats["successful"]  += 1
        stats["total_bytes"] += len(data)
        print(f"[Capture] {fname} ({len(data)//1024} KB) via adb metacam")
        study_log("capture/metacam", latency_ms=(time.perf_counter() - t0) * 1000.0,
                  ok=True, width=width, height=height, filename=fname,
                  error_class="none")
        return Response(
            content=data,
            media_type="image/jpeg",
            headers={"X-Filename": fname, "X-Size": str(len(data))},
        )
    except FileNotFoundError:
        stats["failed"] += 1
        study_log("capture/metacam", latency_ms=(time.perf_counter() - t0) * 1000.0,
                  ok=False, width=width, height=height, filename=fname,
                  error_class="adb-gone")
        print(f"[Capture] FAILED: adb not found at {ADB_PATH} — check ADB_PATH")
        return JSONResponse(status_code=500,
                            content={"error": f"adb not found at {ADB_PATH}"})
    except subprocess.CalledProcessError as e:
        stats["failed"] += 1
        stderr = e.stderr.decode(errors="replace").strip()
        study_log("capture/metacam", latency_ms=(time.perf_counter() - t0) * 1000.0,
                  ok=False, width=width, height=height, filename=fname,
                  error_class="adb-gone")
        print(f"[Capture] FAILED: adb command failed — {stderr}")
        print(f"[Capture] HINT: device likely disconnected (e.g. after reboot). "
              f"Reconnect adb: '{ADB_PATH} kill-server && {ADB_PATH} start-server', "
              f"then '{ADB_PATH} devices' and approve USB debugging on the headset.")
        return JSONResponse(status_code=500,
                            content={"error": "adb command failed",
                                     "stderr": stderr,
                                     "hint": "device may be disconnected after reboot; "
                                             "reconnect adb and re-approve USB debugging"})
    except Exception as e:
        stats["failed"] += 1
        # _capture_via_adb's friendly RuntimeErrors carry the device-side flag
        err_text = str(e)
        error_class = ("NOFILE" if "did not appear" in err_text
                       else "EMPTY" if "stayed empty" in err_text
                       else "adb-gone")
        study_log("capture/metacam", latency_ms=(time.perf_counter() - t0) * 1000.0,
                  ok=False, width=width, height=height, filename=fname,
                  error_class=error_class)
        print(f"[Capture] FAILED: {e}")
        print(f"[Capture] HINT: if the headset just rebooted, reconnect adb "
              f"('{ADB_PATH} kill-server && {ADB_PATH} start-server') and make sure "
              f"the headset is awake/on-head before retrying.")
        return JSONResponse(status_code=500,
                            content={"error": str(e),
                                     "hint": "if the headset just rebooted, reconnect adb "
                                             "and make sure it is awake before retrying"})


@app.get("/stats")
async def get_stats():
    s = state["upload_stats"]
    return {
        "upload_statistics": {
            "total_uploads":      s["total"],
            "successful_uploads": s["successful"],
            "failed_uploads":     s["failed"],
            "total_size_bytes":   s["total_bytes"],
        },
        "server_info": {
            "total_files_on_disk": len(os.listdir(UPLOAD_DIR)),
            "upload_directory":    UPLOAD_DIR,
        },
        "timestamp": time.time(),
    }


@app.get("/last-crop")
async def last_crop():
    """
    Return the exact image last sent to the VLM (cropped, or the full frame when
    no crop was applied), as JPEG. The crop meta (method/stage/box/frac) is echoed
    in the X-Crop-Meta header. Lets the Unity debug panel preview what the model
    actually saw. 404 until the first verify of this session.
    """
    if not os.path.exists(LAST_CROP_PATH):
        return JSONResponse(status_code=404, content={"error": "no crop yet"})
    with open(LAST_CROP_PATH, "rb") as f:
        data = f.read()
    return Response(
        content=data,
        media_type="image/jpeg",
        headers={"X-Crop-Meta": json.dumps(state.get("last_crop_meta", {})),
                 "Cache-Control": "no-store"},
    )

# ─────────────────────── RAG Endpoints ───────────────────────

@app.post("/rag/import")
async def rag_import(file: UploadFile = File(...)):
    """
    Accept a rag_store.json file and import it into ChromaDB.
    Drag the file produced by lego_tool onto this endpoint.
    """
    if not file.filename.endswith(".json"):
        return JSONResponse(status_code=400, content={"error": "Only .json files accepted"})
    try:
        tmp = tempfile.NamedTemporaryFile(delete=False, suffix=".json")
        shutil.copyfileobj(file.file, tmp)
        tmp.close()
        summary = rag_module.import_rag_store(tmp.name)
        os.unlink(tmp.name)
        return {"ok": True, **summary}
    except Exception as e:
        return JSONResponse(status_code=500, content={"error": str(e)})

@app.get("/rag/status")
async def rag_status():
    return rag_module.rag_status()

@app.delete("/rag/clear")
async def rag_clear():
    return rag_module.clear_rag()

# ─────────────────────── WebSocket ───────────────────────

# Currently-connected WS client ids (a list, not a set — the same id reconnecting
# during a network blip must not be double-removed). One headset = one client; a
# second concurrent client is logged as a study anomaly.
_ws_clients: list[str] = []


@app.websocket("/ws/{client_id}")
async def websocket_endpoint(websocket: WebSocket, client_id: str):
    await websocket.accept()
    await websocket.send_text(json.dumps({"type": "system", "echo": f"Connected as {client_id}"}))
    print(f"[WS] Client connected: {client_id}")
    _ws_clients.append(client_id)
    study_log("ws/connect", client_id=client_id, clients=list(_ws_clients))
    if len(_ws_clients) > 1:
        study_log("ws/concurrent_clients", client_id=client_id,
                  clients=list(_ws_clients))
    try:
        while True:
            raw = await websocket.receive_text()
            msg = json.loads(raw)
            if msg.get("type") != "chat":
                continue
            t_msg = time.perf_counter()

            user_text = msg.get("message", "")
            # Optional client-authoritative intent override ("command"/"verify"/"chat").
            # The client sets this to skip server classification — e.g. a pending-verify
            # re-send carrying "verify" once the user has finally attached a photo.
            intent_override = msg.get("intent")

            # The Unity client owns the true step (the user navigates locally and
            # instantly). The server's own counter, bumped by a fire-and-forget
            # /increment_step GET, can drift and lag — which made verify build its
            # prompt for the wrong step. When the client sends its step, trust it.
            client_step = msg.get("step")
            if isinstance(client_step, int) and client_step >= 1:
                state["current_step"] = client_step

            print(f"[WS] {client_id} → {user_text} (step {state['current_step']})")
            study_log("chat/request", client_id=client_id, text=user_text,
                      intent_override=intent_override, step=state["current_step"],
                      lego_model=state.get("lego_model"))
            await websocket.send_text(json.dumps({"type": "echo", "echo": user_text}))

            result = await call_vlm(user_text, intent_override=intent_override)

            # Always clear the in-memory bytes after the VLM call.
            state["last_image_bytes"] = None
            state["metacam_priority_ts"] = 0.0
            img_path = state.pop("last_image_fname", None)
            # KEEP_CAPTURES (default ON): retain the screenshot + its _crop.jpg for
            # debugging. Set KEEP_CAPTURES=0 to restore the privacy auto-delete.
            if not KEEP_CAPTURES and img_path and os.path.exists(img_path):
                os.remove(img_path)
                crop_path = os.path.splitext(img_path)[0] + "_crop.jpg"
                if os.path.exists(crop_path):
                    os.remove(crop_path)
            # Always delete passthrough frames superseded by the metacam (unwanted).
            for extra in state.get("pending_cleanup", []):
                if extra and os.path.exists(extra):
                    os.remove(extra)
            state["pending_cleanup"] = []

            print(f"[WS] reply → {result}")
            study_log("chat/reply", client_id=client_id,
                      message_type=result.get("message_type"),
                      is_complete=result.get("is_complete"),
                      confidence=result.get("confidence"),
                      latency_ms=(time.perf_counter() - t_msg) * 1000.0,
                      provider=state["model"]["provider"],
                      model=state["model"]["name"])

            await websocket.send_text(json.dumps({
                "type": "chat",
                "message": {
                    "feedback":             result.get("feedback", ""),
                    "message_type":         result.get("message_type", "current step"),
                    "step":                 result.get("step", state["current_step"]),
                    "is_complete":          result.get("is_complete", True),
                    "missing_pieces":       result.get("missing_pieces", []),
                    "required_actions":     result.get("required_actions", []),
                    "confidence":           result.get("confidence", 0),
                    "wrong_pieces":         result.get("wrong_pieces", []),
                },
                "model_name": state["model"]["name"],
                "provider":   state["model"]["provider"],
            }))

    except WebSocketDisconnect:
        print(f"[WS] Client disconnected: {client_id}")
    except Exception as e:
        print(f"[WS] Error: {e}")
        try:
            await websocket.send_text(json.dumps({"type": "error", "echo": str(e)}))
        except Exception:
            pass
    finally:
        try:
            _ws_clients.remove(client_id)
        except ValueError:
            pass
        study_log("ws/disconnect", client_id=client_id)

# ─────────────────────── Entry ───────────────────────

if __name__ == "__main__":
    import uvicorn
    uvicorn.run(app, host="0.0.0.0", port=HTTP_PORT, log_level="info")
