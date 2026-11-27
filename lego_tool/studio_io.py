"""
studio_io.py
Read the authoritative step structure straight out of a BrickLink Studio
project file (`.io`) — or a raw LDraw `.ldr` — instead of re-deriving steps
from the instruction PDF.

A `.io` is a ZIP whose `model.ldr` is a plain LDraw file:

    1 <colorCode> x y z  a b c d e f g h i  <part>.dat   ← one placed part
    0 STEP                                                ← step boundary
    0 ROTSTEP <x> <y> <z> <mode>                          ← rotate + step boundary

Parts appear in build order, which is the SAME order Studio uses when it
writes the `.dae` (its `Inner-Node-…-N` nodes), so the two can be joined by
position. From the LDR we recover, per part:

    part_id     e.g. '3040b'          (LDraw id, used as the BrickLink itemNo)
    color_code  e.g. '27'             (LDraw colour code)
    color_name  e.g. 'Lime'           (resolved via ldraw_colors.json)

returned grouped into steps that preserve Studio's structure exactly.
"""

import re
import json
import zipfile
from pathlib import Path

_COLOR_MAP = None


def load_color_map() -> dict:
    """LDraw colour code (str) → colour name, loaded from the bundled table."""
    global _COLOR_MAP
    if _COLOR_MAP is None:
        path = Path(__file__).with_name("ldraw_colors.json")
        try:
            with open(path, encoding="utf-8") as f:
                _COLOR_MAP = json.load(f)
        except FileNotFoundError:
            _COLOR_MAP = {}
    return _COLOR_MAP


def color_name_for(code: str) -> str:
    """Resolve an LDraw colour code to a name, falling back to 'Color<code>'."""
    cmap = load_color_map()
    return cmap.get(str(code), f"Color{code}")


def _read_ldr_text(io_or_ldr_path: str) -> tuple:
    """
    Return (ldr_text, model_name_hint).
    Accepts a `.io` (zip containing model.ldr) or a raw `.ldr` file.
    """
    p = Path(io_or_ldr_path)
    name_hint = p.stem
    if zipfile.is_zipfile(io_or_ldr_path):
        with zipfile.ZipFile(io_or_ldr_path) as z:
            names = z.namelist()
            # prefer model.ldr; otherwise first .ldr that isn't an expanded dump
            target = "model.ldr" if "model.ldr" in names else next(
                (n for n in names if n.lower().endswith(".ldr")), None)
            if target is None:
                raise ValueError(f"No .ldr found inside {io_or_ldr_path}")
            text = z.read(target).decode("utf-8", "replace")
    else:
        text = p.read_text(encoding="utf-8", errors="replace")
    return text, name_hint


def parse_io(io_or_ldr_path: str, itemno_overrides: dict = None) -> dict:
    """
    Parse a Studio `.io`/`.ldr` into ordered steps.

    Returns:
      {
        'model_name': str,
        'steps': [                       # 1-based step index = list position + 1
          [ {'index': int,               # global build order (matches DAE node order)
             'part_id': str,             # '3040b'
             'item_no': str,             # itemNo for naming (== part_id unless overridden)
             'color_code': str,          # '27'
             'color_name': str},         # 'Lime'
            ... ],
          ...
        ],
        'parts': [ ...same dicts, flat, in build order... ],
      }
    """
    itemno_overrides = itemno_overrides or {}
    text, name_hint = _read_ldr_text(io_or_ldr_path)

    model_name = name_hint
    steps = []
    current = []
    flat = []
    build_index = 0
    submodel_refs = 0

    def close_step():
        nonlocal current
        if current:                       # skip empty steps (consecutive boundaries)
            steps.append(current)
            current = []

    for raw in text.splitlines():
        line = raw.strip().lstrip("﻿")
        if not line:
            continue
        tokens = line.split(None, 1)
        ltype = tokens[0]

        if ltype == "0":
            rest = tokens[1] if len(tokens) > 1 else ""
            upper = rest.upper()
            if upper == "STEP" or upper.startswith("ROTSTEP"):
                close_step()
            elif upper.startswith("NAME:"):
                model_name = rest[5:].strip() or model_name
            elif upper.startswith("FILE "):
                # multi-document LDR: once we've collected the main model, stop.
                if flat:
                    break
            continue

        if ltype == "1":
            # 1 <color> x y z  a..i  <file>  → split off the 14 numeric-ish fields
            parts = line.split(None, 14)
            if len(parts) < 15:
                continue
            color_code = parts[1]
            filename = parts[14].strip()
            part_id = re.sub(r"\.(dat|ldr|DAT|LDR)$", "", filename)
            if filename.lower().endswith(".ldr"):
                submodel_refs += 1        # nested submodel — flagged, see note below
            item_no = itemno_overrides.get(part_id, part_id)
            rec = {
                "index": build_index,
                "part_id": part_id,
                "item_no": item_no,
                "color_code": color_code,
                "color_name": color_name_for(color_code),
            }
            current.append(rec)
            flat.append(rec)
            build_index += 1

    close_step()

    result = {"model_name": model_name, "steps": steps, "parts": flat}
    if submodel_refs:
        result["_submodel_refs"] = submodel_refs   # caller may warn: join-by-order unsafe
    return result


if __name__ == "__main__":
    import sys
    data = parse_io(sys.argv[1])
    print(f"model: {data['model_name']}")
    print(f"steps: {len(data['steps'])}, parts: {len(data['parts'])}")
    for i, step in enumerate(data["steps"], 1):
        names = [f"{p['item_no']}_{p['color_name']}" for p in step]
        print(f"  step_{i}: {names}")
