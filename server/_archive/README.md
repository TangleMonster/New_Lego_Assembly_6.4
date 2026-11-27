# server/_archive/ — scratch and superseded files

Moved out of `server/` on 2026-11-27. None of this is read by the running
server (`server.py` only imports `cropper`, `rag`, `study_logging`,
`study_monitor`). Three items are still read by authoring scripts — see the
"Still referenced" column before deleting anything.

| Item | What it is | Still referenced by |
|---|---|---|
| `_77243_doc_paras.txt` | paragraphs extracted from `77243_instructions_updated.docx` | `gen_instructions_csv_77243.py` (`PARAS_TXT`) |
| `_old_flyin_77243.csv` | the pre-restructure 77243 fly-in table | `gen_flyin_xlsx.py` (`OLD_CSV`) |
| `_steps_data_77234_prev.txt` | previous deployed `steps_data_77234.txt`, kept as a rollback copy | `xlsx_to_flyin_txt.py` (`BACKUP` — future backups are written here too) |
| `_77243_instructions.md` | early markdown draft of the 77243 text steps | — |
| `_hard_centroids.csv` | per-piece centroids computed while debugging hard-car placement | — |
| `_placement_prompt_backup.txt` | copy of the placement prompt before a rewrite | — |
| `coordinates.json.bak` | backup of the easy-car coordinates | — |
| `coordinates_car_hard.json.bak_79step` | hard-car coordinates from the 79-step structure (before the official-steps restructure). Gitignored, so this copy is the only one | — |
| `_sim_ecore.out`, `_sim_pcore.out` | output of `_ondevice_sim.py` run pinned to efficiency vs performance cores | — |
| `debug_verify.http` | REST-client scratch requests against `/debug/verify_placement` | — |

Deleted outright in the same pass, not archived: `_server.log`,
`_server_restart.log`, `_server_restart.err.log`, `_conn_check.log`,
`_monitor_test.log` and `__pycache__/` — all gitignored and regenerable.
