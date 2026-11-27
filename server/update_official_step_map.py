"""Bake the OFFICIAL-manual step mappings for both models into the runtime artifacts:

  server/official_step_map_car_hard.csv               -> /monitor dashboard + official-step jump conversion
  server/official_step_map_car_easy.csv
  unity/Assets/Resources/OfficialSteps/car_hard.txt   -> in-headset counter (ControlPanelView)
  unity/Assets/Resources/OfficialSteps/car_easy.txt

HARD (77243): printed manual has NUMBERED steps 1..106. Source of truth = the three-way mapping xlsx
(steps_mapping_77243_system_official_braille.xlsx, sheet 'mapping'). Mapping granularity is the NAV NODE
(system_node) — top-level app steps and official steps are many-to-many (step_42 spans official 41-47;
official 1 spans step_01+02), but each nav node maps to exactly one official step. When one official
step spans several consecutive nav nodes they display as "14.1", "14.2", ... (the Bricks-for-the-Blind
braille dotted convention). The folded "70,72" row renders "70+72".

EASY (60399): the printed 4+ manual has NO step numbers — one spread (parts-in-hands page + placement
page) per step, page numbers only. Per owner decision (2026-07-15) the official id is the SPREAD
ORDINAL 1..20 (NOT the page number), dotted for multi-node spreads ("13.1"). The car build runs
p16-55; the spread↔node table below was read off the PDF and verified against the app structure
(steps_60399_updated.xlsx): one spread = one app step, except spread 1 (p16-17) = app steps 1+2,
nose build/attach = spreads 13/14, wheels build/attach = spreads 19/20. The left page numbers are kept
in the table for reference only (spread n = pages 14+2n / 15+2n). Spreads 19/20 (four identical wheel
repetitions) display PLAIN "19"/"20" without dotted sub-numbers (owner decision 2026-07-15).

Re-run whenever a source changes, then restart the server and let Unity re-import.
Usage:  python update_official_step_map.py [path-to-77243-xlsx]
"""
from __future__ import annotations

import csv
import os
import sys

import openpyxl

HERE = os.path.dirname(os.path.abspath(__file__))
DEFAULT_XLSX = os.path.join(
    HERE, "..", "data", "step_tables",
    "steps_mapping_77243_system_official_braille.xlsx",
)
UNITY_DIR = os.path.join(HERE, "..", "unity", "Assets", "Resources", "OfficialSteps")

# ── EASY (60399) authored mapping: spread left-page -> nav nodes, in nav order ──
EASY_SPREADS = [
    (16, ["step_01", "step_02"]),          # base + 2 orange 1x4 (one spread, two app steps)
    (18, ["step_03"]),                     # steering wheel + smooth slope
    (20, ["step_04"]),
    (22, ["step_05"]),
    (24, ["step_06"]),
    (26, ["step_07"]),
    (28, ["step_08"]),
    (30, ["step_09"]),
    (32, ["step_10"]),
    (34, ["step_11"]),
    (36, ["step_12"]),                     # spoiler
    (38, ["step_13"]),
    (40, ["step_14_01_01", "step_14_01_02", "step_14_01_03"]),   # nose sub-build
    (42, ["step_14_01"]),                  # nose attach (slide)
    (44, ["step_15"]),
    (46, ["step_16"]),
    (48, ["step_17"]),
    (50, ["step_18"]),
    (52, ["step_19_01_01", "step_19_02_01", "step_19_03_01", "step_19_04_01"]),  # wheel builds
    (54, ["step_19_01", "step_19_02", "step_19_03", "step_19_04"]),              # wheel attaches
]


def load_hard_rows(xlsx_path: str):
    wb = openpyxl.load_workbook(xlsx_path, read_only=True)
    ws = wb["mapping"]
    header = [c.value for c in next(ws.iter_rows(min_row=1, max_row=1))]
    idx = {name: header.index(name) for name in ("global_step", "system_top", "system_node", "official_step")}
    rows = []
    for r in ws.iter_rows(min_row=2, values_only=True):
        if r[idx["system_node"]] is None or r[idx["official_step"]] is None:
            continue
        rows.append({
            "global": int(r[idx["global_step"]]),
            "top": str(r[idx["system_top"]]).strip(),
            "node": str(r[idx["system_node"]]).strip(),
            "official": str(r[idx["official_step"]]).strip(),
        })
    rows.sort(key=lambda x: x["global"])
    return rows


def dotted_display(rows):
    """Assign per-node display strings: consecutive runs sharing an official value get .1/.2/... suffixes."""
    out = []
    i = 0
    while i < len(rows):
        j = i
        while j < len(rows) and rows[j]["official"] == rows[i]["official"]:
            j += 1
        run = rows[i:j]
        base = rows[i]["official"].replace(",", "+")
        for k, r in enumerate(run):
            display = base if len(run) == 1 else f"{base}.{k + 1}"
            out.append({**r, "display": display})
        i = j
    return out


# Multi-node spreads that stay UNDOTTED: the four wheel build/attach repetitions are interchangeable,
# so "19"/"20" reads better than "19.3" (nothing in the manual distinguishes the four).
EASY_NO_DOT_SPREADS = {19, 20}


def easy_rows():
    """Flatten EASY_SPREADS into display-ready rows. The official id is the spread ordinal (1-based);
    the authored page number is reference-only. Dotting is applied here (not via dotted_display) so
    EASY_NO_DOT_SPREADS can opt out."""
    rows = []
    g = 0
    for spread, (_page, nodes) in enumerate(EASY_SPREADS, start=1):
        dot = len(nodes) > 1 and spread not in EASY_NO_DOT_SPREADS
        for k, node in enumerate(nodes, start=1):
            g += 1
            top = "step_" + node.split("_")[1]
            rows.append({"global": g, "top": top, "node": node,
                         "display": f"{spread}.{k}" if dot else str(spread)})
    return rows


def app_step_of(top: str) -> int:
    return int(top.rsplit("_", 1)[-1])


def write_model(model_id: str, rows) -> None:
    server_csv = os.path.join(HERE, f"official_step_map_{model_id}.csv")
    unity_txt = os.path.join(UNITY_DIR, f"{model_id}.txt")
    with open(server_csv, "w", newline="", encoding="utf-8") as f:
        w = csv.writer(f)
        w.writerow(["node", "app_step", "official"])
        for r in rows:
            w.writerow([r["node"], app_step_of(r["top"]), r["display"]])
    os.makedirs(UNITY_DIR, exist_ok=True)
    with open(unity_txt, "w", newline="\n", encoding="utf-8") as f:
        for r in rows:
            f.write(f"{r['node']}\t{r['display']}\n")
    print(f"[{model_id}] rows: {len(rows)}   app tops: {len({r['top'] for r in rows})}")
    print(f"  wrote {server_csv}")
    print(f"  wrote {unity_txt}")


def main() -> None:
    xlsx = sys.argv[1] if len(sys.argv) > 1 else DEFAULT_XLSX

    hard = dotted_display(load_hard_rows(xlsx))
    write_model("car_hard", hard)

    # Sanity: official integer coverage + the FINAL segment boundaries in app-step space.
    ints = set()
    for r in hard:
        for part in r["official"].split(","):
            ints.add(int(float(part)))
    missing = sorted(set(range(1, max(ints) + 1)) - ints)
    print(f"  official range: 1..{max(ints)}   missing officials: {missing or 'none'}")
    first_node_of = {}
    for r in hard:
        for part in r["official"].split(","):
            first_node_of.setdefault(int(float(part)), r)
    for official in (1, 20, 21, 34, 41, 65, 88, 106):
        r = first_node_of.get(official)
        print(f"  official {official:>3} -> app step {app_step_of(r['top']):>2}  ({r['node']}, shown '{r['display']}')"
              if r else f"  official {official:>3} -> NOT MAPPED")

    write_model("car_easy", easy_rows())


if __name__ == "__main__":
    main()
