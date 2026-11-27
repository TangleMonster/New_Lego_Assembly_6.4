# Development Log — LEGO AR Assembly Assistant

**Project window:** 2026-06-02 → 2026-07-07 (project wrap-up)
**Platform:** Meta Quest 3 (passthrough MR) + Unity 6 client + Python FastAPI VLM server
**Active branch:** `refactor/layered-architecture` (21 commits ahead of `main`, merge-base `d118fb0` 2026-06-02; large uncommitted working tree — see §2)

This file has two parts: **Part I** is the final as-built summary of the whole system
(written 2026-07-07 from a full-repo survey); **Part II** is the dated session changelog
kept during development. Early planning notes from 2026-06-06 are archived in the Appendix.

---

# Part I — Final project summary (as of 2026-07-07)

## 1. What the system is

An AR assistant that guides a user through building a physical LEGO set on a Quest 3.
A virtual twin of the build sits on the real desk (registered to a printed 4-marker ArUco
board); each step's new pieces fly in with animation, a piece tray/list shows what to pick,
and a VLM on the server answers questions and checks the physical build against the target.

**Data flow:** user input (panel button / hand microgesture / controller / voice "lego …" /
chat text) → Unity `MessageBus` command → module → FastAPI server
(`/transcribe` ASR + intent classify, `/capture-screenshot` adb-metacam composited frame,
crop via ArUco → VLM verify/chat) → JSON reply over WebSocket → parsed action →
animation/highlight/panel feedback. Two LEGO models are switchable at runtime
(easy car 60399, hard car 77243) with per-model coordinates, instructions, and fly-in data.

Research context: MSc thesis user study on visual vs text-only AR assembly guidance
(RQ1 guidance efficacy, RQ2 difficulty×guidance interaction) — see §8.

## 2. Repository, build identity, and git state

| Area | Fact |
|---|---|
| Unity | 6000.4.3f1, URP 17.4.0, Input System 1.19, **Meta XR SDK `com.meta.xr.sdk.all` 201.0.0**, OpenXR loader ONLY (no legacy Oculus loader), single-pass instanced |
| Android | `com.ziangchen.legoassembly`, IL2CPP ARM64, minSdk 32 / target 34, GameActivity, `usesCleartextTraffic=true` (plain HTTP/WS to LAN server) |
| Manifest permissions | `HAND_TRACKING`, `USE_ANCHOR_API`, `USE_SCENE`, **`horizonos.permission.HEADSET_CAMERA`**, `INTERNET`, `RECORD_AUDIO`; `oculus.software.overlay_keyboard` required (system-keyboard fix) |
| Rendering (shipped) | Mobile_RPAsset: **renderScale 1.4 + MSAA 2x**, HDR off; OVRManager dynamic resolution **pinned 1/1**; FFR High via FoveatedRenderingSetup (device-confirmed `Fov=3`) |
| Build scene | `Main.unity` ONLY (legacy scenes ArUco / Main 1 / Main 2 / NewAIController / UISet / UISetPatterns deleted in working tree; `baseline.unity` = dead pre-refactor prototype, not in build) |
| APK | `lego_assembly_4.2.apk` at repo root, 177 MB, built 2026-07-06 18:37 (filename version is manual; PlayerSettings still 0.1.0/code 1). Does NOT include post-18:37 changes |
| Server | Python 3.12 + FastAPI; `server/.venv`; deps notably: faster-whisper, `av==13.1.0` (pinned for old-macOS wheels), opencv-contrib (aruco), **chromadb + sentence-transformers REMOVED** (2026-07-07 JSON migration) |
| Git | Branch `refactor/layered-architecture`; `main` untouched since 2026-06-02. **~375 dirty + 252 untracked files**: the entire `App/Study/` layer, VerifyAimController, Exploded*, ServerDiscovery, HoldButton, ExperimentControlPanelView, `install_tools/`, baked `PieceThumbnails/` etc. exist ONLY in the working tree. Committing this is a wrap-up must |
| Repo layout | `unity/` (client) · `server/` (FastAPI + benches + eval_logs) · `install_tools/` (deployment) · `dist/` (built packages) · `data/step_tables/` (authored step tables = source of truth) · `tools/` (one-off authoring scripts, see `tools/README.md`) · `docs/multi-model-design.md` · `STUDY_PROTOCOL.md` · `lego_tool/` (legacy DAE/PDF→GLB converter) · `_archive/` (dead scratch, see `_archive/README.md`) |

(Repo root was tidied on 2026-11-26: the loose authoring scripts moved to `tools/`,
the step/fly-in/viewpoint tables to `data/step_tables/`, dead scratch to `_archive/`.
Root now holds only `DEV_LOG.md`, `STUDY_PROTOCOL.md`, `EXPERIMENT_PROTOCOL_EN.md`
and the project directories. `steps_77243_updated.xlsx` is no longer in the repo —
it lives in the thesis workspace under `previous_version/`.)

## 3. Unity client architecture — Command-Bus + pure core

The 1557-line `AssemblyStepController` monolith was restructured (decided 2026-06-13) into
**MessageBus + pure Domain kernel + ports + config ScriptableObjects**. The monolith script
still exists on disk but has ZERO scene references (dead code; the GameObject carrying
CompositionRoot still bears its old name).

| Layer (`Assets/Scripts/App/`) | Contents | Notes |
|---|---|---|
| `Core/` (**only asmdef**, `Lego.Core`, zero refs) | `MessageBus` (sync typed pub/sub + `Published` study tap), `MessageCatalog` (the entire app contract: nav/verify/positioning/model/exploded/baseline commands + StepChanged/PlacementResult/AssistantBusyChanged/… facts), Domain (`StepState` sub-step navigation, `AssemblyModel`, `AssemblyActionParser`, `PlacementMath`, `ExplodedLayout`, `RevealOrientation`), Ports (`IServerGateway`, event-based `IVlmGateway` with `SendVerify(capture:false)`, `IRunLogger`), Config SOs (`LegoModelProfile`, `FlyInConfig`, `CorrectionConfig`) | Headless-testable; **33 EditMode unit tests green** (`Tests/EditMode/CoreLogicTests.cs`) |
| `Application/` (POCOs) | `NavigationModule` (only StepState mutator, absolute `/position` sync), `ActionDispatchModule` (only VLM-action consumer, tags auto-advance as `StudySource.Auto`), `VerificationModule` (**120 s watchdog** vs silent round-trip loss), `AssistantBusyModule` (verify+chat → one busy fact), `BaselineModeModule` (kiosk-gated), `CoordinateExportModule` | Built once, re-pointed (never re-subscribed) on model switch |
| `Infrastructure/` | `HttpServerGateway`, `CustomBackendVlmGateway` (wraps Meta LlmAgent + CustomBackendProvider WS + ImageUploader), `FileRunLogger` | The only place HTTP/WS/provider DTOs live |
| `Presentation/` (17 views) | StepView (step geometry + sub-step flattening), **AnimationView** (ALL piece motion: fly-in, staging+submodel slide, reverse, correction, replay, exploded, ¾ reveal, snap-home registry), HighlightView, ViewManipulationView, ChatPanelView(+Meta), ControlPanelView(+Meta), PieceIdLabelView, VerifyAimController, ExperimentControlPanelView, PanelChrome, HoldButton, TriggerSoundView, ModelSelectorButtons, StepHierarchy | Saved `Main.unity` wires the **original uGUI views** (verified by scene GUID scan); the Meta-UISet re-skin views/builders exist in parallel but are NOT in the saved scene |
| `Composition/` | `CompositionRoot` (single wiring point, exec order −100: permissions → shader warm → cached-host + UDP discovery → build graph → view Inits in load-bearing order → `LoadModel` 9-step re-point) + `ModelCatalog` (scene refs per model + flyIn/viewpoint TextAssets) | `CompositionRoot.Active`/`Send<T>` escape hatch for legacy input scripts |
| `Study/` (`Lego.Study`) | `StudyLog` (JSONL dual-write: local file + upload queue), `StudyLoggerView` (bus tap → `cmd/*`+`fact/*`, clock handshake, batch upload), `StudySession` (kiosk mirror), `StudyInput` (ambient modality tag Button/Gesture/Controller/Voice/Auto/Debug), `StudyTelemetry` (5 Hz head pose, hand-loss, 1 Hz perf) | Pure observer riding the bus tap |
| `Editor/` (18 tools) | One-click builders for all panels (uGUI + Meta UISet variants), `SetupMultiModelTool`, `ExplodedViewSetupTool`, Fly-In import/auto-detect, `PanelMinimizeRetrofitTool`, `LegoDebugMenu`, voice-HUD builders; legacy `Scripts/Editor/`: DAE material/flatten/read-write fixers + `PieceThumbnailBaker` | Menus under `Tools/Lego/…` |

**Invariants:** every input modality publishes the SAME command structs (so one subscriber
— trigger sound, study logger — covers all inputs for free); build-once/re-point-on-switch;
verify split into intent (`VerifyPlacementCommand`) vs execution (`VerifyStoredFrameCommand`).

## 4. Client feature inventory (with verification status)

Status legend: ✅ device-verified · 🟡 compiles + editor/Link-verified only · ⬜ needs wiring/rebuild.

**Guidance & animation**
- Per-piece **fly-in** with authored directions (CSV physical-frame → baked through per-model body axes), per-submodel staging + rigid slide-in as its own nav stop; sub-step navigation (easy 19 top-level steps, hard 79 top-level / ~182 nav stops per the fly-in export). ✅ (long-standing)
- **Three-quarter reveal**: 35° auto-rotate before fly-in, quarter chosen from new-piece distribution (`RevealOrientation`, per-model axes); suppressed in REAL-TIME positioning. 🟡
- **Breathing outline highlight** on in-flight pieces; step highlight + repeat; baseline-mode red flash on failed verify. ✅
- **Reverse/replay**: submodels explode only their own leaves; slides return rigidly. 🟡
- **Exploded view** (X-toggle arm, fist→open explode / open→fist collapse, `ExplodedLayout` kernel, rotation-lock while armed, HUD badge): code complete + unit-tested, **currently INERT** — `ControllerCommandRouter.explodedModeEnabled=false` and scene wiring (`Tools/Lego/Setup Exploded View`) not run. ⬜
- **Piece tray / piece list / detail popup**: live 3D previews (baked thumbnails since 07-06: 284 PNGs in `Resources/PieceThumbnails`, zero runtime Camera.Render), filters + text/voice search, auto-open per step, minimize chrome, leaf highlight. ✅ (tray/list) / 🟡 (07-05 switch-rebuild fix)
- **Piece-ID labels** (== `coordinates.json` ids), catalog-prebuilt per model, TMP Overlay + Always-Included-Shaders fix for device. ✅
- **Placement correction**: VLM wrong-piece report → reproduce wrong pose → animate back home (`PlacementMath`, quarter-turn snap). ✅ (feature) — but see verify accuracy caveats §7.

**Panels & UI**
- Four world-space panels (Chat, Control, Piece List, Step Summary) + standalone **Experiment start/stop marker panel** (1.5 s long-press → `session/experiment_start|stop` timestamps only). All have PanelChrome minimize; sortingOrder fix for mutual occlusion. Saved scene: all present, Debug_Canvas + Keyboard_Canvas inactive. 🟡 (experiment panel unverified in play)
- **Chat panel**: streamed replies, "Thinking …" for every VLM round-trip (`AssistantBusyChanged`), screenshot preview shows the **server crop = exactly what the VLM sees** (`/crop-test` reuse, gesture captures mirrored via `DebugLog.EmitCrop`), button gating (Verify needs a fresh frame and fires `VerifyStoredFrameCommand` directly; Send needs text; placeholder hint before first capture). 🟡
- Meta UISet re-skins of all four panels exist as parallel builders/views (not in saved scene). System keyboard: `requiresSystemKeyboard` + overlay_keyboard manifest landed; needs on-device confirm. ⬜

**Input modalities** (all publish the same bus commands, all study-tagged)
- **Voice**: always-on wake word `"lego"` (server-side strip + fuzzy aliases), 12 s re-armable wake window, energy VAD, busy-pause during VLM; earcons + level sphere (Siri-style waveform) + status badge + red-pulsing record FX. End-to-end verified 2026-07-02. ✅
- **Hand microgestures**: default scope = swipe nav; modal **screenshot mode** (two-hand-fist enter, hardened against brick-grip false triggers) with per-mode bindings (SwipeForward capture / ThumbTap verify / SwipeLeft exit); viewfinder shown at the single choke point. ✅
- **Controller**: stick flicks → synthetic swipes (same dispatch), A = screenshot mode, right grip = capture (in-mode only), left Menu = debug panel, X = exploded (disabled); ISDK locomotion suppressed with watchdog. ✅
- **Unified verify flow** (07-05 redesign): ANY verify trigger → `VerifyAimController` → viewfinder + head-still (1 s within 5°/s & 0.03 m/s, 5 s cap) auto-capture → verify stored frame; fresh-frame reuse skips re-capture; grip/gesture captures feed the same slot. Chat Verify button bypasses aim (needs existing frame). 🟡 needs device pass.
- **ArUco positioning — two-mode** (07-05 rework): NORMAL (default) = one-shot animated recenter, ArUco writes nothing at rest, grab-release stays put; REAL-TIME (2 s long-press Recenter, button turns green "Auto Recentering") = continuous per-frame board tracking + release-flies-back; reveal suppressed. Board layout **recalibrated from the actual printed PDF** (Unity `k_boardLayoutUnits` == server `BOARD_LAYOUT`); 4-marker fusion default; pin/board-lock legacy code fully deleted; gimbal-lock fix (X→Y→Z extrinsic). **detectMarkers now gated** to Locked/Resetting/overlay — the 07-06 frame-drop fix. 🟡 needs device pass (fusion orientation, heights after de-pin).

**Capture / screenshot**
- Sharp path: `POST /capture-screenshot` → server adb `TAKE_SCREENSHOT` (metacam composited passthrough+virtual), **max square 2160²** since metacam v197 (per-axis 3840×2160 clamp; probed exhaustively — no alternative trigger exists; only clamp-independent option would be in-app MediaProjection, untested). Client + server both clamp to 2160. ✅
- Viewfinder aligned to the metacam region (left-eye, `captureHalfFovDegrees`); suppressed during capture. ✅
- Off-head = metacam produces nothing on v197 (used to give black frames) — operator must watch `_last_crop.jpg`/scrcpy during remote sessions.

**Other**
- Multi-model runtime switching (profiles + catalog + selector buttons, per-model server state sync, generation-guarded). ✅
- Grab collider fitter (no more "grabbing air"), grab false-trigger mitigations, hand occluder (real OVRHandVisual mesh). ✅
- Boot GPU warm: mesh upload + render-based shader warm (sub-pixel draws through the real XR pipeline — deliberately NOT a recorded SVC). 🟡 not profiled on device.
- Trigger sound cue on every command (Meta poke sound, cooldown). ✅

## 5. Server (`server/server.py`, ~2550 lines)

**Endpoints** (FastAPI on `0.0.0.0:8000`): `/health`, `/current_step`,
`/increment_step`+`/decrement_step` (legacy), `POST /position` (absolute step + sub-path),
`PUT /model/` (VLM switch, validated), `POST /lego_model` (LEGO model switch: coords +
instruction collection + step reset), `POST/GET /coordinates(/store)`,
`GET /instructions/{n}` (+`?sub=<node>` per-leaf text), `POST /debug/verify-placement`,
`POST /upload-image` (12 s metacam-priority window), `GET/POST /crop-method`,
`POST /crop-test`, `POST /transcribe`, `POST /capture-screenshot`, `/stats`, `/last-crop`,
`/rag/import|status|clear`, `WS /ws/{client_id}` (chat/verify pipeline), plus study router:
`GET /session/current`, `POST /session/start|end|events`.

**VLM provider layer**: `OPENAI_COMPAT_PROVIDERS` registry — openrouter, lm_studio,
dashscope, zhipu, moonshot, volcengine, stepfun, **qianfan**, **lmuai** (grey relay, marked
DEV-ONLY in code) — plus native `anthropic`. Lazy clients, one `call_openai_compat()`
dispatch, `_strip_cache_control` for strict endpoints, env-selectable
`VLM_MODEL/VLM_PROVIDER/CLASSIFIER_MODEL/CLASSIFIER_PROVIDER`.
⚠ **Current working-tree default = `gpt-5.5` via `lmuai`** (dev experiment wiring, also in
the Unity provider asset with `syncModelBeforeChat=1` — the asset is baked into the APK).
The study stack decided for China deployment is **`ernie-4.5-turbo-vl` via qianfan (VLM) +
`qwen3-30b-a3b-instruct-2507` via dashscope (classifier)**; keys for both are in `.env`,
smoke-tested. **Must be switched back (server default or `.env` + Unity asset + APK rebuild)
before any study session.**

**Intent pipeline**: deterministic whole-utterance alias table (zero latency) → classifier
model (temp 0, max_tokens 40). Client can override intent on the WS message.

**ASR**: faster-whisper, hardware-aware auto-pick — CUDA → `small.en` float16 (2.54 % WER,
~195 ms p50); CPU → `base.en` int8 (~831 ms). Windows CUDA DLL PATH-prepend + startup warmup
with graceful CPU fallback. Wake-word strip + aliases + fuzzy ≥ 0.7 at utterance start.

**Verify pipeline (honest state)**: production sends **ONE cropped image** with the cached
lean placement prompt (static system per model = prompt-cache key; per-step data in the user
turn; temp 0). Two-image split (`cropper.split_two`) exists and is the only measured accuracy
lever, but **is NOT wired into production** — it lives in benches only. Confidence gate
`MIN_VERIFY_CONFIDENCE=6` retained (known: decorative for ERNIE — anti-calibrated).
Rotation errors snapped to quarter turns; every verify archives the exact VLM bytes for
ground-truth scoring.

**Cropping**: `CROP_METHODS = off/fixed/heuristic/aruco/paper`; live `.env` = **aruco**
(4× DICT_4X4_50 corner markers, two detector profiles unioned over a scale ladder,
homography + tighten-to-build, graceful fallback chain ending at full frame). Live-tunable
env knobs, `POST /crop-method` runtime switch.

**Instruction store**: since 2026-07-07 **plain JSON** (`instructions_store/lego_assembly.json`
19 steps + `lego_assembly_car_hard.json` 79 steps, + one `orientation_frame` record each),
chroma-shim API so callers unchanged; rebuilt from the xlsx `instructions` sheet via
`update_instructions_from_csv.py` (edit sheet → re-run → restart server). Legacy `rag_db/`
orphaned on disk.

**Study logging**: per-session dir `study_logs/<stamp>_<pid>_<sid8>/` (events.jsonl, verify/
crops, audio/, session.json), restart-reattach, 20-min timer event, full provenance snapshot
on start (git SHA, model config, coord md5…). Operator CLI `study_cli.py start|end|status`.
**Ground truth for objective data = the CLIENT-side files** (`persistentDataPath/StudyLogs/
study_*.jsonl`, AutoFlush) — WS upload frequently fails wholesale (`sys/log_drops`); server
side is the semantic complement (ASR/chat/verify). `merge_participant.py` fuses both on the
client wall-clock `tw`.

**UDP discovery**: asyncio listener on **:8001**; probe `LEGO_DISCOVER_V1|<nonce>` →
HMAC-SHA256-signed unicast reply; shared secret must byte-match `ServerDiscovery.cs`;
per-peer rate cap; `discovery_probe.py` standalone tester.

## 6. Content & data pipeline

| Asset | Easy car 60399 | Hard car 77243 |
|---|---|---|
| Geometry | `Lego_model/car_easy/lego_60399_car_updated.dae` | `car_hard/Lego_77243_car_updated.dae` |
| Steps / pieces | 19 top-level / 40 pieces | 79 top-level / 244 pieces (~182 nav stops) |
| Coordinates | `server/coordinates.json` (19-step re-export landed) | `server/coordinates_car_hard.json` |
| Instructions | `instructions_store/lego_assembly.json` | `…_car_hard.json` |
| Unity config | `Profile_car_easy.asset` + FlyInConfig + `steps_data_60399.txt`/`viewpoint_60399.txt` | `Profile_car_hard.asset` + … (`77234` filename typo, content is 77243) |

Authoring loop: edit `steps_*_updated.xlsx` (instructions sheet / fly-in sheet) →
`update_instructions_from_csv.py` (server text) / `xlsx_to_flyin_txt.py` + auto-importer
(Unity fly-in bake) → restart server / re-enter play. Coordinate loop: in-app
`ExportCoordinatesCommand` → `POST /coordinates/store`. Axis conventions differ per car and
are encoded in the profiles (easy: y=length, +y front; hard: z=length, +Z front; .dae import
mirrors X) — fly-in CSVs are authored in the PHYSICAL car frame and baked through
`modelFront/Right/Up`.

## 7. Model selection & evaluation program (the evidence base)

All benches live in `server/` with raw logs under `server/eval_logs/` (51 run dirs).
Full details in the Part II entries; conclusions that stand at wrap-up:

- **ASR** (`asr_bench.py`, GSC+FSC, two-pass GPU-accuracy/CPU-latency): Whisper justified vs
  Vosk (2–6 % vs 9.5 % WER); `small.en` on the idle RTX 3080 = 2.54 % WER @ ~195 ms →
  implemented as the hardware-aware default. On-device (XR2) simulation rejected offloading
  to the headset (worse on both axes).
- **Intent classifier** (`classify_eval.py`, 64 cases): **qwen3-30b-a3b-instruct-2507 = 100 %**
  within the production 40-token budget, 1.9 s — deployed default.
- **Verify-by-VLM** (verify_bench / hard_verify_bench / cross_model_bench over 16 labelled
  scenarios): **marginal for every model**. Ceiling = GPT-5.5 strict-pass 0.50 (fp 0.03,
  42 s, China-blocked); best deployable = Seed-2.0-lite 0.38 (30 s, too slow for the <10 s
  requirement); best domestic-and-fast = ERNIE (9 s) but strict 0.12 with fp 0.69 over-flag;
  **rot90 is a near-universal blind spot**; prompt framing (gated / binary) only moves the
  precision↔recall operating point. Production reality check (07-06, qianfan direct):
  commercial `ernie-4.5-turbo-vl` ≪ the benched open-weights 424B — verify essentially
  yes-biased (1/9). **Conclusion: verify accuracy must NOT ride on VLM perception; the
  architectural fix is pose-locked twin render + coordinate/geometry-driven missing/rotation
  checks (deterministic, ms-fast). Two-image split remains the only measured prompt-side
  lever and is still un-wired in production.**
- **Chat quality** (`chat_eval.py`, neutral judge): ERNIE 4.4/5, 100 % Chinese, honest under
  stressors — fine for guidance chat; Qwen3-VL disqualified (deterministic fabrication).
- **Deployment decision (standing)**: China stack = ERNIE-turbo-vl (chat + constrained-best
  verify) + qwen3-30b classifier, chosen by elimination under {China-deployable, <10 s};
  the GPT-5.5/lmuai relay wiring is DEV-ONLY (ToS/privacy/latency all disqualify it for the
  study; it exists to quantify the ceiling for the thesis limitations section).

## 8. User study readiness

- **Design** (2026-07-05 final): between-subjects **Option A hardened** — 3 groups
  `paper` / `vr_baseline` (text-only, animations off) / `vr_treatment`, each builds
  easy→hard from piece 1 under ONE modality, kiosk-locked; difficulty within. Powered
  N=72 (30/30/12) ideal, fallback N=36; RQ2 pre-registered secondary. DVs: per-step time,
  error rate (GATM post-hoc video coding), TLX, UEQ-S; per-build trust probe + Jian TIAS
  for VLM trust; forms frozen in `Questionnaire_Booklet_BetweenGroups.docx` (+TLX variant).
- **Objective logging**: implemented end-to-end (bus tap + modality tags + auto-advance
  separation + session layer + server JSONL + 5 Hz telemetry + per-verify image archive);
  client-local file = truth source; `study_cli.py` session control; experiment start/stop
  marker panel for window cropping. One pilot dataset exists (participant1, 2026-07-05,
  47 938-line local log; merge tooling proven).
- **Protocol**: `STUDY_PROTOCOL.md` — condition definitions, camera/clap sync, ~2 h 20
  run-sheet, GATM double-coding SOP, VLM-verdict ground-truth labelling SOP, freeze
  checklist (APK hash / server SHA / prompt / schema_version) — freeze pending pilot.
- **Deployment mode**: remote site — rented Quest shipped to the participant; participant's
  OWN Win/Mac computer runs the server package on the same WiFi; researcher supervises via
  remote desktop + scrcpy. Requires the §9 package to be correct.

## 9. Remote deployment & packaging (`install_tools/`)

One-click chain, all authored + reviewed 2026-07-06/07, **not yet rehearsed on a clean
machine**: `build_package.py` (split default: `dist/…_windows.zip` 371 MB + `…_macos.tar.gz`
376 MB, each = runtime server subset + coordinates + `.env.example` + requirements +
platform adb + HF cache pre-seed + APK + platform README) · `start_server.bat/.command`
(self-elevate → firewall TCP 8000/UDP 8001 → adb finder → uv-bootstrap venv → run) ·
`deploy_headset.*` (USB → install APK → WiFi adb; re-run after every headset reboot) ·
`reconnect_adb.bat` · `collect_logs.*` (adb-pull StudyLogs/PipelineLogs + server logs →
tar.gz; CRLF/LF + tar drive-colon landmines fixed) · `uninstall.*` · `discovery_probe.py`.
Known platform gotchas are documented in the generated READMEs (macOS app-firewall silently
eats the discovery broadcast; Gatekeeper right-click-Open; Windows admin prompt).

⚠ **Three packaging bugs found in the 2026-07-07 wrap-up survey (the built dist packages
are presumed broken; fix + rebuild before shipping):**
1. **Launcher↔package layout mismatch** — all 10 launchers assume they live in a
   `windows/`/`macos/` subfolder (`PKGDIR=%~dp0..`), but `build_package.py` copies them to
   the package ROOT → `.env`/`.venv`/APK resolve one level ABOVE the unzipped folder.
2. **Dead RAG store shipped** — packages contain legacy `rag_db/` but NOT
   `instructions_store/*.json` (the store the migrated `rag.py` actually reads) →
   instructions come back empty on a participant machine.
3. `prefetch_models.py` still seeds the now-unused `all-MiniLM-L6-v2` (sentence-transformers
   was removed from requirements — the step fails/warns and wastes time; whisper seed stays).

## 10. Device performance & visual quality (final state)

- **Frame drops root-caused twice**: (a) PieceList runtime thumbnail rendering (fixed —
  offline bake to Resources); (b) the REAL steady-state killer, Profiler-confirmed:
  `ArUcoTrackingAppCoordinator.Update` running full-res GPU→CPU readback + `detectMarkers`
  on the main thread even when writing nothing (spikes 86–600 ms) — fixed by gating
  detection on the write state. Residual (optional): detection cost while REAL-TIME mode is
  actually tracking (downscale readback / CONTOUR / async readback ideas parked).
- **GPU**: bandwidth-bound, not ALU-bound. Shipped = renderScale 1.4 + MSAA 2 (≈ baseline
  bandwidth, full supersampling, steady 72); dynamic resolution pinned (it caused the
  historical blur); FFR High confirmed live. Unity Profiler shows no GPU time on Quest —
  use `ovrgpuprofiler` / VrApi logcat.
- **OVROverlayCanvas for text panels: tried and REVERTED** — DepthTested config made text
  razor-sharp without flicker, but the compositor layer occludes the ISDK ray reticle
  (unfixable by config); user chose eye-buffer sharpness instead. Full working config
  preserved in Part II in case it returns.
- Dev-build (`DEBUGGABLE`) overhead + per-log stack traces identified; **ship a Release
  IL2CPP build for the study**.

## 11. Open items at wrap-up (prioritized)

**Blockers before any study session**
1. Switch VLM defaults back to the China stack (server default/`.env` AND
   `Custom Backend Provider.asset`) → **rebuild APK** (asset is baked in;
   current default is the DEV-ONLY gpt-5.5/lmuai relay).
2. Fix the three §9 packaging bugs → rebuild both dist packages → clean-machine rehearsal
   (Win + Mac) + real-headset dry run.
3. Commit the working tree (the entire study/deployment layer is uncommitted).
4. On-device verification pass over the 🟡 items: unified verify flow, ArUco two-mode
   (fusion orientation + model height after de-pin), chat button gating + placeholder,
   thinking indicator, experiment marker panel, system keyboard, HoldButton under
   poke/ray, baked-thumbnail + detect-gating frame-rate re-check, Release build.
5. Decide exploded view: run `Tools/Lego/Setup Exploded View` + enable
   `explodedModeEnabled`, or ship with it off (currently inert).
6. STUDY_PROTOCOL freeze checklist after pilot (APK hash, server SHA, prompts, schema).

**Known open bugs / gotchas (non-blocking)**
- Verify UX: non-placement VLM replies (e.g. "need photo") leave `VerificationModule`'s
  run-log unclosed (pre-existing; watchdog recovers state).
- `rag.import_rag_store()` (`/rag/import`) still writes the OLD schema — don't use for the
  current stores.
- Easy-car `_handle_compare` path + legacy step endpoints are dead code kept for reference.
- Wake-word edge cases (leading filler defeats wake; 4-letter fuzzy false-wakes) —
  documented 2026-07-02, accepted.
- metacam v197: off-head produces NO frame (regression vs black frame) — remote-ops
  awareness; 2160² ceiling is native, don't chase it.
- Model catalog "77234" filename typos (content correct) — cosmetic, renaming would break
  GUID references; leave.
- `EdgeOutlineRenderer` runtime-created materials still compile at first use (minor hitch).

**Deliberately rejected / parked**
- Exploded fly-in staging (auto-explode at step start) — user-reverted, do NOT re-add.
- OVROverlayCanvas panels — reverted (reticle occlusion), config archived.
- On-device Whisper — rejected on evidence (worse latency AND accuracy).
- In-app MediaProjection capture — the only clamp-independent capture path, untested spike.
- Geometry/pose-locked-twin verify — the agreed *right* fix for verify accuracy; designed,
  not built. First step if verify accuracy ever becomes load-bearing.

---

# Part II — Session progress (changelog)

**2026-07-07**

- **Instructions "RAG" migrated ChromaDB → plain JSON.** Every read was an exact id lookup
  (`get(ids=["step_N"])`) — never semantic retrieval — so the vector DB was dead weight.
  `rag.py` now reads `instructions_store/<collection>.json` through a `_JsonCollection`
  shim exposing the old Chroma surface, so `server.py` + the loaders are unchanged;
  `chromadb` + `sentence-transformers` (and their torch download) removed from
  requirements. Verified byte-for-byte identical output across all 19+79 steps + both
  orientation frames. One-time exporter `export_rag_to_json.py`; legacy `rag_db/` kept as
  backup (orphaned).
- **build_package.py: split platform packages by default** — `dist/…_windows.zip` (only
  .bat launchers + win adb) + `dist/…_macos.tar.gz` (only .command + darwin adb, exec bits
  preserved via tar filter); per-platform READMEs; models seeded once and mirrored;
  `--combined` restores the old single folder. Fixed a **latent adb-path bug** present in
  ALL previous packages: adb landed at the package root while every launcher looks in
  `platform-tools/` — the bundled adb was never used on a clean machine (masked by MQDH on
  the dev box). Documented the **macOS application-firewall discovery gotcha**
  (participant-reported): "Block incoming connections" on Python silently eats the UDP
  :8001 broadcast while loopback keeps working — always probe from a second machine.
- **Wrap-up full-repo survey** (8-agent workflow) for this document. It found three NEW
  packaging bugs (see Part I §9): launchers assume a platform subfolder they're no longer
  in; the packages ship the dead `rag_db/` and omit `instructions_store/`; prefetch still
  seeds the removed MiniLM embedder. Also confirmed: saved Main.unity wires the original
  uGUI panels (not the Meta re-skins); current VLM default in BOTH server code and the
  Unity provider asset is the DEV-ONLY gpt-5.5/lmuai pair; easy-car coordinates.json is
  the 19-step re-export (the old 21-step mismatch gotcha is RESOLVED).

**2026-07-06**

- **Device frame-drop root cause (Profiler over ADB, real headset)**: NOT GPU, NOT dev-build
  floor — worst frames were 86–600 ms of `ArUcoTrackingAppCoordinator.Update` doing a
  full-resolution GPU→CPU readback + `detectMarkers` on the main thread every 3rd frame,
  even in NORMAL mode at rest (detection ignored the write gate). Fixed: detection now runs
  only while Locked/Resetting/overlay-requested. Secondary spike fixed the same day:
  PieceList generated 244 thumbnails at runtime (one Camera.Render each) — replaced by an
  editor bake (`Tools/Lego/Bake Piece Thumbnails` → `Resources/PieceThumbnails/`, 284 PNGs,
  runtime `Resources.Load` with render fallback). Also: APK is DEBUGGABLE (dev overhead +
  full stack traces per log) → ship Release for the study; `Curl error 7 localhost:8000`
  reconfirmed the discovery/host dependency. Diagnostic method notes (VrApi logcat fields,
  `ovrgpuprofiler`, prox_close wake trick, no-BindingFlags Profiler reading) recorded.
- **Visual quality pass**: GPU is bandwidth-bound (97 % fragment-shading stall, ALU 40 %);
  bandwidth ∝ renderScale²×MSAA → shipped renderScale 1.4 + MSAA 2x ≈ baseline bandwidth
  with full supersampling at steady 72. Dynamic resolution left pinned 1/1.
  **OVROverlayCanvas trialed on the Step-Summary panel and fully reverted**: with
  DepthTested + AlphaToMask + dedicated layer (never 31!) + superSample the text was
  visibly sharper and flicker-free, but compositor layers render over the whole eye buffer
  → the ISDK ray reticle disappears behind the panel (no config fixes this). Config
  preserved here for the record.
- **Remote-deployment tooling completed** (all code-done, reviewed; not clean-machine
  rehearsed): UDP auto-discovery (HMAC-authed wire protocol, client cache, retry loop;
  6 review bugs fixed pre-commit) · VerificationModule 120 s watchdog (the stuck-verify
  fix — a silently lost round-trip froze Check forever) · `install_tools/` launcher suite
  (.bat/.command pairs, uv-bootstrapped venv, firewall automation, adb auto-find,
  collect_logs with CRLF/tar landmines fixed, uninstall) · `build_package.py` +
  `prefetch_models.py` · `ADB_DEVICE` stale-default killed at source · `rag_db` CWD
  landmine fixed at root · `av==13.1.0` pinned after a real Apple-Silicon install failure ·
  live deploy bug on the real Quest (FOR/F quoted-path parsing) fixed and verified
  end-to-end (WiFi adb reconnect works).
- **China stack wired + reality-checked on the production path**: defaults set to
  qianfan/dashscope direct (keys filled, smoke-tested). Key gotcha: the benched
  `ernie-4.5-vl-424b-a47b` is an open-weights slug qianfan does NOT serve — the commercial
  `ernie-4.5-turbo-vl` was selected from `GET /v2/models`, and on 9 labelled easy cases its
  verify is effectively unusable (yes-bias, product 1/9) — as are turbo-vl-32k, qwen3-vl-235b
  and qwen-vl-max (0–1/9). Confirms: chat/classify fine domestically; verify must go
  geometric. For a dev-only ceiling check, GPT-5.5 via the lmuai relay was wired
  (max_tokens 4096, Unity http timeout 120 s) and was the only model catching real faults
  (2/3) at 32–47 s — disqualified for the study (latency/ToS/privacy), kept for the
  limitations section. ⚠ this left gpt-5.5/lmuai as the working-tree default — revert
  before the study.
- **metacam screenshot trigger investigation closed** (5-agent probe on device): under
  v197 there is NO alternative trigger to `TAKE_SCREENSHOT` — all sibling actions/AIDL/
  broadcasts/keyevent/screencap paths are dead or signature-gated, the 3840×2160 clamp is
  native (2160² = true max square), and PCA tops out at 1280² passthrough-only. Only
  clamp-independent candidate: in-app MediaProjection (consent dialog + foreground service,
  untested). Client/server 2160 clamps confirmed correct. New v197 regression: off-head →
  no file at all.
- **Experiment start/stop marker panel** built + added to Main.unity (`LegoExperimentPanel`):
  1.5 s long-press toggles pure `session/experiment_start|stop` StudyLog timestamps for
  post-hoc window cropping; self-contained (no bus/CompositionRoot).
- **Chat panel button gating rework** (supersedes part of 07-05): Verify button lights only
  with a fresh stored frame and fires `VerifyStoredFrameCommand` directly (no aim);
  Send lights only with text; screenshot mode reachable only via its button/gesture;
  placeholder hint in the preview before the first capture (auto-created if unwired).
- **Piece-ID labels on device fixed**: TMP Overlay shader was stripped from the build —
  added to Always Included Shaders.

**2026-07-05**

- **ArUco positioning reworked into two explicit modes** (user's 7-point request):
  NORMAL (default) = one-shot animated recenter on demand/startup/model-switch, ArUco
  writes nothing at rest, grab-release stays put, ¾ reveal allowed; REAL-TIME (2 s
  long-press on Recenter via new `HoldButton`, button turns green) = continuous per-frame
  board solve, release flies back, reveal suppressed (positioning wins). The whole legacy
  pin/lowest-plane/board-lock machinery was **deleted outright**; model rest height now
  comes solely from profile `boardPositionOffset`. Root-caused the crooked-orientation bug
  to a badly calibrated 2026-06-13 board layout (~2× spacing + skew): recalibrated from
  the actual printed PDF via `cropper.calibrate_board_layout` and synced Unity
  `k_boardLayoutUnits` == server `BOARD_LAYOUT`; 4-marker fusion restored as default
  (min markers = 1). Fixed a genuine gimbal-lock bug in rotation offsets (Euler →
  X→Y→Z extrinsic AngleAxis). Recenter now also squares up the reveal rotation
  (`ResetRevealToBase`); Axis gizmo detached from positioning. 26-agent adversarial review;
  a preventive ≥2-marker gate was added then REVERTED after it broke recenter with one
  visible marker. Compiles; NOT device-verified.
- **Unified verify flow**: all verify triggers (chat button, voice "lego check", gesture,
  debug) now publish `VerifyPlacementCommand`, consumed by the new `VerifyAimController`:
  show viewfinder → head-still (1 s) auto-capture (sharp metacam + crop preview) → publish
  new `VerifyStoredFrameCommand` → `VerificationModule` verifies the stored frame via new
  `IVlmGateway.SendVerify(capture:false)` — zero typing, no double capture; a fresh manual
  capture (screenshot-mode swipe / right-grip / chat button) is reused instead of re-aiming.
  Control-panel Check button removed from the scene; chat panel gained a Verify button.
  Screenshot mode unified: chat button toggles the SAME modal mode as the two-hand fist;
  viewfinder show/hide lives at the single enter/exit choke point; right-controller grip
  captures while in mode. Empty-text Send no longer demands a question. 26-agent + 3-lens
  review fixed 4 real bugs (re-entrancy gate, try/finally state release, OnDestroy
  coroutine kill). Compiles; needs device pass + (optional) Verify-button field wiring.
- **Chat panel = the VLM's eyes**: preview now shows the SERVER CROP (reused `/crop-test`,
  zero server changes) for every capture path — gesture/grip captures broadcast via
  `DebugLog.EmitCrop` and mirror into the panel; "Thinking …" indicator on ALL VLM
  round-trips via `AssistantBusyChanged` (feedback text replaces it when present). Noted the
  `CompositionRoot.Active`-null-during-Init timing trap: views must late-bind bus
  subscriptions in `Start()`, not `Init()`.
- **System keyboard fix**: `requiresSystemKeyboard` + `oculus.software.overlay_keyboard`
  manifest feature — input fields should summon the HorizonOS keyboard (needs APK rebuild
  to confirm; plan B = in-app keyboard, C = voice dictation).
- **PieceList model-switch no-rebuild fixed**: `PiecePreview3D` new-Material(null) crash was
  starving the `ModelSwitched` subscription in `Start()`; guarded + subscription moved
  ahead.
- **Study design + questionnaire finalized for between-subjects** (Option A hardened,
  single-site single-set constraint): 3 groups paper/vr_baseline/vr_treatment, easy→hard
  per participant, kiosk-locked; `Questionnaire_Booklet_BetweenGroups.docx` delivered.
  First pilot dataset captured (participant1): 47 938-line local client log vs 2 122-line
  server mirror — cemented the "client file is the truth source" rule and produced
  `merge_participant.py`.

**2026-07-02**

- **Verified the voice "呼出" (wake-word) pipeline end-to-end** — the Siri-style `lego`
  activation that gates always-on Active listening. Validated empirically on three
  independent layers (not code-read alone):
  - **Deterministic core (server, real code).** Ran `strip_wake_word` + `detect_command`
    (alias path, zero model calls) over 30 cases — exact `lego`, ASR-mishearing aliases
    (leggo/legos/eggo/legoland/lega), fuzzy ≥0.7 (`leco`→0.75), one-breath (`lego next
    step`), bare wake (`lego`), and negatives (no wake word, mid-sentence `…lego…`, empty).
    **30/30 pass.**
  - **Live speech → `/transcribe` (real server + faster-whisper small/int8).** Synthesized
    utterances with Windows SAPI TTS and POSTed real audio to a local server on `:8000`.
    Wake gate scored **0 false-triggers / 0 misses** on correctly-transcribed input:
    `Lego next step`→wake ✓, `Lego zoom in`→wake ✓, `Lego is this correct?`→wake ✓,
    `Next step.` (no wake word)→no-wake ✓, `lego` (Zira voice)→wake ✓, `lego lego`→wake ✓.
  - **Client arming state machine (adversarial review, 13 agents).** Independently reviewed
    `VoiceController` (HandleTranscript / ActOn / ArmWakeWindow) + the server↔client JSON
    contract: **contract correct**, one-breath / two-breath / ignore logic correct, **no
    blocking bug**. 7 minor/nit edge issues confirmed, 3 dismissed.
  - **Verdict: wake-word activation works as designed** — the happy path is solid across
    all three layers.
- **Known wake-gate edge issues (all minor/nit — none break activation):**
  - `strip_wake_word` (first-token match) is simultaneously **too loose** — 0.7 fuzzy on
    the 4-letter word makes `leg`/`ego`/`logo`/`legs`/`eggo` false-wake — and **too strict**
    — a leading filler defeats it (`hey lego …` → first token `hey` → no wake).
    `server.py:639/658/662`.
  - A two-breath follow-up spoken while the prior clip is still transcribing is **silently
    dropped** (`!_busy` gate, no cue/log); recoverable by waiting for the wake beep.
    `VoiceController.cs:542`.
  - Wake window is timed at transcription-**response** time, not speech time → whisper
    latency eats the 8 s budget (shrinks the effective window; a hard mis-Ignore needs a
    short window / slow ASR). `:790`.
  - `AutoStartWhenReady` wedges at "No microphone" if mic permission is granted >15 s after
    launch (first-run only, recoverable via the panel toggle). `:271`.
  - Cosmetic: the status badge can flicker Working→Asleep during an in-flight upload. `:484`.
  - Bare isolated `lego` is ASR-fragile (David TTS voice → "let go" → no wake; Zira → ok);
    one-breath `lego <command>` is more robust than two-breath.
- **Harness (transient, cleaned up):** a `strip_wake_word`/`detect_command` battery script +
  SAPI-TTS clips, run against a local server; no repo changes were left behind.

**2026-06-15**

- **Optimized the VLM placement-verification prompt** (`server.py`) — fewer tokens, lower
  latency, same/better accuracy, validated empirically on real captures (not guessed):
  - **Lean rewrite.** Replaced the ~2,300-token verbose `PLACEMENT_VERIFICATION_PROMPT_TEMPLATE`
    (kept, unused, as the documented baseline) with a compressed prompt (`PLACEMENT_RULES_HEAD`
    + `PLACEMENT_RULES_TAIL`). ~58% fewer input text tokens, ~28% less output, ~24% lower latency.
    A/B-tested vs the baseline on 3 real step-2 captures (3 reps, temp 0): the lean prompt was
    *equal-or-more-stable*. Dropped the per-piece "observations" chain-of-thought — empirically it
    did NOT improve accuracy (a CoT-keeping variant was actually noisier) while it cost output/latency.
  - **Prompt caching.** Split into a STATIC system (rules + orientation frame, identical every call
    → marked `cache_control: ephemeral`) + a per-step USER data block (step/instructions/coords). The
    static block (~1,265 tok) now caches across all steps & users: verified `cached_tokens=1265` on
    repeat calls, ~24% cheaper per call. Orientation frame moved out of per-step instructions into the
    cached system (`build_static_placement_system`); `_handle_placement` no longer calls
    `_with_orientation` (the holistic compare path still does).
  - **temperature=0 + max_tokens=1536** for the verify path (was provider-default temp, 5120 cap).
  - **Tooling kept for reproducible prompt iteration:** `server/prompt_bench.py` (real-call A/B
    harness: token/latency/verdict per prompt × image), `server/cache_test.py` (cache + verdict check),
    `server/bench_prompts/` (lean + a control "safe" variant that keeps observations), and the
    `bench_*.json` measurements. The existing `/debug/verify-placement` endpoint drives the same path.

**2026-06-06**

- **Fixed placement-verification false PASS** (`server.py`): a low-confidence /
  "please give a clearer view" reply was being reported as `is_complete = true`, silently
  advancing the user past a wrong build. Added a `MIN_VERIFY_CONFIDENCE = 6` gate — a step
  now passes only when the model is confident **and** found no problem; otherwise it is
  reported as UNVERIFIED with a re-capture hint. Applied the same gate to the plain
  compare path.
- **Removed color dependence from the verification prompts** (`server.py`): physical
  bricks are frequently different colors than the virtual render (e.g. target yellow vs.
  physical orange). Both the placement and compare prompts now instruct the model to
  judge and match pieces by shape, stud count, orientation, and relative position only —
  never by color.
- **Investigated auto-crop (Plan A)**: empirically tested three local CV heuristics
  (bright/low-saturation paper, saturated-color union, largest saturated blob) on 6 real
  captures. All failed on the cluttered desk (keyboard, UI panels, cables, mouse, other
  LEGO, monitor act as distractors). Conclusion: pure-CV cropping is only viable on a
  cleaned desk; otherwise use the cheap-VLM bounding-box fallback. Not shipped to avoid
  cropping the build out.

**2026-06-23**

- **Meta official trigger cue on every command** (`TriggerSoundView.cs` + `CompositionRoot`):
  added a single bus subscriber that plays Meta's official Interaction-SDK button-press sound
  (`Interaction_BasicPoke_ButtonPress.wav`, imported to `Assets/Resources/Audio/`) on **every**
  command. Because all input sources (control panel, hand gesture, micro-gesture, voice→VLM,
  debug) publish the SAME command structs to the `MessageBus`, one subscriber covers every
  trigger uniformly — and any future command/input gets the cue for free. `CompositionRoot`
  `AddComponent`s it at runtime (no scene wiring) and loads the clip from Resources. A 50 ms
  cooldown collapses a double-published command into a single click instead of a flam. Volume /
  cooldown / clip are overridable in the Inspector if the component is placed in the scene.

**2026-07-02**

- **ASR model selection — turned the unmeasured `/transcribe` model choice into a benchmark.**
  The voice path (`server.py` `get_whisper_model`) hard-coded faster-whisper **`small` (multilingual)**
  and that choice was never measured. Since the commands are **English-only**, this was likely
  suboptimal (English `.en` weights beat multilingual at the same size). Built a reproducible
  harness and ran a two-pass benchmark on public spoken-command datasets.
  - **Harness:** `server/asr_bench.py` (+ `server/asr_report.py` combiner). Paired design
    (same subset for every model), fixed seed=1234, stratified subsampling, official test
    splits only, incremental crash-safe CSV. Outputs under `server/eval_logs/asr_bench_*`.
  - **Datasets** (`server/asr_data/`): **GSC** = Google Speech Commands v0.02 official test set,
    10 command words (up/down/left/right/on/off/stop/go/yes/no) → isolated-word **kwHit**
    (target word ∈ hypothesis, ignoring Whisper's short-clip filler; WER is meaningless on
    1-word refs and inflates >100%). **FSC** = Fluent Speech Commands official test split
    (3,793 utt, speaker-independent; HF mirror `leo19941227/fluent_speech_commands`) → phrase-level
    **WER/CER**. Accuracy on n=800 FSC + 700 GSC; latency on n=250 FSC.
  - **Two passes, mirroring deployment** (ASR runs on the SERVER, not the headset):
    accuracy = **GPU** (RTX 3080, float16, beam=5); latency = **CPU int8 beam=1** (== production
    config). GPU needed `nvidia-cublas-cu12`+`nvidia-cudnn-cu12` (ct2 wheel doesn't bundle them)
    and a **PATH-prepend** of their `bin/` dirs — `os.add_dll_directory` is NOT honored by
    ct2's native loader on Windows (see `register_cuda_dlls`).
  - **Results (FSC WER% ↓ = accuracy; CPU p50 ms = deployment latency):**

    | model | FSC WER% | GSC kwHit% | CPU p50 ms |
    |---|---|---|---|
    | medium.en | 2.08 | 88.3 | 5991 |
    | **small.en** | **2.54** | 88.6 | **2215** |
    | small (multi, prod) | 2.90 | 87.4 | 2258 |
    | distil-medium.en | 3.46 | 89.7 | 4989 |
    | base.en | 4.33 | 86.6 | 831 |
    | distil-small.en | 5.55 | 87.1 | 2032 |
    | tiny.en | 6.06 | 85.7 | 454 |
    | vosk-small-en (Kaldi) | 9.53 | 80.4 | 842 |

  - **Findings / data-backed answer to "why this model":**
    1. **Why Whisper at all** — the non-Whisper baseline (Vosk, Kaldi) is 9.53% WER vs Whisper's
       2–6% at comparable CPU latency (Vosk 842 ms ≈ base.en 831 ms, 2× the WER). Justified.
    2. **English-only beats multilingual for free** — `small.en` (2.54%) ≥ prod `small` multilingual
       (2.90%) at identical latency (2215 ≈ 2258 ms). Swap `small`→`small.en` is a free win
       (margin is small ~0.4 WER pts, so "at least as good, and the English-specialized peer").
    3. **Which size depends on WHERE it runs** — on CPU, latency binds: medium.en (6.0 s) and
       distil-medium (5.0 s) are unusable; the viable knee is **base.en** (0.83 s, 4.3%) for
       sub-second or **small.en** (2.2 s, 2.5%) for ~2 s.
    4. **Distillation is a CPU trap** — distil-medium is SLOWER than small (5.0 vs 2.2 s) yet less
       accurate than medium; distillation speeds the decoder, but CPU is encoder-bound → the gain
       only materializes on GPU.
    5. **Highest-impact lever (MEASURED)** — the server has an idle RTX 3080 but `server.py` runs
       whisper on **CPU** (`WHISPER_DEVICE=cpu`). A GPU latency pass (same FSC-250, beam=1,
       device=cuda float16 → `eval_logs/asr_bench_gpu_latency`, compared in
       `eval_logs/asr_latency_cpu_vs_gpu.md`) shows **3.6×–23× speedup**, bigger the larger the
       model (CPU scales badly with size, GPU barely moves): tiny 454→127 ms (3.6×), base 831→144
       (5.8×), **small.en 2215→195 (11.4×)**, distil-medium 4989→220 (22.7×), **medium.en
       5991→299 (20×)**. On GPU **every** model is <300 ms p50 → the latency constraint vanishes
       entirely and you just pick the most accurate. **Recommend: `WHISPER_MODEL=small.en`
       (2.54% WER, 195 ms) or `medium.en` (2.08%, 299 ms) + `WHISPER_DEVICE=cuda`.** (Also confirms
       #4: distil's decoder speedup DOES show on GPU — distil-medium 220 ms < medium 299 ms — but
       is useless on CPU where the encoder dominates.)
    6. GSC (isolated words) barely separates models (kwHit 85–90%) — single-word commands are
       "easy"; phrase-level (FSC) is where model choice shows.
  - **Limitations (Discussion / future work):** (a) no **in-domain** set — our actual LEGO commands
    on the real Quest near-field mic in a noisy build environment are untested; public sets are a
    reproducibility/comparability proxy only, with domain (smart-home/keywords ≠ LEGO) and acoustic
    (clean phone mic ≠ Quest) mismatch. (b) `torch` in the server venv is **CPU-only**, so NeMo
    Parakeet / wav2vec2 GPU baselines were skipped (reinstalling CUDA torch risks the prod venv);
    Vosk is the only cross-architecture point. (c) Latency n=250 (P50/P95 stable, but medium/distil
    on CPU dominated wall-clock — a smaller n would have sufficed).
  - **Implemented (2026-07-03) — device-decides-model in `server.py` `get_whisper_model`.**
    Replaced the hard-coded `small`(multilingual)/CPU default with a hardware-aware pick
    (`_resolve_whisper_config`): **CUDA present → `small.en` on GPU float16** (2.54% WER, ~195 ms),
    **CPU-only → `base.en` int8** (4.33% WER, ~831 ms sub-second). Rationale (incl. the
    full-sentence-Q&A-to-VLM argument for keeping WER low) is documented in the function's
    docstring. Added `_register_cuda_dlls` (PATH-prepend of the nvidia cuBLAS/cuDNN wheel bin
    dirs — `os.add_dll_directory` is NOT honored by ct2's Windows loader) and a startup
    `_whisper_warmup` that forces the lazy cuBLAS load so a broken GPU env falls back to
    `base.en`/CPU at load time, not on the user's first voice command. `WHISPER_DEVICE` /
    `WHISPER_MODEL` / `WHISPER_COMPUTE` still override any field. Verified: on this box resolves
    to `('small.en','cuda','float16')` and transcribes correctly; the resolution matrix (CPU→base.en,
    GPU→small.en, forced-cpu→base.en, model override) all check out.
  - **On-device (Quest 3) feasibility — simulated by CPU-throttling this PC (`_ondevice_sim.py`).**
    Motivation: "what if Whisper ran ON the headset instead of the server?" Quest 3 = Snapdragon
    XR2 Gen 2 (4nm, ~SD 8 Gen 2): octa-core Kryo (1×3.19 + 4×2.8 + 3×2.0 GHz), Adreno 740 GPU,
    Hexagon NPU, 8 GB. **No CUDA** — on-device Whisper is ARM-NEON CPU (whisper.cpp) or the Hexagon
    NPU (QNN, needs model conversion); the Adreno GPU has no usable Whisper path, so the server's
    GPU speedup does NOT transfer on-device. Simulated the CPU path on an i5-13400F by pinning
    faster-whisper (int8/beam1) to **4 E-cores** (Gracemont, closer to Quest's A-cores than the
    4.6 GHz P-cores) with `cpu_threads=4` (~a Quest app's core budget). Measured p50: tiny.en 697 ms,
    base.en 1283 ms, small.en 3749 ms — RTF 0.30/0.53/1.53, which **matches mobile whisper.cpp prior
    art** (tiny/base ≈ real-time, small below real-time), validating the proxy's order of magnitude.
    A real Quest AR session adds ~1.5–2.5× (ASR contends with tracking/passthrough/render for CPU +
    thermal throttling; the sim gave it 4 dedicated cores), so **estimated on-device p50: tiny ~1.0–1.7 s,
    base ~1.9–3.2 s, small ~5.6–9.4 s**, plus battery/heat. **Conclusion: on-device is worse on every
    axis** — server GPU `small.en` (195 ms, 2.54% WER) beats on-device `tiny.en` (~1–1.7 s, 6.06% WER)
    on BOTH latency AND accuracy. Keep the server-offload architecture; on-device only if offline is
    mandatory (then tiny/base with 1–3 s + battery cost, or a Hexagon-NPU port).

**2026-07-03**

- **Enabled the missing shader-warmup half of the boot GPU warm (first-draw hitch fix).**
  `CompositionRoot`'s startup warm previously only uploaded mesh buffers
  (`WarmAllModelMeshes`); the shader half was an empty `ShaderVariantCollection` slot
  (`shaderWarmup: {fileID: 0}` in Main.unity — a no-op), so switching models / revealing a
  new step still compiled shader variants on the render thread at first draw (the main
  hitch source). **Deliberately did NOT go the record-an-SVC route:** an SVC recorded in
  the Editor misses the XR stereo-instancing + URP global-keyword combinations actually
  used on Quest, so `WarmUp()` would compile the wrong variants and the on-device hitch
  would survive. Instead the coroutine (renamed `WarmAllModelGpuResources`) now does a
  **render-based warm**: after the mesh-upload pass it collects ONE representative
  (mesh, material, submesh) per unique material across ALL catalog models (inactive models
  + future steps included) and draws them through the real URP pipeline with
  `Graphics.DrawMesh` — 0.5 m in front of the camera (in-frustum, so not culled), at
  0.0001 scale (sub-pixel, invisible), 8 draws/frame, `ShadowCastingMode.On` to also
  compile the ShadowCaster pass. This compiles the EXACT runtime variants/PSOs, stereo
  included, with zero assets to record/maintain. Scale: ~8 unique materials on the easy
  car (81 renderers) — per-material, not per-mesh, so the warm is a handful of draws.
  The `shaderWarmup` SVC slot is kept as an optional hand-curated extra (e.g. for
  runtime-created materials). Verified: compiles clean; editor Play smoke test shows
  `Camera.main`=CenterEyeAnchor present, no exceptions from the coroutine (the two boot
  errors — StepView init-order log + Meta LlmAgent provider — are pre-existing).
  Highlight shaders remain covered by the separate per-model `HighlightView.PrewarmModel`.
  NOT yet profiled on-device (Quest 3) — do a before/after switch-hitch check when convenient.
  Known not-covered: `EdgeOutlineRenderer`'s runtime-created line/transparent material
  variants still compile at first outline use (minor).

- **Exploded-view mode (爆炸图): X-toggled, hand-driven whole-build explode with guaranteed gaps.**
  New feature spanning all layers of the refactor. Flow: LEFT-controller **X** toggles the
  mode (no UI button; `ControllerCommandRouter` → `ToggleExplodedModeCommand`); while armed,
  `ExplodedGestureTracker` classifies BOTH hands with the wrist-relative joint-ratio math from
  `TwoHandFistVerifier` (curl < 1.20 = fist, extend > 1.55 = open, band between = hysteresis;
  no stillness/palm gates — a fist→open fling is fast by nature) and publishes
  `ExplodeAllCommand` on both-fist→both-open / `CollapseAllCommand` on both-open→both-fist.
  `AnimationView` (the only piece mover) owns the motion + state: explode runs the PlayReverse
  settle preamble, snapshots each assembled leaf's SETTLED pose (residual-aware, not raw body
  home) into its own registry, and tweens along offsets from the new pure kernel
  `ExplodedLayout` (Core/Domain, unit-tested): radial spread about the union centre + deterministic
  Gauss-Seidel AABB separation until every pair clears `explodedGapMeters` (0.6 s MoveSet, zero
  stagger). Collapse tweens back to the snapshots; every interrupt (nav, model switch, baseline,
  verify reply, reverse, replay) snap-collapses FIRST so `CaptureBodyHomes` can never record
  displaced homes. State broadcast via `ExplodedViewChanged(ModeOn, Exploded)`:
  `MicrogestureCommandRouter.EnterScreenshotMode` refuses while armed (single choke point =
  every entry path blocked; arming also exits an active screenshot mode);
  `ExplodedRotationLock` swaps the ArUco coordinator to ManualReset (release must not animate
  the user's rotation away) and re-writes the grabbed model root's position+scale every
  LateUpdate — rotation passes through, so grabbing turns the model in place (spec: 锁定
  position 只能旋转); `ViewManipulationView` suppresses Zoom; `GrabColliderFitter` re-arms its
  settle window so the grab box grows over the exploded cloud and shrinks back (0.9 s window >
  0.6 s flight). Sound cues via `TriggerSoundView` Sub<> for all three commands. Kernel verified
  in-engine (2×2×2 touching cluster → 0 gap violations) + 5 new EditMode tests; whole project
  compiles clean. **Scene wiring pending:** run `Tools/Lego/Setup Exploded View` (adds the two
  components to GestureControl) and SAVE Main.unity.

- **Exploded-view review pass (14-agent adversarial verify) — 4 root causes fixed.**
  (1) `ExplodeAll` now runs a shared `StopReproduce()` in its preamble — a live
  placement-correction coroutine otherwise keeps writing its piece's transform through the
  whole explode (piece jumps out of the cloud to the VLM's wrong coordinate, then sits
  collapsed at home while `_exploded==true`). (2) The layout kernel now receives boxes in
  BODY-HOME space (each centre minus the piece's residual staging offset): mid-submodel,
  the staged cluster + assembled body are bimodal, and spreading about the union centre
  scaled the body↔staging separation itself — shoving the whole cloud off the board.
  Offsets still apply to the pieces' CURRENT settled positions, so each cluster bursts in
  place. (3) `ExplodedGestureTracker` grew false-trigger guards: poses ignored while the
  model's Grabbable is selected (+0.4 s post-release blank), while either hand is within
  0.25 m of the build, and primes expire after 1.5 s — because a wrap grab IS a four-finger
  curl (the screenshot fist rejects grips with thumb/palm/stillness gates that a fast
  fist→open fling can't pass, so this tracker guards by grab-state/proximity/expiry
  instead). (4) New `ArUcoTrackingAppCoordinator.SetExternalPoseHold(bool)`: while
  exploded-view mode is armed the write gate parks in Free — no per-frame ArUco-vs-pin
  fight, an in-flight reset is finished (never captured mid-air), `PinLowestPlanes` is
  skipped (pieces exploding below the marker plane were hoisting the whole stepsRoot every
  frame — invisible in the Editor, device-only), and `RecenterToBoard` is refused.
  Review also REFUTED two findings (no action): Main.unity already serializes the new
  AnimationView fields; the RecenterCommand rotation-clobber scenario doesn't survive the
  real code paths. All recompiled clean; `SetExternalPoseHold` verified present via
  reflection probe.

- **Exploded-view mode badge (标识).** New `ExplodedModeIndicator.cs`, modeled 1:1 on the
  VoiceStatusIndicator idiom (self-built world-space canvas pill, procedural sprites, no
  GraphicRaycaster / raycastTarget so it never eats pointer rays): a head-locked badge in
  the UPPER field of view (voice badge owns the lower edge) that appears the moment X arms
  the mode and disappears when it drops. Cyan + steady while armed ("Exploded View:
  fist-to-open explodes"), orange + pulsing dot while pieces are out ("Exploded:
  open-to-fist collapses") — the label doubles as the gesture hint and explains why
  screenshot mode refuses while armed. Driven by the ExplodedViewChanged bus fact
  (CompositionRoot subscribe-with-retry). Label text is ASCII-only on purpose: the
  project's only TMP font (LiberationSans SDF) ships no CJK/arrow glyphs. Setup tool
  updated: `Tools/Lego/Setup Exploded View` now also creates a DEDICATED child GameObject
  under GestureControl for the indicator — it writes its own transform every LateUpdate to
  follow the head, so it must not live directly on the shared input object. Compiles clean.

- **China-deployment model selection — 3-round multi-agent bench, pick = ERNIE-4.5-VL +
  Qwen3-30B (2026-07-04).** OpenRouter 403-blocks Anthropic/OpenAI/Google models for CN
  IPs (since ~2026-03) and api.anthropic.com has never supported the mainland, so the
  participant-home deployment cannot use Claude. Server got a lazy-client
  `OPENAI_COMPAT_PROVIDERS` registry (qianfan/dashscope/zhipu/moonshot/volcengine/stepfun
  + openrouter/lm_studio), one `call_openai_compat()` dispatch used by chat + compare +
  placement + classifier (`_strip_cache_control` for strict endpoints), env-selectable
  defaults (`VLM_MODEL/VLM_PROVIDER/CLASSIFIER_MODEL/CLASSIFIER_PROVIDER`), optional API
  keys (clear "needs X in .env" error instead of boot refusal), and PUT /model/ provider
  validation. Three benches ran as ultracode workflows (46 agents total) with adversarial
  raw-log audits per round — the audits caught a systemic harness artifact twice:
  reasoning-style models (GLM-4.6V, Kimi-K2.6, Step-3.7, MiniMax-M3) burn max_tokens on
  thinking and return empty/truncated content that scored as silent 0s (fix:
  reasoning-field fallback + EMPTY_CONTENT-as-error + per-config max_tokens; classify
  needed CLASSIFY_MAX_TOKENS≥512 for the same reason — note production classify uses 40).
  RESULTS. Verify (two_split, 6 old + 3 NEW user-labelled cases, n≤36/model):
  **ERNIE-4.5-VL 0.50 old / 0.92 new — the ONLY model that sees a 1-stud shift (8/8)**,
  vs Sonnet-4.6 0.17/0.17 (can't see the shift at all), seed-2.0-lite 0.33/0.50 (twin-case
  0%-vs-100% split = image-quality sensitive), GLM-4.6V 0.33/0.25 (80-124s = unusable
  live), Qwen3-VL-235B 0.17/0.00 (pure yes-bias, "all correct, confidence 9" every rep).
  Caveats: ERNIE is high-recall/low-precision (flags the in-place twin piece too;
  coordinates it reports are wrong — fault-CLASS is what's reliable) and confidence is
  anti-calibrated across the board (MIN_VERIFY_CONFIDENCE gate is decorative now).
  Classifier (64-case intent eval): **Qwen3-30B-A3B-instruct-2507 100%** (4 runs, only
  model to solve every tricky/held-out case, works inside the production 40-token budget;
  1.9s avg via OpenRouter), haiku/seed-1.6-flash 98.4% (same single miss). Chat (10 Qs
  incl. ZH + honesty stressors, ×2 reps, NEUTRAL gemini-2.5-flash judge after round-1's
  sonnet-as-judge self-preference was flagged): sonnet 4.9 > GLM-4.6V 4.85 ≈ Kimi 4.75 >
  seed 4.45 ≈ **ERNIE 4.4 (gap-fill run: 20/20 answered, 100% ZH, 5% mild halluc)** >
  Qwen3-VL ×2 4.2 with **20% deterministic fabrication** ("There are 6 steps left." —
  both judges, both reps; disqualifying for guidance). DEPLOYMENT: VLM=ERNIE-4.5-VL via
  qianfan (both verify+chat; single provider), classifier=qwen3-30b via dashscope;
  .env.example documents the pair. New bench assets: 3 new labelled cases (509/538_step7
  tail-shift, 615_step9 slope-180°; crops via crop_by_paper, splits via a blob-gap
  splitter), accuracy_probe --only/--cases flags, chat_eval.py (new, neutral-judge
  capable), classify latency instrumentation. GOTCHA left open: car_easy RAG is 19-step
  renumbered but coordinates.json is still the 21-step legacy export — steps ≥15 feed the
  VLM contradictory instructions/coords until the Unity re-export lands.

- **HARD-car verify + "classification-gate" prompt A/B (2026-07-04) — reverses the
  easy-car pick under a strict metric; the gate is a minor calibration tool, not the
  bottleneck.** New harness `hard_verify_bench.py` + `verify_prompts/hard_nogizmo_2img.txt`
  (gizmo + orientation-frame REMOVED per request; two-image virtual-top/physical-bottom
  split from a `crop_by_paper` crop; tail-on-right convention). Two user-labelled hard
  cases: test1 = step5 id0 rounded tile rotated 180° (rounded end should face tail/right,
  faces front/left); test2 = step6 id0 MISSING. Custom scoring: pass = caught the true
  fault on id0 AND did not false-flag a correct partner (records catch/fp separately;
  verify_bench.score_case has no "missing" primary). FULL 9-model sweep (reps=3, strict
  metric): **Sonnet-4.6 67% > Seed-2.0-lite 50% ≈ Kimi 50% > GLM-4.6V 33% > … > ERNIE-4.5-VL
  0%**. ERNIE's easy-car dominance did NOT transfer: it catches the 180° rotation every time
  but ALWAYS over-flags the correct partner (fp 100% → strict pass 0), and is BLIND to the
  missing piece (asserts "present but shifted" for the empty slot). Missing-detection is a
  broad blind spot — only Seed/Kimi/Sonnet catch it; ERNIE/Qwen×2/MiniMax hallucinate it
  present; GLM/Step/MiniMax even flag the wrong (present) partner as missing. No single
  domestic model handles both fault types. Then A/B'd the user's hypothesis ("the prompt
  lacks a detect→classify→fix gate") with two gated variants (`hard_gated_2img.txt` verbose,
  `hard_gated_lean_2img.txt` terse) — presence roll-call + ≥1-stud shift threshold +
  anti-over-flag rule — across ERNIE/Sonnet/Seed, reps=4. FINDINGS: (1) the gate has a real
  but NARROW structural benefit — the terse variant eliminated ERNIE's rotation over-flag
  (fp 0.75→0 while restoring catch 0→1.0, a perfect rot180 cell) and stabilized Seed's
  symmetric-pair missing LABEL (catch 0.75→1.0, fp→0). (2) The VERBOSE variant BACKFIRED:
  "over-flagging is as bad as missing a fault" pushed weak models to lazy all-ok — ERNIE
  rotation catch 3/4→0/4 ("Great job!"), Sonnet 0.75→0.12. Keep gates TERSE. (3) The gate
  CANNOT fix perception: forcing ERNIE to roll-call yielded "present" for the empty slot in
  8/8 gated reps (proving perceptual blindness, not mis-formatting); Sonnet consistently
  mis-assigns WHICH twin is missing. (4) No single-prompt winner: v2 helps Seed, hurts
  Sonnet. CONCLUSION: the real deficiency is perceptual (models can't see absence / resolve
  180-vs-90 on a rounded tile), not a missing classification structure. Missing-detection
  should become a COORDINATE/GEOMETRY check in code (the app has per-id coords; render a
  pose-locked twin — the only lever that moved accuracy per the earlier placement-verify
  investigation), not a VLM "is there a brick here" ask; the fix STRATEGY stays downstream
  (deterministic), never in the prompt. Adopt `hard_gated_lean_2img.txt` for the domestic
  models (curbs over-flag + stabilizes labels without killing recall); drop the verbose gate.
  Caveat: n=2 cases, single symmetric-pair scene, reps=3–4 → each cell is 3–4 binary trials
  (±25% swing); directional, not definitive. All raw replies + scores saved under
  server/eval_logs/hard_verify_{full0704,v0_current,v1_gated,v2_lean}/.

- **International-VLM verify ceiling (2026-07-04) — the task is at the EDGE of current VLM
  capability; no frontier model blows past the domestic pick.** Built `cross_model_bench.py`
  (unified easy+hard, two_split full-res, gizmo-free `cross_v0`/`cross_gated` prompts,
  fault classes rot90/rot180/shift/missing, catch/fp/pass scoring) over all 14 clean
  labelled cases (9 easy + 4 hard-angle rot180 + 1 missing; 2 diagonal missing shots dropped
  — virtual/physical overlap in y, unsplittable). Harness fix that mattered: dropped the
  coord fields from the JSON schema because scoring never uses coordinate VALUES — ERNIE (and
  others) wrote prose into `wrong_coord` arrays (`[approx. same x, but…]`) → json.loads failed
  → silent 0; parse failures went from many to 0/14. Also caught a Gemini budget artifact:
  Gemini-2.5-Pro is a thinking model, default 1536 tokens got eaten by reasoning leaving
  ~130-char truncated JSON (21/28 raws unparseable) — re-ran at 8192, truncation 21→1.
  RESULTS (v0, artifact-corrected): **GPT-5.5 pass 0.46 / catch 0.46 / fp 0.04, hard 0.80,
  missing 1.0 — the only trustworthy, artifact-free, above-chance verifier**, but slowest
  (42s avg, reasoning). Gemini-2.5-Pro (fixed) pass 0.18 / catch 0.21 / fp 0.39 — uniquely
  the ONLY model with non-trivial rot90 recall (2/4) + perfect missing (2/2), but weak on
  rot180/shift and over-flags. Mistral-Medium-3.1 recall-ok but precision-disaster (fp 0.36
  v0 / 0.64 gated, yes-bias). Claude-Opus-4.8 & Llama-4-Maverick collapse (pass 0.04, hard 0,
  id-swap the missing partner → fp 1.0 on missing). Grok-4.20 short-circuits (1.2–2.2s, too
  fast to be reasoning over two images; a degenerate reply called both pieces absent) →
  effectively unusable. CROSS-CUTTING: (1) rot90 is a near-universal BLIND SPOT — only Gemini
  catches it; the gated prompt zeroed rot90 recall for ALL models. (2) The gated prompt HURT
  net (killed rot90, cut GPT-5.5 shift recall, made Mistral hallucinate missing) — do not
  adopt as-is. (3) Ceiling ≈ domestic, NOT above: GPT-5.5 hard 0.80 ≈ Sonnet-4.6 hard 0.75;
  no international model exceeds the domestic result, though GPT-5.5 is cleaner (fp 0.04) than
  ERNIE's over-flagging. TAKEAWAY: verify-by-VLM tops out ~0.46 overall for the best available
  model and can't see rot90 — reinforcing the architectural fix (coordinate-driven missing
  check; the hardest faults shouldn't ride on VLM perception). Caveats: small-n (rot90 n=4,
  missing n=1 scene ×2 reps), the 4 hard rot180 are one scene at different angles (rep/angle
  unstable), so per-fault rates are anecdotal. Raw data: server/eval_logs/cross_intl_{v0,gated}/
  + cross_gemfix_{v0,gated}/.

- **Unified apples-to-apples verify bench (2026-07-04) — reverses the deployment pick from
  ERNIE to Seed-2.0-lite under the strict metric.** Ran ALL 10 decision-relevant models
  (4 domestic + Sonnet ref + 5 international; excluded Grok=short-circuits and
  Kimi/Step/MiniMax/GLM=45-160s latency-disqualified) through ONE harness: cross_model_bench,
  16 photos each an independent scenario (14 two_split + 2 composite for the diagonal
  unsplittable missing shots), identical catch/fp/pass metric (over-flagging PENALIZED,
  fault-class-based), cross_v0 & cross_gated prompts, reps=2. RANKING (best prompt):
  **GPT-5.5 0.50 / fp 0.03 / hard 0.79 (international CEILING, China-blocked) > Seed-2.0-lite
  0.38 / fp 0.22 / hard 0.71 / missing 1.0 (BEST DEPLOYABLE) > Mistral 0.22 ≈ Gemini 0.22
  (both fp ~0.56 over-flag) > ERNIE 0.12 / fp 0.69 > Opus 0.12 ≈ Sonnet-ref 0.12 >
  Qwen-235B 0.06 ≈ Llama 0.06 > Qwen-30B 0.03**. THE REVERSAL: ERNIE's earlier easy-car 0.50
  was under the LENIENT product metric (over-flag counted safe); under the strict apples-to-
  apples metric its chronic over-flagging (fp 0.69) collapses it to 0.12, while Seed-2.0-lite
  (ByteDance) becomes the top deployable-in-China model — beating every deployable option and
  trailing only the blocked GPT-5.5 by 0.12. So the metric choice, not the model, drove the
  old ranking. This is a genuine PRODUCT decision: if over-flagging is acceptable (the app
  just plays an extra in-place correction animation) ERNIE stays viable and is 3-4x faster
  (9s vs Seed 30s); if false corrections would confuse study participants / confound the
  guidance-quality measurement, Seed's clean precision wins. Confirmed artifacts & fixes:
  Gemini NOT re-truncated after the 8192 budget raise (genuine over-flag, not the earlier
  bug); Qwen-235B/Qwen-30B/Llama are genuinely non-functional (correct schema but say "all ok"
  on 18-20/32 faulted cases = yes-bias, not parse artifact); Opus "BADJSON" rows were
  chain-of-thought prose before valid JSON (recovered); ERNIE's first run had 15/32 429
  rate-limits (qianfan via OpenRouter under high concurrency) — re-ran solo at concurrency 2,
  clean. rot90 remains the near-universal blind spot (only Seed nets any pass, 0.25).
  VIABILITY VERDICT: verify-by-VLM is MARGINAL — best model 0.50, best deployable 0.38,
  rot90 unsolved — not production-ready as a standalone; reinforces the architectural fix
  (coordinate/geometry-driven missing + rotation checks, don't ride on VLM perception).
  Caveats: severe small-n (rot90 n=4, missing n=6 incl 2 harder composite), 4 hard rot180 are
  one scene at different angles (rep/angle unstable) — per-fault rates directional not
  statistical. Raw data: server/eval_logs/cross_uni_{v0,gated}/ + cross_uni_ernie_{v0,gated}/.

- **DECISION — why ERNIE-4.5-VL for the China deployment (2026-07-05).** Final stack: intent
  classifier (text) = Qwen3-30B-A3B-instruct-2507 via DashScope (100%, 1.9s); VLM (verify +
  chat) = ERNIE-4.5-VL-424B via Qianfan. (Note Qwen3-30B text-classifier ≠ Qwen3-VL vision —
  the latter is a poor verifier; don't conflate.) ERNIE is chosen by ELIMINATION under two
  hard constraints, NOT because it is the most accurate: (1) China-deployable ⇒
  OpenRouter/Claude/GPT/Gemini all blocked, domestic only; (2) latency <10s (user requirement
  — >10s unacceptable) ⇒ excludes the more-accurate but slower models: Seed-2.0-lite (30s,
  strict pass 0.38), GLM-4.6V (80-124s), Kimi/Step/MiniMax (45-160s). The accurate models are
  all slow because they REASON; the fast models are fast because they don't (and are weak) —
  an accuracy-latency tradeoff intrinsic to how hard this task is. Among domestic-and-<10s
  only three survive: ERNIE (9s, strict verify pass 0.12, catch 0.50), Qwen3-VL-235B (6s,
  0.06), Qwen3-VL-30B (7s, 0.03); ERNIE is the best of these plus has the best chat (4.4
  neutral-judged, 100% Chinese, honest under the honesty stressors) on a single provider.
  Qwen3-VL rejected (yes-bias verifier — "all ok" on 18/32 faulted cases — plus 20%
  deterministic chat fabrication). HONEST CAVEATS recorded so this isn't misread as "ERNIE is
  a good verifier": it is NOT the most accurate (GPT-5.5 0.50 blocked, Seed 0.38 too slow);
  its strict verify is only 0.12 with a heavy over-flag rate (fp 0.69). Verify-by-VLM is
  MARGINAL for every model under this constraint (best deployable-fast 0.12, rot90 blind for
  all), so verify accuracy MUST NOT ride on ERNIE's perception. The over-flag root cause is
  the missing shared frame of reference (physical photo vs virtual render are different
  pose/scale, so the whole build looks displaced and ERNIE — which doesn't measure distances,
  only visually asserts "shifted" — flags correct partners too); a prompt threshold only
  trades precision for recall. The real fix stays architectural: pose-locked twin render +
  coordinate/geometry-driven missing/rotation checks (deterministic, millisecond, both fast
  AND accurate) — see the placement-verify-optimization note. So: use ERNIE for chat and as
  the constrained-best verifier, but move the accuracy-critical verify logic to geometry, and
  consider async (non-blocking) verify if a slower-but-accurate model is ever wanted.

- **Hypothesis test — simpler "present? / placed-correctly?" binary framing (2026-07-05).**
  Tested the user's hypothesis that dropping fault-class classification (no rot90/180/shift
  degrees) and asking only two yes/no questions per id (present? placed-correctly?) would
  raise verify accuracy. New prompt cross_binary.txt + a binary scorer (--binary) in
  cross_model_bench, run on ERNIE + GPT-5.5 (ceiling) + Seed, 16 cases, reps=2, vs each
  model's best fault-class prompt (v0). RESULT: the framing change did NOT help — it LOWERED
  the two best models and left Seed roughly flat: GPT-5.5 0.50→0.28 (catch 0.50→0.31, parses
  clean 0/32 so genuine misses — it now says placed_correctly=yes on rot180s it's unsure
  about, e.g. 811/h1_935), ERNIE 0.12→0.06 (catch 0.50→0.25, the all-yes collapse), Seed
  0.38→0.31 (fp dropped 0.38→0.22 but pass didn't gain). Binary DID keep false-positives
  low (GPT fp 0.06, ERNIE 0.69→0.19) but only by trading away recall — the same
  precision/recall seesaw the gated prompt showed. CONCLUSION: question framing is NOT the
  bottleneck; changing it only moves the operating point (over-flag ↔ under-flag), it adds no
  capability. The ceiling (GPT-5.5 v0 0.50) is unbeaten by any framing. This empirically
  confirms the pose/frame-of-reference is the real lever: because the physical photo and
  virtual render are different pose/scale, no prompt phrasing lets a model reliably judge
  "same place?" — the fix is pose-locked twin render + geometry, not a simpler prompt. (The
  binary framing does align well with a geometry-driven check, though: present?/placed-
  correctly? is exactly what a coordinate-occupancy test answers deterministically once pose
  is aligned.)

---

# Appendix — Early planning notes (archived, 2026-06-06)

Kept for historical context; superseded by Part I. Status notes added at archive time in
[brackets].

## Done (discussed at the 2026-06-06 meeting)

- **Research proposal:** title, research questions (RQs)
- **Challenge 1 — System design**: Query Intent Recognition (QA / command / buttons);
  assembly step check; textual → visual interactions (audio instructions, visual guidance,
  fly-in animations); state detection via ArUco-anchored coordinates + JSON VLM output;
  log/video recording. [All built — see Part I §4/§5/§8.]
- **Challenge 2 — User study design**: lack of standard measurement; questionnaire +
  interviews; task completion easy/hard; model; UX. [Resolved — validated-instrument
  battery + between-subjects design, Part I §8.]

## Next (planned before the following meeting)

- QIR rule-based → LLM agent [done: alias table + qwen3-30b classifier]
- Assembly step check [done: unified verify flow; accuracy caveats Part I §7]
- Literature review; experiment design (textual vs visual, easy vs hard, LLM-as-judge)
  [design finalized 2026-07-05; LLM-as-judge replaced by human GATM coding + VLM
  ground-truth labelling]
- Hard-task material: 3D LEGO bricks, file conversion [done: 77243 pipeline]

### Sample-size planning (original 2026-06-06 estimate)

| Effect of interest | Total participants needed | Per group |
| --- | --- | --- |
| Interaction effect (usually the most important) | 34 | 17 / group |
| Within-subject main effect | ~34 | 17 / group |
| Between-subject main effect | ~52 | 26 / group |

[Superseded by the 2026-07-05 between-subjects power analysis: N=72 ideal, N=36 fallback.]

## TODO (long-lead items as of 2026-06-06)

- **Object detection + auto-crop before VLM** [done differently: ArUco 4-marker crop,
  Part I §5; pure-CV plans A/C rejected on evidence]
- **Raw VLM response logging** [done: study logging archives exact bytes + raw replies]
- **Higher-resolution capture** [overtaken: metacam v197 clamps to 2160² — native ceiling]
- **RAG reference images** for per-step verification [never needed: text-only store;
  verification direction moved to geometry checks instead]

## Addendum — single-image (production-composition) rerun of the unified verify bench (2026-07-27)

Motivation: the thesis results section must anchor the DEPLOYED verify path, but the
2026-07-04 unified bench ran 14/16 scenarios as two_split — an input composition production
never used. Added `--mode {as-is,composite,two_split}` override to `cross_model_bench.py`
and reran ALL 10 models x 16 scenarios x {cross_v0, cross_gated} x 2 reps = 640 calls,
**every case forced composite (single image)**, same strict scoring. Zero API errors
(ERNIE solo at concurrency 2 as before). Raw: `server/eval_logs/cross_uni1img_{v0,gated}/`
+ `cross_uni1img_ernie_{v0,gated}/`, run log `eval_logs/uni1img_run.log`.

RESULTS (best prompt per model — pass/catch/fp, hard, missing, lat):
GPT-5.5 0.16/0.16/0.03 (hard 0, missing 0, 45s) > Qwen3-VL-30B 0.12/0.19/0.09 (hard 0.29,
missing 0.67, 4.6s) ≈ ERNIE-4.5-VL 0.12/0.12/0.19 gated (v0 variant = highest recall of ALL
models: catch 0.34, fp 0.69; 7.5s) > Seed-2.0-lite 0.09/0.22/0.38 (25s) ≈ Gemini-2.5-Pro
0.09/0.16/0.41 > Sonnet-4.6 0.06 > Qwen-235B/Mistral/Opus 0.03 > Llama-4 0.00.
rot90 still near-universal blind spot (only Gemini 0.50, GPT/Seed 0.25 non-zero).

TAKEAWAYS: (1) single-image compresses the field to 0–0.16 (two-image ceiling was 0.50) —
big-n confirmation of the 06-28 input-composition diagnosis; (2) the ERNIE pick SURVIVES
under the deployed composition (ties Qwen3-VL-30B on strict 0.12, wins on max-recall variant
+ chat quality; Qwen3-VL chat fabrication still disqualifying); (3) thesis 5.2/5.3 merged
into one section "装配验证与模型选型基准结果" — table tab:vlmbench now shows these
single-image numbers (deployed-path anchor), two-image 0.50/0.38 kept as one-sentence
ceiling comparison, 06-28 diagnostic condensed to an "输入构成诊断" preamble.
