# LEGO AR Assembly Study — Experiment Protocol (English)

**Version:** 2026-07-18 (compiled from design decisions finalized 2026-07-14 → 2026-07-18; S3 boundary moved 41–65 → 35–60 on 2026-07-18, see §3)
**Design:** single-model within-subject 2×2 — guidance condition (Set A / Set B) × structural complexity (continuous) — on LEGO 77243, with 60399 as practice.
**Supersedes:** the 3-arm between-subjects design described in `STUDY_PROTOCOL.md` (paper / vr_baseline / vr_treatment, 4×20-min blocks). The post-hoc coding SOP and data-handling rules in `STUDY_PROTOCOL.md` §4–§5 remain in force where referenced below.
**Status:** design frozen except the items in §13 (bell parameters await AR rehearsal; site/equipment and confirmatory-vs-exploratory positioning pending).

---

## 1. Design at a glance

| Element | Decision |
|---|---|
| Model | 77243 (hard car, 246 pieces, 76 app steps ↔ 106 official instruction steps). 60399 (easy car) used for practice only. |
| Design | Within-subject. Each participant builds four measured segments of 77243; condition alternates per segment. |
| Factor 1: Guidance | **Set A (treatment)** = animated guidance package ON; **Set B (baseline)** = animated guidance OFF. See §3. |
| Factor 2: Complexity | **Continuous covariate**, not a binary easy/hard label. Dual scoring: paper-pilot norms (primary, a-priori) + VR-baseline leave-one-out estimate (parallel). See §12. |
| Counterbalancing | Two sequences only: **ABBA** and **BAAB**, assigned 50/50 (block-of-2 randomization; stratify by LEGO experience, equal split within strata). |
| N | Target **36** (18 per sequence); floor 24. Even N required. |
| Embedded validity check | **S1 zero-contamination between-subjects check**: ABBA participants see pure A in S1, BAAB pure B. Pre-registered comparison of the S1-only between-groups effect vs. the full within-subject effect (addresses carryover critique). |
| Stuck handling | Frontier-clock protocol with in-headset bell, experimenter-side alarm, observation-gated takeover. See §8. |
| Primary objective DVs | Capped segment time (taken-over step charged 180 s, right-censored) **paired with** takeover count. |
| Practice | 60399 under `vr_practice` (forces Set B + kiosk lock + neutral "practice dialect"), with completion checklist incl. bell drill. |
| Briefing | **One** pre-recorded demo video for all participants; teaches operations only, never shows condition-specific outputs. |

Research questions:
- **RQ1** — Does the animated guidance package improve task performance and experience relative to the same system without animation?
- **RQ2** — Does the benefit of animated guidance grow with structural complexity? (condition × complexity interaction, complexity as a continuous score.)

---

## 2. Conditions

### 2.1 What both conditions share (the common base)
Both conditions run in the headset and include: textual step instructions, the static 3D model view, the piece-preview tray, automatic step highlight (2 s glow on entering a step), tray current-piece highlight, grab-to-inspect (model and tray pieces), tray hover scale (1.15×), Verify (aim → stable-head auto capture → VLM check) with **identical text feedback**, voice assistant ("lego" wake word) and chat, the bell + chat reminder, and an identical control panel (same buttons in both conditions — see §2.4).

### 2.2 The manipulated difference — the "animation demonstration" package
Set A (treatment) additionally has the **dynamic guidance package**, and this is the *only* difference:
- **¾ automatic view rotation**: on entering/leaving a step the model auto-rotates to the authored per-step presentation angle;
- **Fly-in demonstration**: new pieces appear at their start points, hover briefly, then fly into place (incl. submodel staging and slide animations);
- **Animated verify correction**: misplaced pieces animate back to the correct position;
- **Replay (Set A form)**: two-beat re-demonstration — pieces fly out synchronously, pause, then fly back in.

Set B (baseline) counterparts: model stays **board-aligned** and never auto-rotates (intentional design, not an omission); pieces appear in place with no animation; verify feedback = **red flash on the wrong pieces only**; Replay re-triggers the static highlight; tray pieces rest at a static ¾ pose (15°, −25°) instead of rotating.

### 2.3 Description discipline (methods chapter, questionnaires, figure captions)
- **Never describe Set B as "text-only".** Both conditions share text + rich static 3D; the only difference is the presence of the animation demonstration package. Approved wording: *"segments with animation demonstration vs. segments without animation."*
- Framing: Set B ≈ the contribution layer of the prior (Mikita) system — paper instructions turned into 3D + text, without exploiting VR/3D dynamics. Set A adds the dynamic guidance package on top. The contrast therefore answers "what does dynamic guidance add **on top of** 3D-ification" — baseline is a prior-work-equivalent condition, not a strawman.
- Reusable criterion for any future animation/effect: *does the motion convey incremental information about what a piece looks like / where it goes / how it is placed?* If yes → condition-gated (fly-in, correction, turntable). If no (interaction feedback / system state: hover, click sounds, panel animations, scrolling, voice waveform, "Thinking…") → **must be identical in both conditions**.

### 2.4 Panel parity (leak prevention, implemented 2026-07-16)
- One **Replay** button (name unchanged) exists and responds in *all* modes: practice → neutral re-appear; 77243+Set B → highlight re-trigger; 77243+Set A → two-beat animation. Button label/behavior never appears or disappears across segments.
- The manual Highlight button and the Reverse button are **retired for participants in both conditions** (automatic highlight and voice-triggered highlight remain, shared). The Reverse micro-gesture is a silent no-op under kiosk lock.
- Click sounds are identical across conditions.

### 2.5 Condition IDs (logging / monitor)
`vr_treatment` (= Set A), `vr_baseline` (= Set B), `vr_practice` (practice; auto-forces Set B). All `vr_*` sessions engage the kiosk lock; remote monitor commands are exempt.

---

## 3. Task structure: segments and infill

**FINAL segment boundaries** (official instruction step numbers; snapped to app top-level step = submodel boundaries — never cut mid-submodel):

| Block | Official steps | Pieces | Built by | Notes |
|---|---|---|---|---|
| **S1** | 1–20 | 51 | Participant | bag 1 |
| **S2** | 21–34 | 44 | Participant | continuous with S1 (no infill between) |
| **S3** | 35–60 | 50 | Participant | continuous with S2 (official 1–60 = one uninterrupted participant build); contains error origin 38 → #1 stuck hotspot 46–50; bag 2 |
| Infill | 61–87 | 50 | **Experimenter, out of sight** | ~10 min; absorbs hotspots 66–70 and 81–85 |
| **S4** | 88–106 | 49 | Participant | 88 = first step of nose submodel; contains hotspot 91–100; bag 3 |

Measured total: 194 pieces. Stuck hotspots inside measured segments are **signal, not a flaw** — the takeover protocol bounds their cost, and takeovers are a DV.

**S3 boundary change (2026-07-18, pre-data):** S3 was 41–65 with 35–40 as an experimenter infill. Paper pilots (2 of 6 participants) showed the 46–50 stuck hotspot is caused by a mis-assembly back at official step 38 — with 38 experimenter-built (always correct), the hotspot would rarely manifest and neither condition could show error prevention at its origin. S3 now starts at 35 so the error origin is participant-built and measured within the same segment/condition as its downstream cost; it ends at 60 to keep piece counts balanced (50 vs. old 49; official 61–65 = 12 pieces moved into the infill). Both new boundaries are clean app top-level cuts (official 35 = start of app 36; official 60 completes app 54) — the never-cut-mid-submodel rule holds.

**Official ↔ app step mapping** (server `official_step_map_77243.csv`; monitor and headset step counter display official numbers): segment starts official 1 / 21 / 35 / 88 → app steps 1 / 22 / 36 / 71. The monitor's "jump to segment start" lands on the nav-stop *before* the segment's first step, so the participant's first swipe triggers the segment-start presentation naturally.

**Complexity norm scores** (paper-pilot s/piece, normalized; a-priori primary scoring): **S1 = 0.00, S2 = 0.61, S3 = 0.87, S4 = 1.00** (from 10.5 / 13.6 / 14.9 / 15.5 s/piece; values per the 2026-07-27 erratum — the S4 anchor was corrected from 16.4 to 15.5 after discovering P1/P2's merged 86–106 phase time had been divided by the wrong piece count, and P3's S2 value is the capped 22.40. Near-pure linear rescale: LMM inference unaffected). S3 re-aggregated 2026-07-18 for the 35–60 boundary from the 21-bin norm table — archived as the source of truth in `docs/complexity_norms_21bin.md` (method validated by exact reproduction of the old 41–65 mean 14.1). The new S3 norm is cleaner than the old one (35–60 falls entirely inside paper phase 3, so P1/P2 enter without adjacent-phase approximation) and S2↔S3 separation improved from 0.11 to 0.26 (corrected-anchor scale).

**Parts presentation:** each segment's pool = **pure target pieces only** (44–51 pieces), pre-sorted per segment and laid out in front of the participant, who **picks pieces themselves**. No distractor pieces (decision 2026-07-15). Infill pieces stay in the experimenter's box out of the participant's reach. **Leftover pieces at segment end = a free missing/misplaced-piece detector** — photograph and count them. Limitation to state in methods: parts are pre-sorted per segment; the full-box search scenario is not covered.

One 77243 set + one 60399 set per station suffice (no pre-built bases, no parallel copies).

---

## 4. Participants

- Target N = 36 (floor 24), even N; 18 per sequence (ABBA / BAAB), block-of-2 randomized.
- **LEGO experience is the primary covariate** — record it (Form A) and stratify the sequence assignment on it.
- Inclusion: normal or corrected vision; language per frozen language policy (English fluency or validated-translation forms).
- Safety: verbal discomfort stop-rule — participants may pause or remove the headset at any time (stated in the instructions, §9).

---

## 5. Apparatus & pre-session setup

**Hardware / software per station**
- Quest 3 (hand tracking; participants use **hands only**, no controllers), ArUco baseplate, server PC on the same LAN.
- Server: `start_server.bat` / `.command` (auto-opens the monitor dashboard `http://localhost:8000/monitor` when healthy).
- APK: current study build (unified Replay + practice dialect + FrontierClock with session gating + official step counter). **Both the APK and the server must be the frozen study versions** — record APK hash + server SHA on the run sheet.
- Bell parameters: device defaults 90/135/165 s + 30 s confirm window (= 1:30 / 2:15 / 2:45). Override without rebuilding via `adb push frontier_clock.json` → app `persistentDataPath`. Effective values are logged in the `stuck/config` event.
- Monitor page: enable sound (browser requires one click), verify the frontier clock, official step display, remote Set/model/jump controls, session card, practice preset button, session timer + break countdown.

**Recording**
- Overhead camera (mandatory): must see participant's hands + piece tray contents + build area. Optional second camera: frontal half-body.
- At each segment start make a visible+audible sync mark (clap/slate) and note the video timecode against the segment's `session/start` timestamp on the run sheet.

**Materials**
- Segment piece trays pre-sorted (S1–S4) + practice 60399 pieces + infill boxes (experimenter side).
- Printed run sheet with the participant's sequence card (ABBA or BAAB), consent forms, questionnaire device (Forms A, B and E are online: SurveyMars EN / Wenjuanxing CN; the demand-debrief items live at the end of Form E).
- Pre-recorded demo video ready on the PC (single video, operations-only version).

---

## 6. Session run-sheet

Participant code `P##` used on every artifact (forms, video filenames, session start, photos). Consent↔identity mapping stored separately, encrypted, never in the repo.

| # | Phase | ~Time | Key points |
|---|---|---|---|
| 0 | Arrival, consent, start recordings | 5 min | Assign `P##` |
| 1 | Form A (demographics/covariates) + VRSQ-pre | 10 min | LEGO experience = primary covariate |
| 2 | **Demo video** (single, pre-recorded, operations only) | 5 min | Played on PC before donning headset; includes the real bell sound |
| 3 | **Practice** (60399, `vr_practice`) | 10 min | Completion checklist; neutral practice dialect |
| 4 | **Measured segments S1–S4** (Form B after each) | 50–70 min | Sequence ABBA or BAAB; breaks between segments (infill build during the S3→S4 break only) |
| 5 | Wrap-up: Form E + VRSQ-post + Form D interview + debrief | 15 min | Includes bell-purpose debrief |

Total ≈ 1.5–2 h.

### 6.1 Arrival (Phase 0–1)
1. Informed consent; **start both video recordings before any task**.
2. Form A: age, gender, LEGO build frequency, VR/AR experience, colour vision, language proficiency.
3. VRSQ-pre — administered as the final block of Form A (9 symptom items, 0–3; before any headset exposure).

### 6.2 Demo video (Phase 2)
- **One video for every participant, identical, played once** before the headset goes on.
- Content rule: the video teaches **operations** only (donning, hand tracking, swipe navigation, grab-to-inspect, tray/popup, step summary, Verify aim + stable-head capture, voice/chat, Replay button, what the bell means). It **never shows condition-specific outputs** — no fly-in, no red-flash/correction animation. Verify feedback is described neutrally: *"The result tells you whether the step is correct, and points out any piece you need to fix."* Replay narration: *"Tap to show the current step's guidance again."*
- Recording configuration for the video itself: 60399 + `vr_practice` (practice dialect), so the footage is frame-identical to what participants later see in practice.
- ⚠ Any narration implying a segment time limit must be removed — there is **no hard segment deadline**; the correct wording is *"if you stay on one step for a long time, the experimenter may help you complete that step."*

### 6.3 Practice (Phase 3)
1. Experimenter presses **"Practice preset"** on the monitor: queues Set B → model 60399 → starts a `vr_practice` session with `P##`. (Device also self-forces Set B when a `vr_practice` session attaches — double insurance. A red mismatch warning appears on the monitor if the device is on Set A or 77243 during a practice session.)
2. Read verbatim instruction ① (§9), then guide the participant through the **completion checklist** — all boxes required before the formal segments:
   - ☐ swipe to next/previous step
   - ☐ pinch-grab and rotate the model
   - ☐ Verify: aim + hold head steady + read the result
   - ☐ voice: say "lego" and ask the assistant something
   - ☐ heard one bell and can state what it means
3. Practice dialect (automatic on 60399): Replay = neutral re-appear (pieces vanish 0.45 s, reappear in place); verify errors also re-appear (no red flash, no correction animation). **Neither condition's real Replay/verify form is shown before S1** — symmetric for the S1 zero-contamination check.
4. Practice data is recorded through the same pipeline (condition `vr_practice`, segment `practice`); bells ring in practice by design (the drill); experimenter cancels any practice alarms on the monitor.

### 6.4 Measured segments (Phase 4) — repeat for S1…S4

**Before the segment (experimenter, monitor page):**
1. If coming from practice: press **Set X (per sequence card)** — the smart button switches to 77243 as needed (model switch resets to step 1 = S1 start). Between later segments: only the Set changes; **never resend the model command mid-study** (it would reset the participant's step).
2. Confirm/lay out the segment's piece tray in front of the participant; photograph the start state (`P##_S<k>_start.jpg`).
   **Error firewall before S2 and S3** (the segments that continue directly on the participant's own previous work): during the break, check the previous segment's end state against the instructions and silently correct any residual mis-assembly before the next segment starts (out of the participant's sight; log every correction on the run sheet). This keeps one segment's errors from contaminating the next condition's measurement — before S4 the infill build covers this check implicitly.
3. Start the session: participant `P##`, condition per sequence (`vr_treatment`/`vr_baseline`), segment `S<k>`. Session start auto-forces the correct Set; kiosk stays locked for the participant.
4. For S3/S4: use the step-control popup → **"Jump to segment start: S3/S4"** (lands one nav-stop before the segment's first step). With the 35–60 boundary the S3 jump normally lands exactly where S2 ended (app 35) — press it anyway to normalize the device position in case the participant browsed back during the break.

**Running the segment:**
5. Participant dons the headset; sync clap; read verbatim instruction ③ (identical every segment); press **Experiment start** marker on the monitor (the analysis window is [start, stop]; setup time excluded). The frontier clock runs only while a session is active.
6. Participant builds the whole segment. Condition-neutral help rules: Verify and the AI assistant are always available in both conditions; the experimenter does not coach content. Follow the stuck protocol (§8) exactly; log any intervention with a reason on the monitor (buttons leave an audit trail).
7. Segment ends when the participant completes the last step (or after takeovers per §8). Press **Experiment stop**, end the session.

**After the segment:**
8. Photograph the end state (multiple angles, `P##_S<k>_end_*.jpg`) + close-ups of any visible errors; photograph/count leftover pieces.
9. Participant removes the headset and fills **Form B** (per-segment battery; the B5/B6 AI-verify items are gated — see §10) and rests. Read instruction ④.
10. Meanwhile, **out of the participant's line of sight**, the experimenter performs the infill build (official 61–87, after S3 only) and/or the error-firewall check (step 2 above, after S1 and S2), then stages the next segment (steps 1–4 above). Participants do not watch the build area during breaks.

### 6.5 Wrap-up (Phase 5)
1. VRSQ-post — the opening block of Form E (fill immediately after the last build, before any other item).
2. **Form E** (continued): preference E1 ("segments with animation demonstration" / "segments without animation" / no preference) + Jian trust scale (gated on actual verify use, §10) + the demand-debrief items D1/D2 as the closing block (what was the study about / which way did you expect to work better).
3. Semi-structured **interview** (audio-record with consent).
4. **Debrief** incl. the bell's real purpose (instruction ⑤) and the mild procedural deception (the "routine reminder" framing).
5. Stop recordings; archive data (§11): `adb pull` the headset `StudyLogs/`, collect the server session directories, export photos/video.

---

## 7. Sequence cards

| Sequence | S1 | S2 | S3 | S4 |
|---|---|---|---|---|
| **ABBA** (18 participants) | Set A | Set B | Set B | Set A |
| **BAAB** (18 participants) | Set B | Set A | Set A | Set B |

Print the participant's card on the run sheet. The Set switch happens during the break via the monitor; participants are never told about the two sets — the neutral phrasing ("the system may present instructions in different ways on different steps; that is normal") covers all cross-segment differences.

---

## 8. Stuck / takeover protocol (frozen; parameters provisional)

**Timer object = the advancing frontier F** (the furthest confirmed step), not the currently viewed step. The F clock counts total wall time since F became the frontier; browsing back/forward, verify, and asking for help do **not** pause it. The clock resets only on **confirmed advance**: leaving F forward and not returning within a 30 s confirmation window (a fully-correct Verify confirms immediately).

Cascade (device-side timing, zero network dependence; provisional values set 2026-07-15):

| Time on frontier | What happens | Who perceives it |
|---|---|---|
| **1:30** | Single soft chime in the headset + a neutral chat notice ("Reminder: you can ask the AI assistant for help, or use Verify to check your progress."). Framed to the participant as a routine reminder (mild procedural masking, disclosed at debrief). | Participant |
| **2:15** | Alarm on the **experimenter's monitor only** (no second in-headset bell). Experimenter enters **continuous observation** — locate the anomalous step on the dashboard, compare against the physical build. Observation produces no conclusion by itself and never ends on its own. | Experimenter |
| **2:45** | Takeover becomes **eligible**. One-way valve: the experimenter may only *veto* (cancel a false alarm) or *extend* observation — never intervene earlier than this point. |  |

Takeover decision rules:
- If the participant has visibly passed the anomalous step and is building correctly → cancel (reason logged).
- "Correct but slow" on a single sub-step (e.g., pin alignment) → explicitly extend observation by 30 s (logged).
- Operational standstill or wrong direction, still not free after observation → **take over**: the experimenter completes that step; script: *"I'll complete this step for you — please continue from the next one."* Hard ceiling ≈ 3:00 + 30–60 s observation.
- Recording in progress (voice) = takeover forbidden (red badge on monitor) until it ends.

Data: bell/alarm/cancel/extend/assist events are logged on both device jsonl and server. **DV pair** (report together, never alone): ① capped segment time — each taken-over step charged 180 s, right-censored; ② takeover count. A parallel objective stuck-event count (frontier dwell ≥ 180 s) is reconstructed offline from the jsonl, independent of live judgment calls. Cancel/extend rates reported per condition.

**No segment-level time limit (decision 2026-07-17).** The step-level cascade above is the only in-task bound — a segment ends when its last step is completed. There is no hard segment deadline and no formal abort criterion; slow-but-progressing participants are valid data, and session-overrun risk is absorbed by scheduling buffer (book ≥ 2.5 h slots). Participants are never told about any time budget (see the §6.2 video rule).

**Parameter finalization:** after the full AR rehearsal pilot, recompute from jsonl: bell = P90 of normal sub-step frontier dwell; alarm = bell + 45 s; takeover = alarm + 30 s; uniform across segments. Values are configurable without rebuilding (`frontier_clock.json`).

---

## 9. Standardized verbatim instructions (read exactly; identical for every participant and condition)

Deliver in the participant's language using the frozen translation; the English originals:

**① Before practice (headset on, before formal segments):**
> "First you'll spend a few minutes getting familiar with the system. You'll operate it with **both hands** — there are no controllers. I'll walk you through page turning, grabbing and inspecting, Verify, and voice help, one at a time. **The system may present instructions in different ways on different steps — that's normal; just follow what you see.** Tell me any time something is unclear or awkward."

**② Main task briefing (once, before S1):**
> "We'll now begin. You will build a LEGO race car in **four segments**. After each segment I'll ask you to fill in a short questionnaire, then continue.
> Please keep two priorities in mind: **first, try not to make mistakes; second, then work as quickly as you can.** Please complete each segment fully — when unsure, look carefully before placing a piece.
> The pieces you need are laid out in front of you; **pick them up yourself.**
> At any time you can use **Verify** to check the current step, or **ask the AI assistant**. If you stay on one step for a while, you'll hear **a soft tone** — it's just a normal reminder; keep going at your own pace. If needed I may **help you finish a step**, and you would continue from the next one.
> If you feel dizzy or unwell at any point, tell me right away — you can **take off the headset at any time.**
> Ready? Let's start the first segment."

**③ Before each segment (identical, S1–S4):**
> "This is segment X. The pieces are in front of you — start whenever you're ready."

**④ Segment break (after each questionnaire hand-off):**
> "That segment is done — please fill in this questionnaire. Feel free to take the headset off while I prepare the next segment; I'll let you know when it's ready."

**⑤ Debrief note on the bell (at the closing interview):**
> "One thing to clarify: that soft tone you heard was also a signal for me to pay attention to your progress on that step — it never meant you did anything wrong. Thank you for your patience."

---

## 10. Measures & data streams

**Objective (automatic):**
- Unity local jsonl (`persistentDataPath/StudyLogs/study_*.jsonl`) = **source of truth**; server session directories are complementary (WS upload can drop). Pull both.
- Per-segment: capped segment time + takeover count (§8); per-piece / per-step times; navigation trail; verify calls (count, verdict, crop image per call); voice/chat events; FlyInStarted counts with `Kind` (= objective animation dose); bell/alarm/monitor-action audit trail; experiment start/stop markers.
- Video + photos: progress ground truth, GATM error coding, self-corrections, leftover-piece counts.

**Subjective (Forms A–E, online, EN = SurveyMars / CN = Wenjuanxing; TLX = 0–100 slider, step 5):**
- **Form A** (pre): demographics + covariates (LEGO experience primary) + VRSQ-pre as the final block.
- **Form B** (after every segment): SEQ, raw NASA-TLX, UEQ-S, per-segment trust probe; **B5/B6 (AI-verify items) gated**: a yes/no gate item ("did you use AI verification at least once in this segment?") with skip logic; B5/B6 optional. Final missingness is decided by the **objective verify log**, not self-report (0 calls in a segment → B5/B6 missing; rules frozen in `STUDY_PROTOCOL.md` §4.3; N/A ≠ low score; usage-conditional sample, exploratory CI-only).
- **Form E** (end): opens with VRSQ-post (first block after Participant ID), then preference E1 (with-animation / without-animation / no preference) + Jian trust (12; listwise-excluded if near-zero total verify use); closes with the demand-debrief open items D1/D2 (former Form D, merged 2026-07-17 — the separate Form D was deleted on both platforms).
- **VRSQ** pre/post (Virtual Reality Sickness Questionnaire, Kim et al. 2018): 9 symptom items rated 0–3, oculomotor + disorientation subscales, change score post − pre. Replaces the full 16-item SSQ (decision 2026-07-17); the verbal discomfort stop-rule in the instructions remains in force. Administered inside Form A (last block) and Form E (first block) on both platforms; anchors displayed as "0 - None / 1 - Slight / 2 - Moderate / 3 - Severe" (EN) and 无/轻微/中等/严重 (CN).

---

## 11. Post-session data handling

Per participant directory (adapted from `STUDY_PROTOCOL.md` §5):

```
P##/
  consent_link.enc                     # identity mapping, encrypted, never in repo
  forms/    (A, B×4 incl. practice-n/a, E incl. D1/D2, VRSQ pre/post exports)
  video/    cam_overhead.mp4  cam_face.mp4  sync_timecodes.csv
  photos/   P##_S*_start.jpg  P##_S*_end_*.jpg  leftover_*.jpg
  study_logs/   # server session dirs (practice + S1..S4)
  unity_logs/   # adb pull StudyLogs (source of truth)
  coding/   gatm_errors.csv  verify_groundtruth.csv   # filled post-hoc
```

Post-hoc coding (unchanged from `STUDY_PROTOCOL.md` §4): GATM error coding from video + end-state photos (Error_locate / Error_locate_pos / wrong_orientation / cumulative-vs-independent / self_corrected; two independent coders → consensus); VLM verify ground-truth labeling from archived verify crops (per-call TP/FP/TN/FN → per-condition verify accuracy / false-accept / false-reject).

---

## 12. Analysis outline (pre-register before data collection)

- **Model:** linear mixed model per DV; fixed effects = condition × complexity (continuous) + sequence + serial position; random intercept per participant; LEGO experience as covariate.
- **Complexity, dual scoring:** primary = paper-pilot norm scores (S1 0.00 / S2 0.53 / S3 0.74 / S4 1.00, a-priori; S3 re-aggregated 2026-07-18 for the 35–60 boundary, see `docs/complexity_norms_21bin.md`); parallel = VR-baseline **leave-one-out** difficulty estimate (each participant's segment difficulty estimated only from *other* participants' baseline segments — LOO is mandatory to break the mathematical coupling between difficulty and outcome). Concordant results = strong conclusion; VR-only significance = discuss "AR reshapes the difficulty structure".
- **RQ1** = condition main effect; **RQ2** = condition × complexity interaction (bin-level where possible).
- **Carryover robustness:** pre-registered S1-only between-groups estimate vs. full within estimate consistency check.
- Time DVs reported as the capped-time + takeover-count pair; optional survival analysis deferred (timestamps suffice to add later).
- B5/B6/Jian: exploratory, CI-only, usage-conditional (MNAR caveat).
- Known caveat to report: complexity norms increase monotonically with segment order (complexity ≈ position partially confounded in the norms); mitigations = learning effects run opposite, and the VR-LOO scoring need not inherit the monotonicity.

---

## 13. Pending decisions & pre-freeze checklist

**Pending decisions (owner):**
1. Actual study site(s) / number of stations — affects throughput only.
2. Positioning: strictly confirmatory vs. "controlled exploration with a carryover limitation" (the within-on-hard tension vs. the 2026-07-05 ruling is answered by the S1 check + single-site resource constraint, but the framing must be chosen and pre-registered).
3. Bell parameters: confirm 1:30 / 2:15 / 2:45 or replace with AR-rehearsal P90-derived values (§8).

**Pre-freeze checklist:**
- [x] **Re-aggregate the S3 complexity norm** for 35–60 — done 2026-07-18: S3 = 14.9 s/pc → 0.74; S2/S3 separation improved to 0.21; bin table archived in `docs/complexity_norms_21bin.md`.
- [ ] Re-sort the segment piece trays to the new boundaries (S3 tray gains official 35–40 = 13 pieces; infill box = official 61–87 = 50 pieces); check which physical LEGO bag the 35–40 pieces come from and update the bag notes in §3 if needed.
- [ ] Rebuild + install the study APK (unified Replay/practice dialect, reveal-hold, entry delay, FrontierClock session gating, official step counter) and restart the server (monitor layout, practice preset, official step maps); record APK hash + server SHA.
- [ ] On-device verification pass: Replay three forms (practice re-appear / B highlight / A two-beat), practice verify re-appear, panel parity across Set switches, practice preset, remote Set/jump, bell audibility + chat notice, session gating of the frontier clock, official step counter display.
- [ ] **Full AR rehearsal pilot** (complete protocol, one participant): re-estimate segment durations & session budget (the "shrink segments to 35–40 pieces" contingency stays on hold until then); derive final bell parameters from jsonl (P90 rule).
- [ ] Demo video: re-record/edit to the operations-only single-video spec (fix the "time limit" narration); embed the real bell sound.
- [ ] Publish the online forms (A, B, E per platform; Form D merged into E and deleted 2026-07-17), set required fields (ID + segment), verify slider "must move to count" settings; verify CN translations against cited validated versions. VRSQ: **done 2026-07-17** — built into Form A (final block, Q10) and Form E (first block after Participant ID, Q2) on both platforms; verify its required-field setting together with the rest before publishing.
- [ ] Freeze instructions wording (this document §9), sequence assignment table, and the §4.3 missing-data rules; pre-register the analysis plan (§12).
- [ ] Two full pilot walkthroughs of the data pipeline: adb-pull → server jsonl → merged LMM row per segment.
