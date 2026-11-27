"""
rag_builder.py  —  LEGO Instruction RAG Store Generator

Pipeline:
  PDF  →  per-page PNG (via PyMuPDF)
       →  Claude Vision API  (structured description per step)
       →  rag_store.json  (RAG knowledge base for VLM assistance)

Usage:
  python rag_builder.py path/to/instructions.pdf --output rag_store.json
  python rag_builder.py path/to/instructions.pdf --output rag_store.json --api-key sk-ant-...

The generated JSON is consumed by rag_query.py at runtime.
Each step entry gives the VLM context: which parts, where they go,
how to orient them, and how to verify correctness.
"""

import os
import re
import json
import base64
import argparse
from pathlib import Path
from datetime import datetime

import anthropic

try:
    import fitz  # pip install pymupdf
    HAS_PYMUPDF = True
except ImportError:
    HAS_PYMUPDF = False


# ─── Prompt ─────────────────────────────────────────────────────────────────

STEP_PROMPT = """\
You are analyzing page {step_num} of a LEGO instruction manual for a Formula 1 racing car (set 60399).

The image contains:
- Large bold number "{step_num}" in the top-left corner (the step number)
- A small inset box (top-left area) showing only the NEW parts to add this step, with quantity labels "1x", "2x", etc.
- A large isometric 3D view of the COMPLETE assembly after this step, with the newly added parts highlighted by a red outline

Known parts added this step (from 3-D model data): {part_hints}

Return a JSON object with EXACTLY these fields — no extra keys, no markdown fences:

{{
  "step_number": <integer>,
  "parts_added": [
    {{
      "quantity": <integer>,
      "color": "<color name, e.g. black / orange / lime green / light gray / transparent red>",
      "lego_name": "<official LEGO piece name, e.g. Plate 1x4 / Slope 45° 1x2 / Brick 2x2 / Tyre 30.4x14>",
      "part_id": "<LEGO part number if known, else empty string>",
      "shape_cues": "<2-3 visual features to identify this piece in the inset box>"
    }}
  ],
  "action": "<imperative sentence: exactly what physical action to perform, naming color+shape+destination>",
  "placement_location": "<precise spatial description using front/rear/left/right/top/bottom relative to the car body>",
  "orientation": "<how the piece is oriented: stud-side up or down, slope direction relative to car front, rotation angle if applicable>",
  "connection": "<how it physically connects: press onto studs / clip onto post / push onto axle pin / slide into groove>",
  "reference_landmark": "<an already-built piece the user can use as a positioning guide>",
  "result_description": "<what the assembly looks like AFTER this step — list colors, shapes, and positions visible in the main isometric view>",
  "verification_check": "<one concrete visual test: what should be true if placement is correct>",
  "error_to_avoid": "<the single most likely mistake: wrong piece, wrong location, wrong orientation>",
  "car_region": "<which car region is being built: chassis / cockpit_interior / windshield / roof / sidepods / nose_cone / rear_wing / front_wing / wheels>"
}}

Directions reference frame: front = pointed nose end, rear = spoiler end, left = driver left side, right = driver right side.
Be precise and specific. Every field must be filled in — no nulls or empty strings except part_id.
"""


# ─── Known part names ────────────────────────────────────────────────────────

PART_NAMES = {
    "65202":  "Car Chassis Base Frame 4×14 with Wheel Arch Cutouts",
    "3710":   "Plate 1×4",
    "85984":  "Slope 30° 1×2",
    "3829c01":"Steering Wheel with Round Plate 1×1",
    "3003":   "Brick 2×2",
    "3660b":  "Slope Inverted 45° 2×2",
    "3069a":  "Flat Tile 1×2",
    "3040b":  "Slope 45° 1×2",
    "77845":  "Flat Tile 2×2",
    "3022":   "Plate 2×2",
    "60470b": "Plate 2×2 with Two Holes",
    "15573":  "Plate 1×2 with Groove",
    "64225":  "Slope Curved 2×4",
    "98834":  "Spoiler Rear Wing 4×2",
    "11477":  "Slope Curved 2×1",
    "44126":  "Plate Curved 4×1",
    "18980":  "Slope Curved 6×4",
    "54200":  "Slope 30° 1×1",
    "4045b":  "Mudguard Fender 2×4",
    "11208":  "Wheel Rim 30.4×20",
    "11209":  "Tyre 30.4×14 VR",
}


# ─── Helpers ─────────────────────────────────────────────────────────────────

def page_to_base64(pdf_path: str, page_index: int, dpi: int = 150) -> str:
    """Render a PDF page to PNG and return as base64."""
    doc = fitz.open(pdf_path)
    page = doc[page_index]
    mat = fitz.Matrix(dpi / 72, dpi / 72)
    pix = page.get_pixmap(matrix=mat, colorspace=fitz.csRGB)
    img_bytes = pix.tobytes("png")
    doc.close()
    return base64.standard_b64encode(img_bytes).decode()


def extract_json(text: str) -> dict:
    """Pull the first {...} block out of a model response."""
    start = text.find("{")
    end = text.rfind("}") + 1
    if start >= 0 and end > start:
        try:
            return json.loads(text[start:end])
        except json.JSONDecodeError:
            # Try to repair common issues (trailing commas)
            cleaned = re.sub(r",\s*([}\]])", r"\1", text[start:end])
            return json.loads(cleaned)
    raise ValueError(f"No JSON found in response: {text[:200]}")


# ─── Core generation ─────────────────────────────────────────────────────────

def describe_step(client: anthropic.Anthropic,
                  image_b64: str,
                  step_num: int,
                  part_ids: list) -> dict:
    """Call Claude Vision to produce a structured description for one step."""
    if part_ids:
        hints = ", ".join(
            f"{pid} ({PART_NAMES.get(pid, 'unknown')})" for pid in part_ids
        )
    else:
        hints = "not available"

    prompt = STEP_PROMPT.format(step_num=step_num, part_hints=hints)

    response = client.messages.create(
        model="claude-sonnet-4-6",
        max_tokens=1200,
        messages=[
            {
                "role": "user",
                "content": [
                    {
                        "type": "image",
                        "source": {
                            "type": "base64",
                            "media_type": "image/png",
                            "data": image_b64,
                        },
                    },
                    {"type": "text", "text": prompt},
                ],
            }
        ],
    )

    raw = response.content[0].text
    data = extract_json(raw)
    data["page_number"] = step_num
    data["part_ids_from_dae"] = part_ids
    return data


# ─── Public entry point ──────────────────────────────────────────────────────

def build_rag_store(pdf_path: str,
                    output_path: str,
                    step_parts: dict | None = None,
                    api_key: str | None = None,
                    progress_callback=None) -> dict:
    """
    Full pipeline: PDF → per-step descriptions → rag_store.json.

    Args:
        pdf_path:           Path to LEGO instruction PDF (1 page = 1 step).
        output_path:        Destination JSON file.
        step_parts:         {step_number: [part_id, ...]} mapping from converter.py.
        api_key:            Anthropic API key (falls back to ANTHROPIC_API_KEY env var).
        progress_callback:  Optional callable(current, total, status) called after each step.
                            status is 'ok' or 'error'.

    Returns:
        The complete rag_store dict (also written to output_path).
    """
    if not HAS_PYMUPDF:
        raise ImportError(
            "PyMuPDF is required to convert PDF pages to images.\n"
            "Install it with:  pip install pymupdf"
        )

    client = anthropic.Anthropic(
        api_key=api_key or os.environ.get("ANTHROPIC_API_KEY")
    )

    doc = fitz.open(pdf_path)
    total_pages = len(doc)
    doc.close()

    print(f"[RAG] {total_pages} steps found in {Path(pdf_path).name}")

    store = {
        "metadata": {
            "source_pdf":   Path(pdf_path).name,
            "total_steps":  total_pages,
            "generated_at": datetime.now().isoformat(timespec="seconds"),
            "model":        "claude-sonnet-4-6",
            "set_name":     "LEGO 60399 Formula 1 Racing Car",
        },
        "steps": {},
    }

    for page_idx in range(total_pages):
        step_num = page_idx + 1
        parts = (step_parts or {}).get(step_num, [])
        print(f"  Step {step_num:>2}/{total_pages} … ", end="", flush=True)

        status = "ok"
        try:
            image_b64 = page_to_base64(pdf_path, page_idx)
            desc = describe_step(client, image_b64, step_num, parts)
            store["steps"][str(step_num)] = desc
            print("done")
        except Exception as exc:
            status = "error"
            print(f"ERROR — {exc}")
            store["steps"][str(step_num)] = {
                "step_number":       step_num,
                "page_number":       step_num,
                "part_ids_from_dae": parts,
                "error":             str(exc),
            }

        # Persist incrementally so a partial run is still usable
        Path(output_path).write_text(
            json.dumps(store, indent=2, ensure_ascii=False), encoding="utf-8"
        )

        if progress_callback:
            progress_callback(step_num, total_pages, status)

    print(f"[RAG] Store saved → {output_path}")
    return store


# ─── CLI ─────────────────────────────────────────────────────────────────────

if __name__ == "__main__":
    parser = argparse.ArgumentParser(
        description="Generate a RAG knowledge base from a LEGO instruction PDF."
    )
    parser.add_argument("pdf_path", help="Path to the LEGO instruction PDF")
    parser.add_argument(
        "--output", "-o",
        default="rag_store.json",
        help="Output JSON file path (default: rag_store.json)",
    )
    parser.add_argument(
        "--api-key",
        help="Anthropic API key (or set ANTHROPIC_API_KEY environment variable)",
    )
    args = parser.parse_args()

    # Optionally load step→parts mapping from the existing converter
    step_parts = None
    try:
        import sys
        sys.path.insert(0, str(Path(__file__).parent))
        from converter import _build_steps_from_dae
        step_parts = _build_steps_from_dae([])
        print("[RAG] Loaded step→part mapping from converter.py")
    except Exception:
        print("[RAG] converter.py not available — proceeding without part hints")

    build_rag_store(args.pdf_path, args.output, step_parts, args.api_key)
