# tools/ — one-off authoring scripts

Scripts that were run a handful of times to **author** the step tables in
`data/step_tables/`. They are not part of the runtime and nothing imports them.
Kept for provenance: they document how the authored tables were derived.

Moved here from the repo root on 2026-11-26 (see "Caveats" — some of them can no
longer run as-is).

## The 77243 (hard car) authoring chain

The curated mapping workbook was produced in versioned passes. Only the **final**
workbook survives; the intermediates (`_v2`, `_v3`, `_v4`) were working files and
are gone.

| Step | Script | In → Out |
|---|---|---|
| 1 | `gen_mapping_77243.py` | `unity/Assets/Lego_model/car_hard/Lego_77243_car_offical_steps.dae` + a braille-steps JSON → `steps_mapping_77243_system_official_braille.xlsx` |
| 2 | *(manual edits in Excel)* | → `..._v2.xlsx` |
| 3 | `fix_directions_77243.py` | `..._v2.xlsx` → `..._v3.xlsx` (reconciles braille wording against the system viewpoint per nav stop) |
| 4 | *(manual edits in Excel)* | → `..._v4.xlsx` |
| 5 | `gen_instructions_csv_new77243.py` | `..._v4.xlsx` → `server/instructions_77243.csv` |

`gen_mapping_77243.py` builds the three-way mapping: system step structure (from the
official-steps DAE) / official printed step numbers / Bricks-for-the-Blind text steps.

## Fly-in and viewpoint tables

| Script | In → Out |
|---|---|
| `gen_newstruct_77243.py` | `<new.dae>` + the Unity FlyIn/Viewpoint config assets → `data/step_tables/flyin_77243_official_steps.xlsx` and `viewpoint_77243_official_steps.xlsx` |
| `gen_flyin.py` | `<tree.txt\|model.dae> <dirs_source.xlsx> <out.xlsx> [flip]` — regenerates the fly-in review sheet, carrying per-piece directions forward by piece name. `flip` swaps front↔back and left↔right **once**; the output is then the new baseline. |

## Caveats

- **Run from the repo root.** `gen_mapping_77243.py` and
  `gen_instructions_csv_new77243.py` use paths relative to the current directory
  (e.g. `unity\Assets\...`, `server\instructions_77243.csv`), not to their own
  location. From `tools/` they will fail or write to the wrong place.
- **Three scripts cannot run as-is**, because their inputs no longer exist:
  - `gen_mapping_77243.py` → `%TEMP%\77243_braille_steps.json` (temp file, gone)
  - `fix_directions_77243.py` → `..._v2.xlsx` (intermediate, gone)
  - `gen_instructions_csv_new77243.py` → `..._v4.xlsx` (intermediate, gone)

  Reviving any of them means re-deriving its input first.
- `gen_newstruct_77243.py` and `fix_directions_77243.py` hard-code
  `ROOT = r"D:\Unity\Lego_Assembly_6.4"`. They break if the repo moves.

## Not here

The step tables that the **server** pipeline still reads live in
`data/step_tables/` and are consumed by `server/update_instructions_from_csv.py`,
`server/update_official_step_map.py`, `server/export_60399_txts.py` and
`server/_rebuild_60399_flyin.py`. Those are live tools, not one-offs.
