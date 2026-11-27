# Model-selection tables (thesis, System chapter)

Data sources (all in-repo):
- ASR — `server/eval_logs/asr_results.md`, `asr_latency_cpu_vs_gpu.md` (harness `server/asr_bench.py`, seed=1234, official test splits, paired subsets)
- Classifier — `server/eval_logs/classify_eval_20260704_*.{txt,json}` (harness `server/classify_eval.py`, n=64 utterances incl. tricky/held-out)
- VLM — `server/eval_logs/cross_uni_*/summary.json` (harness `server/cross_model_bench.py`, 16 labelled images = 9 easy + 7 hard faults, 2 prompt variants × 2 reps, strict scoring)

---

## Table 1 — ASR (Whisper family vs Vosk)

Accuracy: GPU float16 beam=5 on Fluent Speech Commands (FSC) official test.
Latency: p50 per utterance, beam=1; CPU = int8 (production), GPU = float16 (RTX 3080).

| Model | FSC WER (%) | GSC kwHit (%) | CPU p50 (ms) | GPU p50 (ms) |
|---|---|---|---|---|
| medium.en | 2.08 | 88.3 | 5,991 | 299 |
| small.en | 2.54 | 88.6 | 2,215 | 195 |
| small (multilingual) | 2.90 | 87.4 | 2,258 | 194 |
| distil-medium.en | 3.46 | 89.7 | 4,989 | 220 |
| **base.en (deployed)** | **4.33** | **86.6** | **831** | 144 |
| distil-small.en | 5.55 | 87.1 | 2,032 | 162 |
| tiny.en | 6.06 | 85.7 | 454 | 127 |
| Vosk small-en | 9.53 | 80.4 | 842 | — |

Notes: (a) shipped configuration = base.en on CPU int8 (deployment machines have no
guaranteed GPU); (b) distilled variants are slower than their teachers on CPU
(encoder-bound; distillation only shrinks the decoder), so they are dominated in the
CPU setting; (c) on GPU every Whisper model runs under 300 ms, removing latency as a
constraint when a GPU is present.

---

## Table 2 — Intent classifier (text-only, 3-way command/verify/chat, n=64)

Production budget: max_tokens=40, temperature 0. Latency = model-call avg (p95) on
non-alias cases.

| Model | Accuracy | Latency avg (p95) | Disposition |
|---|---|---|---|
| **Qwen3-30B-A3B-instruct** | **100% (64/64), ×4 runs** | 1.9 s (3.1 s) | **selected** (via DashScope) |
| Claude Haiku 4.5 (baseline) | 98.4% (63/64), ×2 runs | — | not deployable in CN |
| Seed-1.6-flash | 98.4% (best of 3: 96.9–98.4%) | 1.6 s (1.8 s) | runner-up |
| DeepSeek-V4-flash | 98.4% ¹ | 1.8 s (3.0 s) | needs 512-token budget |
| GLM-4.7-flash | 96.9% | 6.8 s (12.0 s) | eliminated (latency) |
| Step-3.5-flash | 40.6% ¹ | 127 s | eliminated (reasoning truncation + latency) |

¹ Reasoning-style models exhaust the 40-token production budget mid-“thought” and
return empty/truncated output (DeepSeek 48–52% under 40 tokens; 98.4% after raising
to 512). Step-3.5-flash was not recoverable within acceptable latency.
The single error shared by all 98.4% models is the same utterance
(“go back to what you just said”, conversational *go back*).

---

## Table 3 — VLM for verification + chat (unified cross-model bench, strict scoring)

16 labelled fault images (shift / rot180 / rot90 / missing), two-image split prompt,
best prompt variant per model. pass = correct fault caught **and** no false report;
catch = fault caught regardless of over-reporting; fp = false-positive rate.

| Model | CN-deployable | pass | catch | fp | hard pass | missing pass | Latency (s) |
|---|---|---|---|---|---|---|---|
| GPT-5.5 | ✗ (blocked) | 0.50 | 0.50 | 0.03 | 0.79 | 0.83 | 37 |
| Seed-2.0-lite | ✓ | 0.38 | 0.41 | 0.22 | 0.71 | 1.00 | 30–35 |
| Mistral-Medium-3.1 | ✗ | 0.22 | 0.50 | 0.56 | 0.43 | 0.00 | 4.7 |
| Gemini 2.5 Pro | ✗ | 0.22 | 0.41 | 0.56 | 0.14 | 0.33 | 21 |
| **ERNIE-4.5-VL-424B** ² | **✓** | 0.12 | 0.50 | 0.69 | 0.00 | 0.00 | **9.1** |
| Claude Sonnet 4.6 | ✗ | 0.12 | 0.19 | 0.25 | 0.14 | 0.00 | 11 |
| Claude Opus 4.8 | ✗ | 0.12 | 0.22 | 0.25 | 0.14 | 0.17 | 6.3 |
| Qwen3-VL-235B | ✓ | 0.06 | 0.19 | 0.28 | 0.00 | 0.00 | 6.3 |
| Llama-4-Maverick | ✗ | 0.06 | 0.12 | 0.19 | 0.00 | 0.00 | 4–8 |
| Qwen3-VL-30B | ✓ | 0.03 | 0.12 | 0.09 | 0.00 | 0.00 | 6.6–7.1 |

² Selected model. Selection is elimination under two hard constraints — (1) reachable
from mainland China, (2) end-to-end latency < 10 s — not peak accuracy: GPT-5.5 fails
(1); Seed-2.0-lite fails (2). Among the remaining candidates ERNIE has the highest
recall (catch 0.50) and the best chat quality (4.4/5, neutral judge), at the cost of
heavy over-reporting (fp 0.69); over-reporting is tolerable in-app because a false
alarm only replays the placement animation. ERNIE numbers are from a clean
rate-limit-free rerun (`cross_uni_ernie_v0`).

Deployment caveat: the Qianfan commercial API does not serve the open-weights
424B model benchmarked here; the shipped endpoint is the distilled
`ernie-4.5-turbo-vl`, which performed markedly worse in a 9-case spot check
(1/9 product pass). Together with the ceiling above (best deployable pass 0.38,
best overall 0.50, rot90 near-universally missed), this motivates the system's
geometry-based verification fallback rather than reliance on VLM perception.
