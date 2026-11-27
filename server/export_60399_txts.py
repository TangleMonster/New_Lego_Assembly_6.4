"""Export the rebuilt easy-car table (steps_60399_updated.xlsx, sheet '60399') into the two lean TSV
files the Unity ModelCatalog easy entry points at. Sibling of export_77243_txts.py (identical logic);
only the paths + sheet name differ.

  * FLY-IN   -> unity/Assets/Settings/Config/steps_data_60399.txt   (entry.flyInCsv)
        header: kind<TAB>node<TAB>piece_name<TAB>fly_direction
        Reveal rows carry a piece_name (per-piece fly dir). Slide rows carry an empty piece_name + the
        submodel BOUNDARY node (step_14_01, step_19_01..04) + its attach direction. FlyInImportWindow reads
        piece rows -> per-piece overrides, and kind==slide rows -> per-node submodel direction (boundaries
        themselves come from the live scene, not this file).

  * VIEWPOINT -> unity/Assets/Settings/Config/viewpoint_60399.csv   (entry.viewpointCsv — still UNWIRED)
        header: node,viewpoint_direction  (comma; one row per nav-stop node, first occurrence).
        AnimationView.SetViewpointTable tolerates tab OR comma. Token = RightFront/RightRear/LeftFront/
        LeftRear + optional '+Flip'. Set WRITE_VIEWPOINT=False to leave the deployed viewpoint file alone.

Read-only on the xlsx (FileShare) so it works while the file is open in Excel. UTF-8 no-BOM, LF.
"""
import openpyxl

XLSX = r"D:/Unity/Lego_Assembly_6.4/data/step_tables/steps_60399_updated.xlsx"
FLY_TXT = r"D:/Unity/Lego_Assembly_6.4/unity/Assets/Settings/Config/steps_data_60399.txt"
VP_TXT = r"D:/Unity/Lego_Assembly_6.4/unity/Assets/Settings/Config/viewpoint_60399.csv"

WRITE_VIEWPOINT = True   # re-extract the authored viewpoint table from the xlsx

wb = openpyxl.load_workbook(XLSX, read_only=True, data_only=True)
ws = wb["60399"]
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


# -- fly-in TSV --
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
print(f"FLY  -> {FLY_TXT}\n   {n_rev} reveal rows + {n_slide} slide rows")

# -- viewpoint CSV (one per node, first occurrence) --
if WRITE_VIEWPOINT:
    vp_lines = ["node,viewpoint_direction"]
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
        vp_lines.append(f"{node},{vp}")
        n_vp += 1
    with open(VP_TXT, "w", encoding="utf-8", newline="\n") as f:
        f.write("\n".join(vp_lines) + "\n")
    print(f"VIEW -> {VP_TXT}\n   {n_vp} nodes")
else:
    print("VIEW -> SKIPPED (WRITE_VIEWPOINT=False; fly-in viewpoint deferred)")
