"""One-off: flatten the updated Lego_77243_car.dae node tree into steps_fly_in.csv format.

Carries over directions from the existing steps_fly_in.csv:
  * fly_direction      -> by piece_name (first occurrence wins)
  * sub/subsub         -> by (substep-group, piece_name)  [group-entry markers]
New pieces / new sub-step groups are left BLANK for the user to fill in.
"""
import csv
import re
import sys
import xml.etree.ElementTree as ET

DAE = r"D:/CHEN ZIANG/Study/VU/Final Thesis/Ziang Chen/BrickLink Studio/Lego_77243_car.dae"
OLD_CSV = r"D:/Unity/Lego_Assembly_6.4/steps_fly_in.csv"
OUT_CSV = r"D:/Unity/Lego_Assembly_6.4/steps_fly_in_updated.csv"
MODEL = "77243"

STEP_RE = re.compile(r"^step_\d+(_\d+)*$")
TOPSTEP_RE = re.compile(r"^step_\d+$")

# The geometry library contains malformed custom tags (undeclared prefixes), so
# parse ONLY the visual_scene block, re-declaring the default COLLADA namespace.
with open(DAE, encoding="utf-8-sig") as f:
    text = f.read()
start = text.index("<library_visual_scenes>")
end = text.index("</library_visual_scenes>") + len("</library_visual_scenes>")
block = text[start:end].replace(
    "<library_visual_scenes>",
    '<library_visual_scenes xmlns="http://www.collada.org/2005/11/COLLADASchema">',
    1,
)
root = ET.fromstring(block)
ns = root.tag[root.tag.index("{"):root.tag.index("}") + 1]  # '{...COLLADASchema}'
NODE = ns + "node"

rows = []  # (top_step, substep, piece_name) in document order


def walk(node, top_step, parent_group):
    nid = node.get("id") or ""
    name = node.get("name") or nid
    if nid.startswith("part_"):
        substep = "" if parent_group == top_step else (parent_group or "")
        rows.append((top_step, substep, name))
        return  # leaf: never recurse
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

# ── load old CSV ──
# Policy (per user): a sub-step GROUP keeps its directions only if its member set
# is unchanged; any subdivided/renumbered/re-cut group → all directions blank.
# Also: do NOT add pieces that aren't in the old CSV.
from collections import OrderedDict
old_pieces = set()
old_group_members = {}            # (step, substep) -> set(piece_name)
old_dir = {}                      # (step, substep, piece_name) -> (fly, sub, subsub)
with open(OLD_CSV, newline="", encoding="utf-8-sig") as f:
    for r in csv.DictReader(f):
        pn = r["piece_name"].strip()
        step = r["step"].strip()
        substep = r["substep"].strip()
        fly = r["fly_direction"].strip()
        sub = (r.get("sub-direction") or "").strip()
        subsub = (r.get("subsub-direction") or "").strip()
        old_pieces.add(pn)
        old_group_members.setdefault((step, substep), set()).add(pn)
        old_dir[(step, substep, pn)] = (fly, sub, subsub)

# ── drop brand-new pieces, regroup ──
dropped = [(ts, ss, pn) for ts, ss, pn in rows if pn not in old_pieces]
kept = [(ts, ss, pn) for ts, ss, pn in rows if pn in old_pieces]

per_step = OrderedDict()
new_group_members = {}            # (step, substep) -> set(piece_name)
for top_step, substep, pn in kept:
    per_step.setdefault(top_step, []).append((substep, pn))
    new_group_members.setdefault((top_step, substep), set()).add(pn)

def group_unchanged(key):
    return key in old_group_members and new_group_members[key] == old_group_members[key]

# ── emit ──
out = []
blanked_groups = set()
for step, items in per_step.items():
    total = len(items)
    for i, (substep, pn) in enumerate(items, start=1):
        key = (step, substep)
        if group_unchanged(key):
            fly, sub, subsub = old_dir.get((step, substep, pn), ("", "", ""))
        else:
            fly, sub, subsub = "", "", ""
            blanked_groups.add(key)
        out.append([MODEL, step, substep, i, pn, total, fly, sub, subsub])

with open(OUT_CSV, "w", newline="", encoding="utf-8") as f:
    w = csv.writer(f)
    w.writerow(["model", "step", "substep", "piece_index_in_step", "piece_name",
                "pieces_in_step", "fly_direction", "sub-direction", "subsub-direction"])
    w.writerows(out)

# ── report ──
removed = sorted(old_pieces - {pn for _, _, pn in kept})
blanked_steps = sorted({s for s, _ in blanked_groups},
                       key=lambda x: int(x.split("_")[1]))
print(f"rows: {len(out)}  steps: {len(per_step)}  (old data rows: {len(old_dir)})")
print(f"dropped brand-new pieces (not added): {len(dropped)}")
for s, ss, pn in dropped:
    print(f"  DROPPED  {s} / {ss or '-'} / {pn}")
print(f"old pieces no longer present in dae: {len(removed)}")
for pn in removed:
    print(f"  MISSING  {pn}")
print(f"blanked sub-step groups (subdivided/renumbered): {len(blanked_groups)} "
      f"across {len(blanked_steps)} steps")
print("  steps: " + ", ".join(blanked_steps))
print(f"\nwrote {OUT_CSV}")
