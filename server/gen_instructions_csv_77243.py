"""
gen_instructions_csv_77243.py — build instructions_77243.csv (the car_hard
instruction table) from two sources:

  1. 77243_instructions_updated.docx  (already extracted to _77243_doc_paras.txt
     as 'style|text' lines) — per docx-step "Parts:" line + instruction text,
     each docx step tagged "(global G)" or "(global G1-G2)".
  2. steps_77243_updated.xlsx sheet `steps_185` — global step -> top-level step
     (top_step) + per-global piece tokens ('3023_Red_1' = pid_color_instance).

Output CSV columns match update_instructions_from_csv.py: step (top-level int,
1..79), node, part_ids, parts_en, instruction_en. To keep that script's
zip(pid-groups, parts_en-segments) alignment exact, ALL part_ids and a
pre-grouped parts_en (one segment per pid group, first-appearance order,
quantity rewritten to the group total) are emitted on the FIRST row of each
top-level step; the remaining rows carry only instruction_en.

Alignment is verified instance-wise: every docx step's parts segments are
expanded by their trailing ' xN' and paired 1:1 with the piece tokens of its
global steps; any count or color mismatch is reported and fails the run.

Run from server/:  .venv/Scripts/python.exe gen_instructions_csv_77243.py
"""

import csv
import re
import sys
from collections import OrderedDict
from pathlib import Path

import openpyxl

from update_instructions_from_csv import parse_part_token

HERE = Path(__file__).resolve().parent
PARAS_TXT = HERE / "_archive" / "_77243_doc_paras.txt"
XLSX = HERE.parent / "steps_77243_updated.xlsx"
OUT_CSV = HERE / "instructions_77243.csv"

# token colors -> acceptable segment color spellings (lowercased) when they differ
COLOR_ALIASES = {
    "dark bluish gray": ["dark bluish gray", "dark-grey", "dark grey", "dark gray"],
    "light bluish gray": ["light bluish gray", "light-grey", "light grey", "light gray"],
    "trans-clear": ["trans-clear", "trans clear", "transparent"],
}

# global 114 = the halo hoop, exported as '____flexiblesubmodel__rope__copy__10'
# (dropped to None in steps_185, junk placeholder in the docx parts line).
# Synthesize a parseable token + readable segment; the '(Table anomaly ...)'
# authoring note in that step's instruction is stripped below.
TOKEN_OVERRIDES = {114: ["flexrope_Black"]}
SEG_OVERRIDES = {111: [("Black bendable bar 8L (halo hoop)", 1)]}


def parse_docx_steps():
    """[{n, globals, parts_segs [(text, qty)], instruction}] from the paras dump."""
    steps, cur = [], None
    for line in PARAS_TXT.read_text(encoding="utf-8").splitlines():
        style, _, text = line.partition("|")
        text = text.strip()
        m = re.match(r"Step\s+(\d+)\s+\(global\s+(\d+)(?:-(\d+))?\)", text)
        if style == "Heading3" and m:
            g1, g2 = int(m.group(2)), int(m.group(3) or m.group(2))
            cur = {"n": int(m.group(1)), "globals": list(range(g1, g2 + 1)),
                   "parts_segs": [], "instruction": []}
            steps.append(cur)
            continue
        if cur is None or not text:
            continue
        if text.startswith("Parts:"):
            for seg in text[len("Parts:"):].split(";"):
                seg = seg.strip().rstrip(".")
                if not seg or seg.startswith("("):   # '(sub-assembly attach)' notes
                    continue
                qm = re.search(r"\s+x(\d+)$", seg)
                qty = int(qm.group(1)) if qm else 1
                base = re.sub(r"\s+x\d+$", "", seg)
                cur["parts_segs"].append((base, qty))
        else:
            cur["instruction"].append(text)
    for s in steps:
        s["instruction"] = re.sub(r"\s*\(Table anomaly:[^)]*\)", "",
                                  " ".join(s["instruction"])).strip()
        if s["n"] in SEG_OVERRIDES:
            s["parts_segs"] = SEG_OVERRIDES[s["n"]]
    return steps


def load_globals():
    """{global_step: (top_num, node, [piece tokens])} from sheet steps_185."""
    ws = openpyxl.load_workbook(XLSX, read_only=True, data_only=True)["steps_185"]
    rows = list(ws.iter_rows(values_only=True))
    out = {}
    for g, kind, node, top, depth, pieces in rows[1:]:
        if g is None:
            continue
        toks = [t.strip() for t in str(pieces).split(",") if t.strip()] if pieces else []
        toks = TOKEN_OVERRIDES.get(int(g), toks)
        out[int(g)] = (int(re.match(r"step_(\d+)", top).group(1)), node, toks)
    return out


def color_ok(tok_color: str, seg: str) -> bool:
    seg_l = seg.lower()
    for spelling in COLOR_ALIASES.get(tok_color.lower(), [tok_color.lower()]):
        if seg_l.startswith(spelling):
            return True
    return not tok_color  # tokens without a color can't be checked


def main():
    docx_steps = parse_docx_steps()
    gmap = load_globals()
    print(f"docx steps: {len(docx_steps)}, xlsx globals: {len(gmap)}")

    errors = []
    covered = set()
    # per top step: rows (docx order) + instance pairs (token, seg_text)
    tops = OrderedDict()

    for s in docx_steps:
        top_nums = {gmap[g][0] for g in s["globals"] if g in gmap}
        missing = [g for g in s["globals"] if g not in gmap]
        if missing:
            errors.append(f"docx step {s['n']}: unknown globals {missing}")
            continue
        if len(top_nums) != 1:
            errors.append(f"docx step {s['n']}: globals span top steps {sorted(top_nums)}")
            continue
        top = top_nums.pop()
        covered.update(s["globals"])

        tokens = [t for g in s["globals"] for t in gmap[g][2]]
        instances = [(seg, i) for seg, q in s["parts_segs"] for i in range(q)]
        if len(tokens) != len(instances):
            errors.append(f"docx step {s['n']} (top {top}): {len(tokens)} piece tokens "
                          f"vs {len(instances)} parts instances "
                          f"(tokens={tokens}, segs={s['parts_segs']})")
            continue
        pairs = []
        for tok, (seg, _) in zip(tokens, instances):
            pid, color = parse_part_token(tok)
            if not color_ok(color, seg):
                errors.append(f"docx step {s['n']} (top {top}): token {tok} "
                              f"color '{color}' vs segment '{seg}'")
            pairs.append((tok, pid, color, seg))

        entry = tops.setdefault(top, {"rows": [], "pairs": []})
        entry["rows"].append((s["n"], gmap[s["globals"][0]][1], s["instruction"]))
        entry["pairs"].extend(pairs)

    uncovered = sorted(set(gmap) - covered)
    if uncovered:
        errors.append(f"xlsx globals never referenced by docx: {uncovered}")
    if errors:
        print(f"\n{len(errors)} PROBLEM(S):")
        for e in errors:
            print(" -", e)
        sys.exit(1)

    # Emit CSV: first row of each top step carries the aligned parts columns.
    with open(OUT_CSV, "w", encoding="utf-8-sig", newline="") as f:
        w = csv.DictWriter(f, fieldnames=["step", "node", "part_ids",
                                          "parts_en", "instruction_en"])
        w.writeheader()
        for top in sorted(tops):
            entry = tops[top]
            groups = OrderedDict()   # pid -> {seg, qty} in first-appearance order
            for tok, pid, color, seg in entry["pairs"]:
                g = groups.setdefault(pid, {"seg": seg, "qty": 0})
                g["qty"] += 1
            parts_en = "; ".join(f"{g['seg']} x{g['qty']}" for g in groups.values())
            part_ids = ";".join(tok for tok, *_ in entry["pairs"])
            for i, (n, node, instruction) in enumerate(entry["rows"]):
                w.writerow({
                    "step": top,
                    "node": node,
                    "part_ids": part_ids if i == 0 else "",
                    "parts_en": parts_en if i == 0 else "",
                    "instruction_en": instruction,
                })

    n_rows = sum(len(t["rows"]) for t in tops.values())
    print(f"OK: wrote {OUT_CSV.name} — {len(tops)} top-level steps, {n_rows} rows")


if __name__ == "__main__":
    main()
