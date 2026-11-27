"""Export the rebuilt hard-car table (steps_77243_updated.xlsx, sheet '77243') into the two lean TSV
files the Unity ModelCatalog entry points at:

  • FLY-IN  -> unity/Assets/Settings/Config/steps_data_77234.txt   (entry.flyInCsv)
        header: kind<TAB>node<TAB>piece_name<TAB>fly_direction
        one row per xlsx row. Reveal rows carry a piece_name (per-piece fly dir); slide rows carry an
        empty piece_name + the submodel node (the direction it slides in). FlyInImportWindow reads
        piece rows -> per-piece overrides, and kind==slide rows -> per-node submodel direction.

  • VIEWPOINT -> unity/Assets/Settings/Config/viewpoint_77243.txt   (entry.viewpointCsv)
        header: node<TAB>viewpoint_direction
        one row per nav-stop node (deduped, first occurrence). Token = RightFront/RightRear/LeftFront/
        LeftRear + optional '+Flip'. AnimationView looks the current step's node up here and, when found,
        uses the authored three-quarter instead of the geometric auto-decision.

Read-only on the xlsx (FileShare) so it works while the file is open in Excel. UTF-8 no-BOM, TAB, LF.
"""
import openpyxl

XLSX = r"D:/Unity/Lego_Assembly_6.4/steps_77243_updated.xlsx"
FLY_TXT = r"D:/Unity/Lego_Assembly_6.4/unity/Assets/Settings/Config/steps_data_77234.txt"
VP_TXT = r"D:/Unity/Lego_Assembly_6.4/unity/Assets/Settings/Config/viewpoint_77243.txt"

wb = openpyxl.load_workbook(XLSX, read_only=True, data_only=True)
ws = wb["77243"]
rows = list(ws.iter_rows(values_only=True))
hdr = [(str(c).strip().lower() if c is not None else "") for c in rows[0]]
ci = {name: i for i, name in enumerate(hdr)}
for req in ("kind", "node", "piece_name", "fly_direction", "viewpoint_direction"):
    if req not in ci:
        raise SystemExit(f"xlsx missing column '{req}'; header={hdr}")


def val(r, key):
    i = ci[key]
    v = r[i] if i < len(r) else None
    return "" if v is None else str(v).strip()


# ── fly-in TSV ──
fly_lines = ["kind\tnode\tpiece_name\tfly_direction"]
n_rev = n_slide = 0
for r in rows[1:]:
    kind = val(r, "kind")
    node = val(r, "node")
    piece = val(r, "piece_name")
    fly = val(r, "fly_direction")
    if not kind and not piece:
        continue
    fly_lines.append(f"{kind}\t{node}\t{piece}\t{fly}")
    if kind == "slide":
        n_slide += 1
    else:
        n_rev += 1
with open(FLY_TXT, "w", encoding="utf-8", newline="\n") as f:
    f.write("\n".join(fly_lines) + "\n")

# ── viewpoint TSV (one per node, first occurrence) ──
vp_lines = ["node\tviewpoint_direction"]
seen = set()
n_vp = 0
for r in rows[1:]:
    node = val(r, "node")
    vp = val(r, "viewpoint_direction")
    if not node or node in seen:
        continue
    seen.add(node)
    if not vp:
        continue
    vp_lines.append(f"{node}\t{vp}")
    n_vp += 1
with open(VP_TXT, "w", encoding="utf-8", newline="\n") as f:
    f.write("\n".join(vp_lines) + "\n")

print(f"FLY  -> {FLY_TXT}\n   {n_rev} reveal rows + {n_slide} slide rows")
print(f"VIEW -> {VP_TXT}\n   {n_vp} nodes")
