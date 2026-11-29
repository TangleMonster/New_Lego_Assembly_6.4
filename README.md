# Immersive LEGO Co-Builder

**Mixed-reality LEGO assembly guidance on Meta Quest 3, with vision–language-model (VLM) build verification.**

Code for my BSc Artificial Intelligence thesis at Vrije Universiteit Amsterdam (2026, grade 8.5):
*Immersive LEGO Co-Builder: A User Study of Animated Guidance and Vision–Language Models in Mixed Reality* — Ziang Chen, supervised by Dr. Jiahuan Pei.

The thesis asks two questions:
1. Does **animated demonstration alone** speed up assembly when the medium (MR) is held constant?
2. Can current **VLMs reliably verify physical assembly states** from a photo of the build?

## Demo

[![Demo video: Immersive LEGO Co-Builder on Meta Quest 3](https://img.youtube.com/vi/M31ASue3g6Q/hqdefault.jpg)](https://youtu.be/M31ASue3g6Q)

*Click the image to watch the demo on YouTube.*

---

## Results at a glance

| | Result |
|---|---|
| **User study** (within-subjects, N = 24, counterbalanced, LEGO 77243) | Animated guidance cut assembly time from 20.0 to 17.1 s per piece (d<sub>z</sub> = −0.73; mixed-model p < .001) and reference-model grabs from 19.7 to 9.5 per segment (Holm-corrected). NASA-TLX workload fell modestly (24.2 → 19.6, p = .049). No reliable interaction with task complexity. 20 of 24 participants preferred animation. |
| **VLM verification benchmark** (10 VLMs, 16 labelled error images: displaced, rotated 180°/90°, missing piece) | Best strict pass rate (error found, no correct piece flagged) was **0.16** (GPT-5.5). For each error type, 5–6 of the 10 models detected nothing. Current VLMs cannot reliably judge presence, placement or orientation of pieces. |
| **Deployed model** | ERNIE-4.5-VL: of the three models reachable on site within 10 s, it tied for the best strict pass rate (0.12) and fabricated least in a Q&A test (5% vs 20%). |

Full method and analysis: see the thesis.

---

## What the system does

- **Registration:** four ArUco markers printed on an A4 board register the virtual model to the physical build (PnP corner fusion).
- **Step guidance:** hierarchical step / sub-step navigation over the official building steps, with per-piece fly-in animation, outlines and a piece-preview tray.
- **Verification on request:** the headset captures a passthrough frame; the server localises and crops the build (OpenCV homography), compares it with the virtual target in the same frame, and gates the VLM verdict by confidence before showing in-scene corrective feedback.
- **Hands-free voice:** wake-word voice commands and questions (Whisper ASR on the server), routed by a lightweight intent classifier (command / verify / chat).
- **Study infrastructure:** kiosk study mode, structured logging, live session monitoring and one-click deployment scripts.

Two models are supported: **60399** (easy car, used for practice) and **77243** (hard car, used in the study).

---

## Relation to the earlier prototype

This project rebuilds an earlier VU prototype (M. Yurchyk, *Immersive LEGO Co-Builder*, BSc thesis, 2025). Following Table 4 of my thesis:

| | |
|---|---|
| **Inherited** | Quest 3 + Unity + FastAPI + cloud-VLM route; passthrough capture; Whisper transcription; chat-based Q&A; structured VLM verdicts; retrieval-based step instructions; 60399 model assets |
| **Refactored** | Monolithic client → **six-layer architecture** (message bus + pure-logic core, **33 unit tests**); ChromaDB retrieval → plain JSON; intent classification moved from VLM prompts to a dedicated lightweight model; verification rebuilt as *capture → localisation & cropping → virtual–real same-frame comparison + confidence gating* |
| **Added (system)** | 77243 model; ArUco board registration; server-side localisation and cropping; fly-in animation and three-quarter presentation; piece-preview tray; sub-step navigation; dual-model switching; wake-word voice; in-scene corrective feedback; kiosk study mode |
| **Added (experiment)** | Within-subjects design contrasting animated vs static presentation; standardised questionnaires; logging / monitoring / deployment infrastructure; ASR, intent-classifier and VLM model-selection benchmarks |

---

## Repository layout

```
unity/            Quest 3 client (Unity 6000.4.3f1, URP, Meta XR)
  Assets/Scripts/App/       six-layer architecture:
    Core/                   pure-logic domain, config, messaging, ports (no Unity dependencies)
    Application/            navigation, verification, action dispatch modules
    Infrastructure/         gateways to the server and VLM backend, local instruction store, run logging
    Presentation/           views and UI
    Composition/            CompositionRoot (wiring), model catalogue
    Study/                  study logging and telemetry
  Assets/Scripts/Tests/EditMode/CoreLogicTests.cs   33 edit-mode unit tests
server/           Python FastAPI server: VLM verification, Q&A, intent classification,
                  Whisper ASR, cropping (cropper.py), study logging, benchmark harnesses
lego_tool/        Converter: BrickLink Studio .dae + .io → Unity-ready .glb with
                  Studio steps preserved (see lego_tool/README.md)
data/step_tables/ Authored step tables for 60399 and 77243
tools/            One-off authoring scripts for the step tables (see tools/README.md)
install_tools/    Launch / deploy / log-collection scripts for study sessions (Windows + macOS)
docs/             User manual (EN/ZH), session run-sheet, figures, model-selection tables
EXPERIMENT_PROTOCOL_EN.md   Final study protocol (within-subjects design)
STUDY_PROTOCOL.md           Earlier protocol (Chinese); superseded except the coding SOP
DEV_LOG.md                  As-built system summary + dated development log
_archive/         Old fixtures and notes, not used at runtime (see _archive/README.md)
```

---

## Getting started

### Requirements
- Meta Quest 3 (developer mode) and a PC/Mac on the same network
- Unity **6000.4.3f1** with Android build support
- Python 3.12
- API key(s) for the VLM / classifier providers you want to use (see `server/.env.example`)

### Server
```bash
cd server
python -m venv .venv && source .venv/bin/activate   # Windows: .venv\Scripts\activate
pip install -r requirements.txt
cp .env.example .env        # then fill in your API keys
python server.py            # FastAPI on :8000, UDP discovery on :8001
```
`install_tools/start_server.{bat,command}` does the same with a self-contained Python environment, and also handles adb and firewall setup for study machines.

### Client
Open `unity/` in Unity 6000.4.3f1, switch the platform to Android, and build to the headset. The client finds the server automatically through a LAN broadcast, so no IP needs to be hard-coded. The user manual (`docs/USER_MANUAL_en.md`) walks through start-up, positioning the model and building step by step.

---

## Reproducing the model-selection benchmarks

| Benchmark | Harness | Results in repo |
|---|---|---|
| ASR: 7 Whisper-family models + Vosk (WER and CPU/GPU latency) | `server/asr_bench.py` | `server/eval_logs/asr_results.md`, `asr_latency_cpu_vs_gpu.md` |
| Intent classifier (64 utterances) | `server/classify_eval.py` | `server/eval_logs/classify_eval_*` |
| VLM verification (10 models, 16 labelled images) | `server/cross_model_bench.py` | Summary tables in `docs/figures/model_selection_tables.md` and the thesis |

---

## Third-party components

The client uses Meta XR SDK, OpenCV for Unity, Highlight Plus and an open-source Quest ArUco tracker; the server uses FastAPI, faster-whisper and OpenCV. These keep their own licences.

LEGO® is a trademark of the LEGO Group, which does not sponsor, authorise or endorse this project.

---

## Citation

```bibtex
@thesis{chen2026cobuilder,
  author = {Chen, Ziang},
  title  = {Immersive {LEGO} Co-Builder: A User Study of Animated Guidance and Vision--Language Models in Mixed Reality},
  school = {Vrije Universiteit Amsterdam},
  type   = {Bachelor's thesis},
  year   = {2026}
}
```
