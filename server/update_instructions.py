"""
update_instructions.py — rebuild the per-step instruction store in ChromaDB
from the calibrated plaintext file (lego_60399_assembly_plaintext_en.md).

Each step entry is deleted and re-added clean (no stale metadata survives):
  document  = "Step N.\nParts: <parts line>.\nInstruction: <placement text>"
  metadata  = {step_num, parts (JSON list), instruction}

The needed parts are pulled out of each "Parts:" line into a structured
`parts` field: [{"color", "name", "part_id", "quantity"}, ...]. The Parts line
is ALSO kept inside the document so the VLM sees part names/IDs.

The shared "Orientation Frame" is stored ONCE under id "orientation_frame";
the server prepends it at query time (rag.get_orientation_frame).

Run from the server/ directory with the server venv:
    .venv/Scripts/python.exe update_instructions.py "<path-to>.md" [model_id]

model_id selects the target collection (default 'car_easy' → the existing 'lego_assembly'
collection; other ids → 'lego_assembly_<id>'), matching how the server picks it. NOTE:
KNOWN_COLORS and the step-1 pre-assembled-chassis heuristic below are tuned for the 60399
(car_easy) source — authoring a different model will need per-model adjustments there.
"""

import json
import re
import sys
from pathlib import Path

import rag as rag_module

SRC = sys.argv[1] if len(sys.argv) > 1 else (
    r"D:\CHEN ZIANG\Study\VU\Final Thesis\Ziang Chen\lego_60399_assembly_plaintext_en.md"
)
MODEL_ID = sys.argv[2] if len(sys.argv) > 2 else "car_easy"

# Longest-first so "Light Bluish Gray" wins over "Light Gray".
KNOWN_COLORS = sorted(
    ["Light Bluish Gray", "Light Gray", "Trans-Red", "Orange", "Black", "Lime"],
    key=len, reverse=True,
)


def split_blocks(md_text: str) -> list[str]:
    blocks, cur = [], []
    for ln in md_text.splitlines():
        if ln.strip() == "":
            if cur:
                blocks.append("\n".join(cur).strip())
                cur = []
        else:
            cur.append(ln.rstrip())
    if cur:
        blocks.append("\n".join(cur).strip())
    return blocks


def parse(md_text: str):
    """Return (orientation_frame, {step_num: step_text})."""
    blocks = split_blocks(md_text)
    orientation = ""
    steps: dict[int, str] = {}
    i = 0
    while i < len(blocks):
        b = blocks[i]
        if b == "Orientation Frame":
            orientation = blocks[i + 1] if i + 1 < len(blocks) else ""
            i += 2
            continue
        if b.startswith("Color / Part-Number Quick Reference"):
            i += 2
            continue
        m = re.match(r"^Step\s+(\d+)\s*$", b)
        if m:
            steps[int(m.group(1))] = blocks[i + 1] if i + 1 < len(blocks) else ""
            i += 2
            continue
        i += 1
    return orientation, steps


def parse_part(segment: str) -> dict:
    """'Light Gray steering-wheel base (3829c01), 1 piece' → structured dict."""
    seg = segment.strip()
    quantity = 1
    qm = re.search(r"(\d+)\s*pieces?\s*$", seg)
    if qm:
        quantity = int(qm.group(1))
        seg = seg[:qm.start()]
    desc = seg.rstrip(", ").strip()

    part_id = ""
    pm = re.search(r"\(([\w]+)\)", desc)
    if pm:
        part_id = pm.group(1)
        desc = (desc[:pm.start()] + desc[pm.end():]).strip()

    color = ""
    for c in KNOWN_COLORS:
        if desc.startswith(c):
            color = c
            desc = desc[len(c):].strip()
            break

    return {"color": color, "name": desc, "part_id": part_id, "quantity": quantity}


def split_parts(step_num: int, step_text: str):
    """Return (parts_line, instruction, parts_list)."""
    if step_text.startswith("Parts:"):
        m = re.match(r"Parts:\s*(.*?pieces?)\.\s+(.*)", step_text, re.S)
        if not m:
            raise ValueError(f"Step {step_num}: could not split Parts/Instruction")
        parts_line = m.group(1).strip()
        instruction = m.group(2).strip()
        parts_list = [parse_part(s) for s in parts_line.split(";") if s.strip()]
        return parts_line, instruction, parts_list

    # Step 1 has no explicit "Parts:" line — it's the pre-assembled chassis.
    pm = re.search(r"\((\d+)\b", step_text)
    chassis_id = pm.group(1) if pm else ""
    parts_list = [{
        "color": "Black", "name": "pre-assembled chassis (main baseplate)",
        "part_id": chassis_id, "quantity": 1,
    }]
    parts_line = f"Black pre-assembled chassis ({chassis_id}), 1 piece (pre-assembled)"
    return parts_line, step_text, parts_list


def main():
    md = Path(SRC).read_text(encoding="utf-8")
    orientation, steps = parse(md)
    print(f"Parsed {len(steps)} steps + orientation frame from {Path(SRC).name}")
    if not steps or not orientation:
        raise SystemExit("Missing steps or orientation frame — aborting.")

    coll_name = rag_module.set_active_model(MODEL_ID)   # select this model's collection
    print(f"Target model '{MODEL_ID}' → collection '{coll_name}'")
    collection = rag_module._get_collection()

    # Wipe everything (steps + any prior orientation) so no old field survives.
    old_ids = collection.get(include=[])["ids"]
    if old_ids:
        collection.delete(ids=old_ids)
        print(f"Cleared {len(old_ids)} old entries")

    ids, docs, metas = [], [], []
    for n in sorted(steps):
        parts_line, instruction, parts_list = split_parts(n, steps[n])
        document = f"Step {n}.\nParts: {parts_line}.\nInstruction: {instruction}"
        ids.append(f"step_{n}")
        docs.append(document)
        metas.append({
            "step_num":    n,
            "parts":       json.dumps(parts_list, ensure_ascii=False),
            "instruction": instruction,
        })

    # Orientation frame stored once; server prepends it at query time.
    ids.append(rag_module.ORIENTATION_ID)
    docs.append(orientation)
    metas.append({"kind": "orientation"})

    collection.add(ids=ids, documents=docs, metadatas=metas)
    print(f"Added {len(steps)} steps (clean) + orientation frame")
    print(f"Collection now holds {collection.count()} entries "
          f"({rag_module.rag_status()['step_count']} steps).")

    # Show one example for eyeballing.
    ex = rag_module.query_by_step(3)
    print("\n--- Step 3 example ---")
    print("document:\n", ex["document"])
    print("parts:", ex["parts"])


if __name__ == "__main__":
    main()
