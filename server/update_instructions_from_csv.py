"""
update_instructions_from_csv.py — rebuild the per-step instruction store in
ChromaDB from the structured step table (the `instructions` sheet of
steps_60399_updated.xlsx; a bilingual step CSV also works).

This is the structured-source sibling of update_instructions.py. It exists because
the 60399 easy car was re-authored around the 19-step submodel structure in a
SCREEN/render frame (head = left, columns counted from the left), which does not
match the calibrated physical-frame markdown the older script parses.

Source of truth is the xlsx `instructions` sheet — edit that sheet, then re-run
this to push the changes into the RAG. The required columns are `step` (top-level
1..19, used to merge sub-steps), `node`, `part_ids`, `parts_en`, `instruction_en`;
any other columns (fly_direction, viewpoint, ...) are ignored here.

Per top-level `step` (1..19) one clean entry is written (no stale field survives):
  document  = "Step N.\nParts: <parts_en line>.\nInstruction: <instruction_en>"
  metadata  = {step_num, parts (JSON list), instruction}

Sub-steps (step 14's nose sub-assembly + slide, step 19's wheel build + mount)
are merged into their single top-level step, in row order, since the server /
RAG stay top-level (sub-step navigation is a client concern).

`parts` is the canonical [{color, name, part_id, quantity}] list the Unity
Step-Summary panel reads; it is derived from the `part_ids` column (id + color +
count) enriched with the `parts_en` names, which are in matching group order.

The shared screen-frame Orientation Frame is stored ONCE under the orientation id
(rag.ORIENTATION_ID); the server prepends it at query time.

Run from server/ with the server venv:
    .venv/Scripts/python.exe update_instructions_from_csv.py ["<path.xlsx|.csv>" [model_id]]
"""

import csv
import json
import re
import sys
from collections import OrderedDict
from pathlib import Path

import rag as rag_module

# Default source = the `instructions` sheet of the project's step workbook.
DEFAULT_SRC = (
    Path(__file__).resolve().parent.parent
    / "data"
    / "step_tables"
    / "steps_60399_updated.xlsx"
)
SHEET = "instructions"

SRC = sys.argv[1] if len(sys.argv) > 1 else str(DEFAULT_SRC)
MODEL_ID = sys.argv[2] if len(sys.argv) > 2 else "car_easy"

# Screen-frame orientation, matching how the CSV authors every step: a fixed
# render viewpoint with the car head on the LEFT and columns counted from the
# left. Kept viewpoint-anchored but still leans on attachment/mirroring so the
# oblique three-quarter angle can't be read off raw pixels.
ORIENTATION_FRAME_60399 = (
    "Read every placement from the fixed reference render — a three-quarter view, "
    "by default from the Left-Front, with a few steps noting a Left-Rear camera "
    "(use whichever the step names). In this fixed frame the car's long axis runs "
    "left-to-right: the head/front — the narrow end the steering wheel faces — is on "
    "the LEFT, and the tail/back — the end with the black rear wing — is on the RIGHT. "
    "Head and tail are only locked once the steering wheel appears in Step 3, so for "
    "Steps 1-2 just keep the long axis horizontal. Count stud columns from the left "
    "(head) end toward the right unless a step says to count from the right. "
    "'Horizontal' and 'vertical' describe how one piece's long axis sits in this frame. "
    "When a step calls a pair 'front-back symmetric' or 'left-right symmetric', it means "
    "a mirror-image pair placed symmetrically across the car's centerline; because the "
    "render is an oblique three-quarter angle, such a pair can look shifted on screen, so "
    "always confirm a piece by how it attaches to the piece beneath it and by whether the "
    "two pieces mirror each other, never by raw screen position alone. Colors and part "
    "numbers come from the parts list."
)

# 77243 (hard car) frame: instructions adapted from the Bricks-for-the-Blind text
# steps, re-split to the system nav stops (official-steps structure, 76 top steps /
# 190 stops) and re-worded per step so every direction already matches the step's
# configured reveal viewpoint (ViewpointConfig_viewpoint_77243).
ORIENTATION_FRAME_77243 = (
    "Read every placement from the fixed reference render — an oblique three-quarter "
    "view. The wording is written in the render's OWN frame and already matches the "
    "camera of the current step: LEFT/RIGHT mean screen left/right, FRONT means the "
    "near side (toward the viewer), BACK means the far side, UP is toward the ceiling. "
    "The camera can change between steps and the wording always follows the current "
    "render, so never carry a direction over from a previous step. The car's long axis "
    "runs left-to-right on screen; which end is the nose depends on the camera. "
    "Placements count stud ROWS (front to back) and COLUMNS (left to right), e.g. 'the "
    "2nd column from the right'. 'ppp' means the previously placed piece. A 'stud' is "
    "the bump on top of a piece; an 'anti-stud' is the underside that accepts studs; "
    "plates have studs, tiles are smooth on top; a jumper plate is a 1x2 plate with a "
    "single centered stud. Steps that begin \"Let's make a part!\" build a sub-assembly "
    "off the model in its own local frame ('in front of you' = on the workbench) until "
    "a later step mounts it onto the car. 'Repeat symmetrically' means a mirror-image "
    "copy across the car's centerline. Because the render is an oblique three-quarter "
    "angle, a symmetric pair can look shifted on screen, so always confirm a piece by "
    "how it attaches to the pieces beneath and around it and by whether paired pieces "
    "mirror each other, never by raw screen position alone. Colors and part numbers "
    "come from the parts list."
)

ORIENTATION_FRAMES = {
    "car_easy": ORIENTATION_FRAME_60399,
    "car_hard": ORIENTATION_FRAME_77243,
}


def parse_part_token(tok: str):
    """'11208_Light Bluish Gray_1' -> ('11208', 'Light Bluish Gray')."""
    tok = tok.strip()
    # Strip a trailing '_<digits>' instance index, but only when an id_color
    # underscore still remains (so '3829c01' is never mistaken for an index).
    m = re.match(r"(.+?)_(\d+)$", tok)
    if m and "_" in m.group(1):
        tok = m.group(1)
    if "_" in tok:
        pid, color = tok.split("_", 1)
    else:
        pid, color = tok, ""
    return pid.strip(), color.strip()


def clean_name(seg: str, pid: str, color: str) -> str:
    """'Orange plate 1x4 x2' -> 'plate 1x4' (color/id/qty stripped)."""
    name = seg.strip()
    name = re.sub(r"\s+x\d+\b", "", name)                       # drop 'xN' quantity
    name = re.sub(r"\s*\(same part as Step \d+\)", "", name)    # drop cross-ref note
    if pid:
        name = re.sub(r"\s*\(\s*" + re.escape(pid) + r"\s*\)", "", name)  # '(18980)'
        name = re.sub(r"\b" + re.escape(pid) + r"\b", "", name)           # bare '11208'
    if color and name.startswith(color):
        name = name[len(color):]
    return re.sub(r"\s{2,}", " ", name).strip(" ,")


def read_rows(src: str):
    """Load the step table from an .xlsx `instructions` sheet or a .csv as
    a list of {column: str} dicts (blank cells → '')."""
    if str(src).lower().endswith(".xlsx"):
        import openpyxl
        ws = openpyxl.load_workbook(src, read_only=True, data_only=True)[SHEET]
        data = list(ws.iter_rows(values_only=True))
        header = [str(h).strip() for h in data[0]]
        rows = []
        for raw in data[1:]:
            if not any(c not in (None, "") for c in raw):   # skip blank rows
                continue
            rows.append({h: ("" if v is None else str(v)) for h, v in zip(header, raw)})
        return rows
    with open(src, encoding="utf-8-sig", newline="") as f:
        return [{k: (v or "") for k, v in r.items()} for r in csv.DictReader(f)]


def _collect(rows):
    """Merge one or more rows -> (parts_line, instruction, parts_list). Used for a whole top-level step
    (build_step) AND for a single sub-step row (build_substeps), so both stay in exact agreement."""
    parts_en_segs, instructions, pid_tokens = [], [], []
    for r in rows:
        for seg in r["parts_en"].split(";"):
            seg = seg.strip()
            if seg and not seg.startswith("("):   # skip '(mount ...)' slide notes
                parts_en_segs.append(seg)
        if r["instruction_en"].strip():
            instructions.append(r["instruction_en"].strip())
        pid_tokens += [t for t in r["part_ids"].split(";") if t.strip()]

    # Group part ids first-appearance order -> color + quantity.
    groups = OrderedDict()
    for t in pid_tokens:
        pid, color = parse_part_token(t)
        if pid not in groups:
            groups[pid] = {"color": color, "part_id": pid, "quantity": 0, "name": ""}
        groups[pid]["quantity"] += 1

    # parts_en segments are in the same group order -> attach names.
    parts_list = list(groups.values())
    for entry, seg in zip(parts_list, parts_en_segs):
        entry["name"] = clean_name(seg, entry["part_id"], entry["color"])
    for entry in parts_list:                       # order keys for readability
        entry_order = {k: entry[k] for k in ("color", "name", "part_id", "quantity")}
        entry.clear(); entry.update(entry_order)

    parts_line = "; ".join(parts_en_segs)
    instruction = "\n".join(instructions)
    return parts_line, instruction, parts_list


def build_step(rows):
    """Merge a top-level step's rows -> (parts_line, instruction, parts_list)."""
    return _collect(rows)


def build_substeps(rows):
    """Per-ROW sub-step entries in authored order: [{node, instruction, parts_line, parts}], skipping rows
    with neither instruction nor parts. This is what lets the server answer
    GET /instructions/{step}?sub=<node> with a single leaf/slide's text (e.g. step_14_01_02) instead of the
    whole merged step. The `node` matches the scene node the client reports (StepView.SubStepNodeName): a
    leaf-only group for a reveal, or the submodel boundary node for a slide/mount row."""
    out = []
    for r in rows:
        node = (r.get("node") or "").strip()
        parts_line, instruction, parts_list = _collect([r])
        if not node or (not instruction and not parts_list):
            continue
        out.append({"node": node, "instruction": instruction,
                    "parts_line": parts_line, "parts": parts_list})
    return out


def main():
    if MODEL_ID not in ORIENTATION_FRAMES:
        sys.exit(f"No orientation frame defined for model '{MODEL_ID}' "
                 f"(known: {', '.join(ORIENTATION_FRAMES)})")
    rows = read_rows(SRC)
    by_step = OrderedDict()
    for r in rows:
        by_step.setdefault(int(r["step"]), []).append(r)
    where = f"{Path(SRC).name} (sheet '{SHEET}')" if str(SRC).lower().endswith(".xlsx") else Path(SRC).name
    print(f"Parsed {len(by_step)} top-level steps from {where}")

    coll_name = rag_module.set_active_model(MODEL_ID)
    print(f"Target model '{MODEL_ID}' → collection '{coll_name}'")
    collection = rag_module._get_collection()

    old_ids = collection.get(include=[])["ids"]
    if old_ids:
        collection.delete(ids=old_ids)
        print(f"Cleared {len(old_ids)} old entries")

    ids, docs, metas = [], [], []
    for n in sorted(by_step):
        parts_line, instruction, parts_list = build_step(by_step[n])
        substeps = build_substeps(by_step[n])
        document = f"Step {n}.\nParts: {parts_line}.\nInstruction: {instruction}"
        ids.append(f"step_{n}")
        docs.append(document)
        metas.append({
            "step_num":    n,
            "parts":       json.dumps(parts_list, ensure_ascii=False),
            "instruction": instruction,
            # Per-sub-step text (row order) for the sub-step-aware panel; merged doc/instruction above are
            # the no-`sub` fallback so older clients and flat/unauthored stops are unaffected.
            "substeps":    json.dumps(substeps, ensure_ascii=False),
        })

    ids.append(rag_module.ORIENTATION_ID)
    docs.append(ORIENTATION_FRAMES[MODEL_ID])
    metas.append({"kind": "orientation"})

    collection.add(ids=ids, documents=docs, metadatas=metas)
    print(f"Added {len(by_step)} steps (clean) + orientation frame")
    print(f"Collection now holds {collection.count()} entries "
          f"({rag_module.rag_status()['step_count']} steps).")

    for n in (1, 3, 14, 19):
        ex = rag_module.query_by_step(n)
        if not ex:
            continue
        subs = json.loads(ex.get("substeps", "[]"))
        print(f"\n--- Step {n} ---")
        print("document:\n", ex["document"])
        print("parts:", ex["parts"])
        print(f"substeps ({len(subs)}):", [s["node"] for s in subs])

    # Re-bake the on-device instruction mirror so the Unity Step-Summary panel doesn't silently ship
    # stale text (the panel reads Resources/Instructions/<model>.json, not the server, at runtime).
    # Skips gracefully on a server-only machine (no unity/ project); there, rebuild the APK on the dev box.
    print("\n[mirror] refreshing the on-device instruction JSON …")
    try:
        import export_instructions_unity
        export_instructions_unity.main()
        print("[mirror] done — REBUILD THE APK to ship the updated instruction text to devices.")
    except SystemExit as e:
        print(f"[mirror] skipped Unity export: {e}")
    except Exception as e:
        print(f"[mirror] Unity export FAILED (fix, then run export_instructions_unity.py): {e}")


if __name__ == "__main__":
    main()
