"""One-shot: rebuild the easy-car (60399) fly-in table for the NEW 19-step submodel structure.

Source of truth = the ROWS list below (authored from lego_60399_car_updated.dae hierarchy).
Writes:
  * unity/Assets/Settings/Config/steps_data_60399.txt  — runtime fly-in TSV (kind/node/piece_name/fly_direction)
  * steps_60399_updated.xlsx (sheet '60399')            — human source; sidecar if Excel has it locked
Does NOT touch viewpoint_60399.csv (fly-in VIEWPOINT is deferred).

fly_direction is PHYSICAL-frame (carried by piece name from the old flat file; stable under the nose flip
because Profile_car_easy.flyInCsvPhysicalFrame is ON). The 5 slide (submodel-attach) directions are
PROVISIONAL (wheels = their side; nose = top) — to be reviewed in the deferred fly-in pass.
"""
import os
import collections

ROOT = r"D:/Unity/Lego_Assembly_6.4"
FLY = os.path.join(ROOT, "unity/Assets/Settings/Config/steps_data_60399.txt")
XLSX = os.path.join(ROOT, "data/step_tables/steps_60399_updated.xlsx")
XLSX_SIDECAR = os.path.join(ROOT, "data/step_tables/steps_60399_updated.rebuilt.xlsx")

# (global_step, kind, top_step, node, depth, piece_name, fly_direction, viewpoint_direction)
ROWS = []


def rev(g, top, node, depth, piece, fly, vp):
    ROWS.append((g, "reveal", top, node, depth, piece, fly, vp))


def slide(g, top, node, depth, fly, vp):
    ROWS.append((g, "slide", top, node, depth, "", fly, vp))


# steps 1-13 — flat leaf-only (viewpoint LeftRear = old placeholder, carried)
rev(1, "step_01", "step_01", 1, "65202_Black", "top", "LeftRear")
rev(2, "step_02", "step_02", 1, "3710_Orange_1", "top", "LeftRear")
rev(2, "step_02", "step_02", 1, "3710_Orange_2", "top", "LeftRear")
rev(3, "step_03", "step_03", 1, "85984_Lime_1", "top", "LeftRear")
rev(3, "step_03", "step_03", 1, "3829c01_Light Gray", "top", "LeftRear")
rev(4, "step_04", "step_04", 1, "3003_Orange", "top", "LeftRear")
rev(4, "step_04", "step_04", 1, "3660_Lime", "back", "LeftRear")
rev(5, "step_05", "step_05", 1, "3069a_Trans-Red_1", "top", "LeftRear")
rev(5, "step_05", "step_05", 1, "3069a_Trans-Red_2", "top", "LeftRear")
rev(6, "step_06", "step_06", 1, "3040_Lime_1", "top", "LeftRear")
rev(6, "step_06", "step_06", 1, "3040_Lime_2", "top", "LeftRear")
rev(7, "step_07", "step_07", 1, "77845_Black_1", "top", "LeftRear")
rev(7, "step_07", "step_07", 1, "3022_Black", "top", "LeftRear")
rev(8, "step_08", "step_08", 1, "60470b_Black", "top", "LeftRear")
rev(9, "step_09", "step_09", 1, "3040_Lime_3", "top", "LeftRear")
rev(9, "step_09", "step_09", 1, "3040_Lime_4", "top", "LeftRear")
rev(10, "step_10", "step_10", 1, "15573_Orange_1", "top", "LeftRear")
rev(10, "step_10", "step_10", 1, "15573_Orange_2", "top", "LeftRear")
rev(11, "step_11", "step_11", 1, "64225_Lime", "top", "LeftRear")
rev(12, "step_12", "step_12", 1, "98834_Black", "back", "LeftRear")
rev(13, "step_13", "step_13", 1, "11477_Black", "top", "LeftRear")
# step 14 — nose submodel: reveal 3 leaf groups, then slide boundary step_14_01
rev(14, "step_14", "step_14_01_01", 2, "18980_Black", "bottom", "LeftFront")
rev(14, "step_14", "step_14_01_02", 2, "44126_Lime", "top", "LeftFront")
rev(14, "step_14", "step_14_01_03", 2, "54200_Orange_1", "top", "LeftFront")
rev(14, "step_14", "step_14_01_03", 2, "54200_Orange_2", "top", "LeftFront")
slide(14, "step_14", "step_14_01", 1, "top", "LeftFront")   # PROVISIONAL attach dir
# steps 15-18 — flat (were old 16-19)
rev(15, "step_15", "step_15", 1, "3040_Lime_5", "top", "LeftFront")
rev(15, "step_15", "step_15", 1, "3040_Lime_6", "top", "LeftFront")
rev(16, "step_16", "step_16", 1, "77845_Black_2", "top", "LeftFront")
rev(17, "step_17", "step_17", 1, "85984_Lime_2", "top", "LeftFront")
rev(17, "step_17", "step_17", 1, "15573_Orange_3", "top", "LeftFront")
rev(18, "step_18", "step_18", 1, "4045_Lime_1", "top", "LeftFront")
rev(18, "step_18", "step_18", 1, "4045_Lime_2", "top", "LeftFront")
# step 19 — 4-wheel submodel: build-then-attach (reveal all 4, then 4 slides)
rev(19, "step_19", "step_19_01_01", 2, "11208_Light Bluish Gray_1", "right", "LeftFront")
rev(19, "step_19", "step_19_01_01", 2, "11209_Black_1", "right", "LeftFront")
rev(19, "step_19", "step_19_02_01", 2, "11208_Light Bluish Gray_2", "right", "LeftFront")
rev(19, "step_19", "step_19_02_01", 2, "11209_Black_2", "right", "LeftFront")
rev(19, "step_19", "step_19_03_01", 2, "11208_Light Bluish Gray_3", "left", "LeftFront")
rev(19, "step_19", "step_19_03_01", 2, "11209_Black_3", "left", "LeftFront")
rev(19, "step_19", "step_19_04_01", 2, "11208_Light Bluish Gray_4", "left", "LeftFront")
rev(19, "step_19", "step_19_04_01", 2, "11209_Black_4", "left", "LeftFront")
slide(19, "step_19", "step_19_01", 1, "right", "LeftFront")
slide(19, "step_19", "step_19_02", 1, "right", "LeftFront")
slide(19, "step_19", "step_19_03", 1, "left", "LeftFront")
slide(19, "step_19", "step_19_04", 1, "left", "LeftFront")

reveals = [r for r in ROWS if r[1] == "reveal"]
slides = [r for r in ROWS if r[1] == "slide"]
assert len(reveals) == 40, f"expected 40 reveal rows, got {len(reveals)}"
assert len(slides) == 5, f"expected 5 slide rows, got {len(slides)}"

# global_step = per-NAV-STOP running counter (hard-car convention): a new nav stop each time the
# node changes, so every sub-step reveal (step_14_01_01, step_14_01_02, ...) AND every slide gets its
# own number; pieces sharing a reveal node share the number. (The old build used the top-level index,
# which collapsed all of step_14's sub-steps onto 14 and all of step_19's onto 19.)
_g, _prev = 0, None
_rows2 = []
for row in ROWS:
    node = row[3]
    if node != _prev:
        _g += 1
        _prev = node
    _rows2.append((_g,) + row[1:])
ROWS = _rows2
print(f"global_step now runs 1..{_g} (per nav stop = {len(reveals)} pieces over "
      f"{len({r[3] for r in reveals})} reveal stops + {len(slides)} slide stops)")

# ── runtime fly-in TSV ──
lines = ["kind\tnode\tpiece_name\tfly_direction"]
for g, kind, top, node, depth, piece, fly, vp in ROWS:
    lines.append(f"{kind}\t{node}\t{piece}\t{fly}")
with open(FLY, "w", encoding="utf-8", newline="\n") as f:
    f.write("\n".join(lines) + "\n")
print(f"WROTE {FLY}\n   {len(reveals)} reveal + {len(slides)} slide rows (kind/node schema)")

# ── xlsx (sheet '60399' + overview + summary) ──
import openpyxl

wb = openpyxl.Workbook()
ws = wb.active
ws.title = "60399"
ws.append(["global_step", "kind", "step", "node", "depth", "piece_name", "fly_direction", "viewpoint_direction"])
for row in ROWS:
    ws.append(list(row))

ov = wb.create_sheet("steps_19")
ov.append(["top_step", "kind", "structure", "pieces"])
bytop = collections.OrderedDict()
for g, kind, top, node, depth, piece, fly, vp in reveals:
    bytop.setdefault(top, []).append(piece)
struct = {
    "step_14": "SUBMODEL step_14_01 {18980,44126,54200x2}",
    "step_19": "SUBMODEL 4 wheels step_19_01..04 {11208+11209}",
}
for top, pcs in bytop.items():
    ov.append([top, "reveal", struct.get(top, "flat"), ", ".join(pcs)])

sm = wb.create_sheet("summary")
for line in [
    "easy-car 60399 fly-in — REBUILT for the 19-step submodel structure",
    "",
    f"reveal rows | {len(reveals)}",
    f"slide rows  | {len(slides)}   (step_14_01 + step_19_01..04)",
    "top-level steps | 19",
    "",
    "physical frame -> Unity via Profile_car_easy body axes (flyInCsvPhysicalFrame ON)",
    "DEFERRED (fly-in viewpoint pass): viewpoint_direction tokens + Profile_car_easy.modelFrontLocal (nose axis)",
    "PROVISIONAL: the 5 slide attach directions (nose=top; wheels=side) — review in the fly-in pass",
]:
    sm.append([line])

for path, note in [(XLSX, "real path"), (XLSX_SIDECAR, "SIDECAR (real path was locked)")]:
    try:
        wb.save(path)
        print(f"WROTE xlsx -> {path}  [{note}]")
        break
    except PermissionError:
        print(f"LOCKED (Excel open): {os.path.basename(path)} -> trying sidecar")
