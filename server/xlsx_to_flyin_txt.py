"""Export the user-edited fly-in xlsx -> the project's lean 4-column TSV (.txt)
that the hard-car ModelCatalog entry's flyInCsv points to, replacing it in place
(same path/GUID so Unity re-imports and FlyInCsvAutoImporter re-bakes the config).

Reads BY HEADER NAME, so the helper columns (global_step, change, step, ...) are ignored.
Format matches the existing file exactly: UTF-8 no-BOM, TAB-separated, LF newlines,
header `piece_name<TAB>fly_direction<TAB>sub-direction<TAB>subsub-direction`.
"""
import os
import shutil
import openpyxl

XLSX = r"D:/Unity/Lego_Assembly_6.4/steps_fly_in_77243_updated.xlsx"
TARGET = r"D:/Unity/Lego_Assembly_6.4/unity/Assets/Settings/Config/steps_data_77234.txt"
BACKUP = r"D:/Unity/Lego_Assembly_6.4/server/_archive/_steps_data_77234_prev.txt"

VALID = {"top", "bottom", "left", "right", "front", "back"}

# ── read the edited sheet ──
wb = openpyxl.load_workbook(XLSX, data_only=True)
ws = wb["fly_in"]
header = [(c.value or "").strip().lower() if isinstance(c.value, str) else c.value for c in ws[1]]


def col(name):
    return header.index(name) if name in header else -1


ci_name = col("piece_name")
ci_fly = col("fly_direction")
ci_sub = col("sub-direction")
ci_subsub = col("subsub-direction")
if ci_name < 0 or ci_fly < 0:
    raise SystemExit(f"xlsx missing required columns; header={header}")


def cell(row, idx):
    if idx < 0 or idx >= len(row):
        return ""
    v = row[idx].value
    return ("" if v is None else str(v)).strip()


rows = []          # (piece_name, fly, sub, subsub)
blanks, invalid = [], []
seen = set()
dups = []
for r in ws.iter_rows(min_row=2):
    name = cell(r, ci_name)
    if not name:
        continue
    fly = cell(r, ci_fly).lower()
    sub = cell(r, ci_sub).lower()
    subsub = cell(r, ci_subsub).lower()
    if name in seen:
        dups.append(name)
    seen.add(name)
    if fly == "":
        blanks.append(name)
    elif fly not in VALID:
        invalid.append((name, fly))
    for label, val in (("sub", sub), ("subsub", subsub)):
        if val and val not in VALID:
            invalid.append((f"{name}[{label}]", val))
    rows.append((name, fly, sub, subsub))

# ── diff vs the current (old) txt ──
old = {}
old_order = []
if os.path.exists(TARGET):
    with open(TARGET, encoding="utf-8-sig") as f:
        lines = f.read().split("\n")
    for ln in lines[1:]:
        if not ln.strip():
            continue
        parts = ln.split("\t")
        if parts and parts[0].strip():
            pn = parts[0].strip()
            old[pn] = tuple((parts[i].strip().lower() if i < len(parts) else "") for i in (1, 2, 3))
            old_order.append(pn)

new_names = {r[0] for r in rows}
old_names = set(old)
added = [r[0] for r in rows if r[0] not in old_names]
removed = [pn for pn in old_order if pn not in new_names]
changed = []
for name, fly, sub, subsub in rows:
    if name in old and old[name] != (fly, sub, subsub):
        changed.append((name, old[name], (fly, sub, subsub)))

print(f"xlsx rows: {len(rows)}   old txt rows: {len(old)}")
print(f"  added pieces: {len(added)}   removed pieces: {len(removed)}   direction changes: {len(changed)}")
if dups:
    print(f"  !! DUPLICATE piece names in xlsx ({len(dups)}): {dups}")
if blanks:
    print(f"  !! BLANK fly_direction ({len(blanks)}) -> importer defaults these to Top:")
    for b in blanks:
        print(f"       {b}")
if invalid:
    print(f"  !! INVALID direction values ({len(invalid)}): {invalid}")
if added:
    print(f"  added: {added}")
if removed:
    print(f"  removed: {removed}")
if changed:
    print("  direction changes (piece: old -> new):")
    for name, o, n in changed:
        print(f"       {name}: {o} -> {n}")

# ── backup, then write in place (UTF-8 no BOM, TAB, LF) ──
if os.path.exists(TARGET):
    shutil.copyfile(TARGET, BACKUP)
    print(f"\nbacked up old -> {BACKUP}")

with open(TARGET, "w", encoding="utf-8", newline="") as f:
    f.write("piece_name\tfly_direction\tsub-direction\tsubsub-direction\n")
    for name, fly, sub, subsub in rows:
        f.write(f"{name}\t{fly}\t{sub}\t{subsub}\n")

print(f"WROTE {TARGET}  ({len(rows)} rows)")
