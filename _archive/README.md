# _archive/ — kept for the record, not in use

Moved out of the repo root on 2026-11-26. Nothing here is read by the client, the
server, or any script. Delete freely if you need the space (~24 MB).

| Item | What it is | Why it's here |
|---|---|---|
| `aruco_test_images/` | 32 photos from 2026-06-13: raw Quest captures + their `_crop_build` / `_crop_models` outputs | Fixtures from the 4-marker ArUco cropping work. Tracked in git, so history keeps them either way. No test code references them. |
| `adb_capture_test/` | 4 screenshots + `pull_latest_screenshot.sh` | From the 2026-05-30 comparison of ADB capture methods (`hw_shot_clean`, `hw_shot_mediastore`, `manual_shot`, `screencap_default`). Settled in favour of `metacam`. |
| `_config_backup_20260713/` | 4 Unity `.asset` files: `FlyInConfig_EasyCar60399`, `FlyInConfig_HardCar77234`, `ViewpointConfig_viewpoint_60399`, `ViewpointConfig_viewpoint_77243` | Hand-made backup before a config rewrite. The live assets are under `unity/Assets/Settings/Config/`. Gitignored. |
| `_pegasus_tmp/` | 7 PNGs of printed LEGO parts (`3070pb370_Black`, `3070pb372L/R`, `3504`, `53118pb02`, `54200`, `6801侧面 (2)`) | Source images for the 77243 printed-part textures. Already imported into the Unity scene, so these are the originals, not the assets in use. Gitignored. |
| `_scene_tree.txt` | Unity scene hierarchy dump, 2026-07-01 | Snapshot used while authoring the step tree. Stale — predates the layered-architecture refactor. Tracked in git. |
| `poster_session_prompts.txt`, `poster_session_recovered.md` | Notes recovered from a lost poster-writing session, 2026-08-05 | The poster itself shipped (`poster/poster_A1.{html,pdf}` in the thesis workspace). Gitignored (`poster_session_*.txt`); the `.md` is not. |
| `_amounts.json` | 125 bytes of participant payment amounts | Gitignored on purpose. Check it holds nothing personal before sharing the repo. |

Deleted outright in the same pass, not archived: `grep.exe.stackdump` (a crash
dump) and the root `__pycache__/` (2 regenerable `.pyc` files). Both were
gitignored, so they are not in history.
