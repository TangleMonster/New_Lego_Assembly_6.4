"""Generate the UPDATED hard-car fly-in list as an Excel review sheet.

Walks the UPDATED dae node tree into steps_fly_in rows, carries every direction
(fly / sub / subsub) over from the OLD csv BY PIECE NAME, and RED-BOXES every row
that differs from the ORIGINAL dae (new piece, moved to a different step/substep,
or sitting in a sub-step group whose membership changed). Directions are kept on
the red rows too — the red box just says "this piece's step/group changed, double-
check its direction".

Also tags each piece with its GLOBAL step number (1..N) in the runtime navigation
sequence — the exact StepView.Walk order: every leaf-only group is a REVEAL stop and
every submodel (group-with-group-children) gets its own SLIDE ("拼入") stop after its
children. For the updated hard car that sequence is 182 stops (156 reveals + 26 slides).

Columns mirror steps_fly_in.csv exactly, plus 'global_step' and a trailing 'change' note.
"""
import csv
import re
import xml.etree.ElementTree as ET
from collections import OrderedDict

import openpyxl
from openpyxl.styles import PatternFill, Font, Alignment, Border, Side
from openpyxl.utils import get_column_letter

ORIG_DAE = r"D:/Unity/Lego_Assembly_6.4/unity/Assets/Lego_model/car_hard/Lego_77243_car.dae"
UPD_DAE  = r"D:/Unity/Lego_Assembly_6.4/unity/Assets/Lego_model/car_hard/Lego_77243_car_updated.dae"
OLD_CSV  = r"D:/Unity/Lego_Assembly_6.4/server/_archive/_old_flyin_77243.csv"
OUT_XLSX = r"D:/Unity/Lego_Assembly_6.4/steps_fly_in_77243_updated.xlsx"
MODEL = "77243"

STEP_RE = re.compile(r"^step_\d+(_\d+)*$")
TOPSTEP_RE = re.compile(r"^step_\d+$")


# ─────────────────────── dae parsing ───────────────────────
def _load_scene(path):
    with open(path, encoding="utf-8-sig") as f:
        text = f.read()
    start = text.index("<library_visual_scenes>")
    end = text.index("</library_visual_scenes>") + len("</library_visual_scenes>")
    block = text[start:end].replace(
        "<library_visual_scenes>",
        '<library_visual_scenes xmlns="http://www.collada.org/2005/11/COLLADASchema">', 1)
    root = ET.fromstring(block)
    ns = root.tag[root.tag.index("{"):root.tag.index("}") + 1]
    return root, ns


def parse_rows(path):
    """Ordered (top_step, substep, piece_name) — the steps_fly_in flattening."""
    root, ns = _load_scene(path)
    NODE = ns + "node"
    rows = []

    def walk(node, top_step, parent_group):
        nid = node.get("id") or ""
        name = node.get("name") or nid
        if nid.startswith("part_"):
            substep = "" if parent_group == top_step else (parent_group or "")
            rows.append((top_step, substep, name))
            return
        new_top, new_parent = top_step, parent_group
        if STEP_RE.match(name):
            if TOPSTEP_RE.match(name):
                new_top = name
            new_parent = name
        for child in node.findall(NODE):
            walk(child, new_top, new_parent)

    scene = root.find(ns + "visual_scene")
    for child in scene.findall(NODE):
        walk(child, None, None)
    return rows


# ─────────── runtime nav-stop sequence (exact StepView.Walk replica) ───────────
class _Node:
    __slots__ = ("name", "nid", "children")
    def __init__(self, el, NODE):
        self.nid = el.get("id") or ""
        self.name = el.get("name") or self.nid
        self.children = [_Node(c, NODE) for c in el.findall(NODE)]


def build_nav_stops(path):
    """Returns (stops, piece_step): the ordered list of nav stops and a
    piece_name -> 1-based global step map (out of len(stops))."""
    root, ns = _load_scene(path)
    NODE = ns + "node"
    scene = root.find(ns + "visual_scene")
    forest = [_Node(c, NODE) for c in scene.findall(NODE)]

    def is_group(n):
        return n.name.startswith("step_")

    def find_steps_root(n):
        if any(TOPSTEP_RE.match(c.name) for c in n.children):
            return n
        for c in n.children:
            r = find_steps_root(c)
            if r is not None:
                return r
        return None

    steps_root = next((r for r in (find_steps_root(n) for n in forest) if r), None)
    if steps_root is None:
        raise SystemExit("no steps-root found in " + path)

    def collect_leaves(n, out):
        for c in n.children:
            if is_group(c):
                collect_leaves(c, out)
            else:
                out.append(c.name)

    stops = []

    def walk(node, top, depth):
        gchildren = [c for c in node.children if is_group(c)]
        if not gchildren:
            leaves = []
            collect_leaves(node, leaves)
            stops.append(dict(kind="reveal", node=node.name, top=top, depth=depth, leaves=leaves))
            return
        for gc in gchildren:
            walk(gc, top, depth + 1)
        stops.append(dict(kind="slide", node=node.name, top=top, depth=depth, leaves=[]))

    for t in steps_root.children:
        if is_group(t):
            walk(t, t.name, 1)

    piece_step = {}
    for i, s in enumerate(stops, start=1):
        for lf in s["leaves"]:
            piece_step[lf] = i
    return stops, piece_step


# ─────────────────────── change diff (orig vs updated) ───────────────────────
orig = parse_rows(ORIG_DAE)
upd = parse_rows(UPD_DAE)
orig_loc = {pn: (ts, ss) for ts, ss, pn in orig}
orig_pieces = set(orig_loc)


def group_members(rows):
    g = OrderedDict()
    for ts, ss, pn in rows:
        g.setdefault((ts, ss), set()).add(pn)
    return g


og, ug = group_members(orig), group_members(upd)
changed_groups = {k for k in ug if k not in og or ug[k] != og[k]}

# global step number per piece (out of 182)
stops, piece_step = build_nav_stops(UPD_DAE)
TOTAL_STOPS = len(stops)

# ── old directions, keyed by piece name (first occurrence wins) ──
old_fly, old_sub, old_subsub = {}, {}, {}
with open(OLD_CSV, newline="", encoding="utf-8-sig") as f:
    for r in csv.DictReader(f):
        pn = r["piece_name"].strip()
        if pn in old_fly:
            continue
        old_fly[pn] = r["fly_direction"].strip()
        old_sub[pn] = (r.get("sub-direction") or "").strip()
        old_subsub[pn] = (r.get("subsub-direction") or "").strip()

# ── build updated rows (document order), grouped per top step ──
per_step = OrderedDict()
for ts, ss, pn in upd:
    per_step.setdefault(ts, []).append((ss, pn))


def change_note(ts, ss, pn):
    if pn not in orig_pieces:
        return "NEW"
    o = orig_loc[pn]
    if o != (ts, ss):
        return f"moved: {o[0]}/{o[1] or '-'} -> {ts}/{ss or '-'}"
    if (ts, ss) in changed_groups:
        return "regrouped"
    return ""


records = []
n_carried = n_blank = 0
missing_step = []
for ts, items in per_step.items():
    total = len(items)
    for i, (ss, pn) in enumerate(items, start=1):
        fly = old_fly.get(pn, "")
        sub = old_sub.get(pn, "")
        subsub = old_subsub.get(pn, "")
        note = change_note(ts, ss, pn)
        no_dir = (fly == "")
        gstep = piece_step.get(pn)
        if gstep is None:
            missing_step.append(pn)
        n_carried += 1 if fly else 0
        n_blank += 0 if fly else 1
        records.append(dict(
            model=MODEL, step=ts, substep=ss, gstep=gstep, idx=i, piece=pn, total=total,
            fly=fly, sub=sub, subsub=subsub, note=note,
            changed=bool(note) or no_dir, new=(pn not in orig_pieces), no_dir=no_dir,
        ))

# ────────────────────────── write Excel ──────────────────────────
HEADERS = ["model", "step", "substep", "global_step", "piece_index_in_step", "piece_name",
           "pieces_in_step", "fly_direction", "sub-direction", "subsub-direction", "change"]
KEYS = ["model", "step", "substep", "gstep", "idx", "piece", "total", "fly", "sub", "subsub", "note"]
WIDTHS = [8, 10, 14, 11, 9, 30, 8, 13, 13, 16, 26]

RED_FILL = PatternFill("solid", fgColor="FFE6E6")
NEW_FILL = PatternFill("solid", fgColor="FFB3B3")
HEAD_FILL = PatternFill("solid", fgColor="D9D9D9")
STEP_FILL = PatternFill("solid", fgColor="EDF3FF")   # tint the global_step column
red_side = Side(style="medium", color="D00000")
RED_BOX = Border(left=red_side, right=red_side, top=red_side, bottom=red_side)
thin = Side(style="thin", color="BFBFBF")
THIN_BOX = Border(left=thin, right=thin, top=thin, bottom=thin)
HEAD_FONT = Font(bold=True)
NOTE_FONT = Font(color="C00000", bold=True)
STEP_FONT = Font(bold=True, color="1F4E79")

GSTEP_COL = KEYS.index("gstep") + 1   # 1-based column of global_step

wb = openpyxl.Workbook()
ws = wb.active
ws.title = "fly_in"

for c, h in enumerate(HEADERS, start=1):
    cell = ws.cell(row=1, column=c, value=h)
    cell.font = HEAD_FONT
    cell.fill = HEAD_FILL
    cell.alignment = Alignment(horizontal="center")
    cell.border = THIN_BOX
for c, w in enumerate(WIDTHS, start=1):
    ws.column_dimensions[get_column_letter(c)].width = w

r = 2
for rec in records:
    for c, k in enumerate(KEYS, start=1):
        ws.cell(row=r, column=c, value=rec[k])
    if rec["changed"]:
        fill = NEW_FILL if (rec["new"] or rec["no_dir"]) else RED_FILL
        for c in range(1, len(HEADERS) + 1):
            cell = ws.cell(row=r, column=c)
            cell.fill = fill
            cell.border = RED_BOX
        ws.cell(row=r, column=len(HEADERS)).font = NOTE_FONT
    else:
        for c in range(1, len(HEADERS) + 1):
            ws.cell(row=r, column=c).border = THIN_BOX
    # always emphasize the global_step cell (unless overwritten red fill already set)
    gcell = ws.cell(row=r, column=GSTEP_COL)
    gcell.font = STEP_FONT
    gcell.alignment = Alignment(horizontal="center")
    if not rec["changed"]:
        gcell.fill = STEP_FILL
    r += 1

ws.freeze_panes = "A2"
ws.auto_filter.ref = f"A1:{get_column_letter(len(HEADERS))}{r-1}"

# ── steps_182 sheet: the full ordered nav sequence incl. slides ──
ws3 = wb.create_sheet("steps_182")
SH = ["global_step", "kind", "node", "top_step", "depth", "pieces"]
for c, h in enumerate(SH, start=1):
    cell = ws3.cell(row=1, column=c, value=h)
    cell.font = HEAD_FONT
    cell.fill = HEAD_FILL
    cell.border = THIN_BOX
SLIDE_FILL = PatternFill("solid", fgColor="FFF2CC")   # amber for "拼入" slide stops
for i, s in enumerate(stops, start=1):
    ws3.cell(row=i + 1, column=1, value=i).font = STEP_FONT
    ws3.cell(row=i + 1, column=2, value=("拼入 slide" if s["kind"] == "slide" else "reveal"))
    ws3.cell(row=i + 1, column=3, value=s["node"])
    ws3.cell(row=i + 1, column=4, value=s["top"])
    ws3.cell(row=i + 1, column=5, value=s["depth"])
    ws3.cell(row=i + 1, column=6, value=", ".join(s["leaves"]))
    if s["kind"] == "slide":
        for c in range(1, len(SH) + 1):
            ws3.cell(row=i + 1, column=c).fill = SLIDE_FILL
for c, w in enumerate([11, 12, 14, 10, 6, 70], start=1):
    ws3.column_dimensions[get_column_letter(c)].width = w
ws3.freeze_panes = "A2"

# ── summary sheet ──
ws2 = wb.create_sheet("summary")
new_pieces = [rec for rec in records if rec["new"]]
moved = [rec for rec in records if rec["note"].startswith("moved")]
regrouped = [rec for rec in records if rec["note"] == "regrouped"]
nodir = [rec for rec in records if rec["no_dir"]]
n_reveal = sum(1 for s in stops if s["kind"] == "reveal")
n_slide = sum(1 for s in stops if s["kind"] == "slide")
changed_tops = sorted({rec["step"] for rec in records if rec["changed"]},
                      key=lambda t: int(t.split("_")[1]))
lines = [
    ["UPDATED hard-car (77243) fly-in review", ""],
    ["", ""],
    ["total pieces", len(records)],
    ["TOTAL nav steps (global_step max)", TOTAL_STOPS],
    ["  - reveal steps (pieces fly in)", n_reveal],
    ["  - 拼入 / slide steps (submodel attaches, no new piece)", n_slide],
    ["", ""],
    ["red-boxed (changed) rows", sum(1 for rec in records if rec["changed"])],
    ["  - NEW pieces", len(new_pieces)],
    ["  - moved (step/substep changed)", len(moved)],
    ["  - regrouped (group membership changed, not moved)", len(regrouped)],
    ["  - blank direction (not in old table)", len(nodir)],
    ["directions carried over from old table", n_carried],
    ["", ""],
    ["changed top-level steps", ", ".join(changed_tops)],
    ["", ""],
    ["LEGEND", ""],
    ["global_step column", "this piece's position in the 182-step nav sequence (slides included)"],
    ["light-red fill + red box", "step/substep or group changed - direction carried, please double-check"],
    ["stronger-red fill", "NEW piece or no direction in old table - must author a direction"],
    ["white row", "unchanged from original - direction carried as-is"],
    ["steps_182 sheet (amber rows)", "the 26 submodel 拼入/slide steps - they take a step number but add no piece"],
]
for rr, (a, b) in enumerate(lines, start=1):
    ca = ws2.cell(row=rr, column=1, value=a)
    ws2.cell(row=rr, column=2, value=b)
    if a in ("UPDATED hard-car (77243) fly-in review", "LEGEND"):
        ca.font = Font(bold=True)
ws2.column_dimensions["A"].width = 50
ws2.column_dimensions["B"].width = 72

try:
    wb.save(OUT_XLSX)
    out_path = OUT_XLSX
except PermissionError:
    out_path = OUT_XLSX.replace(".xlsx", "_NEW.xlsx")
    wb.save(out_path)
    print(f"!! {OUT_XLSX} is open/locked (close it in Excel) — wrote to fallback instead:")

print(f"wrote {out_path}")
print(f"  rows: {len(records)}   TOTAL nav steps: {TOTAL_STOPS} ({n_reveal} reveal + {n_slide} slide)")
print(f"  changed(red): {sum(1 for x in records if x['changed'])}"
      f"   NEW: {len(new_pieces)}   moved: {len(moved)}   regrouped: {len(regrouped)}")
print(f"  directions carried: {n_carried}   blank/no-dir: {n_blank}")
if missing_step:
    print(f"  WARNING pieces with no global_step: {missing_step}")
