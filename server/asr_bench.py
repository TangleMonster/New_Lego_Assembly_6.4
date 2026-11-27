#!/usr/bin/env python3
"""
ASR model benchmark for the Lego-AR voice-command pipeline.

Motivation
----------
The production speech path (server.py /transcribe) hard-codes faster-whisper
"small" (multilingual). That choice was never measured. This harness turns
"why this model" into a data-backed answer via a two-pass design that mirrors
the real deployment (ASR runs on the SERVER; the headset only uploads audio):

  * accuracy pass  — device=cuda, float16, beam_size=5, full test sets.
                     Measures transcription quality (WER/CER, word-accuracy).
  * latency  pass  — device=cpu, int8, beam_size=1  (== PRODUCTION config).
                     Measures per-utterance wall-time (P50/P95) + RTF on a
                     subsample. This is the deployment-valid latency.

Datasets (English-only; multilingual is out of scope — see DEV_LOG)
  * GSC — Google Speech Commands v0.02 OFFICIAL test set, 10 command words
          (up/down/left/right/on/off/stop/go/yes/no). Isolated-word accuracy.
  * FSC — Fluent Speech Commands OFFICIAL test split (~3,793 utt, speaker-
          independent). Phrase-level WER/CER (closest public proxy to our
          natural-language commands).

Models
  * faster-whisper English weights: tiny.en base.en small.en medium.en
    + distil-small.en distil-medium.en   (device/compute/beam configurable)
  * vosk-small-en (Kaldi) — cross-architecture baseline, CPU-only.

Design rigor: paired (same subset for every model), fixed seed, stratified
subsampling, official test splits only, incremental CSV logging (crash-safe).

Outputs  eval_logs/asr_bench_<ts>_<pass>/
  per_utt.csv     one row per (model, dataset, utterance)
  summary.json    per-(model,dataset) aggregate
  summary.txt     human-readable table

Usage
  cd server
  .venv/Scripts/python.exe asr_bench.py --pass pilot
  .venv/Scripts/python.exe asr_bench.py --pass accuracy
  .venv/Scripts/python.exe asr_bench.py --pass latency
"""
import argparse
import csv
import datetime
import gc
import json
import os
import re
import sys
import time
import wave

HERE = os.path.dirname(os.path.abspath(__file__))
DATA = os.path.join(HERE, "asr_data")
LOGS = os.path.join(HERE, "eval_logs")

DEFAULT_WHISPER = ["tiny.en", "base.en", "small.en",
                   "distil-small.en", "distil-medium.en", "medium.en"]
GSC_WORDS = ["up", "down", "left", "right", "on", "off", "stop", "go", "yes", "no"]
VOSK_DIR = os.path.join(DATA, "vosk-model-small-en-us-0.15")

# ─────────────────────────── CUDA dll bootstrap ───────────────────────────
def register_cuda_dlls():
    """faster-whisper's ctranslate2 needs cuBLAS/cuDNN, which the pip wheels
    (nvidia-cublas-cu12 / nvidia-cudnn-cu12) install under site-packages/nvidia
    but do NOT put on PATH. Register those bin dirs so the DLLs load on Windows."""
    if os.name != "nt":
        return
    try:
        import nvidia
        bins = []
        for base in list(getattr(nvidia, "__path__", [])):
            for sub in ("cublas", "cudnn", "cuda_runtime"):
                d = os.path.join(base, sub, "bin")
                if os.path.isdir(d):
                    bins.append(d)
                    os.add_dll_directory(d)
        # ctranslate2's native loader uses the standard Windows search order
        # (PATH), NOT add_dll_directory dirs — so PATH-prepend is what works.
        if bins:
            os.environ["PATH"] = os.pathsep.join(bins) + os.pathsep + os.environ.get("PATH", "")
    except Exception as e:
        print(f"  [cuda] dll register warning: {e}")


# ─────────────────────────── text normalization ───────────────────────────
_PUNCT = re.compile(r"[^a-z0-9 ]+")
_WS = re.compile(r"\s+")


def norm(t):
    """Lowercase, strip punctuation, collapse whitespace — applied to BOTH
    reference and hypothesis so WER/CER isn't inflated by casing/punctuation."""
    t = (t or "").lower().strip()
    t = _PUNCT.sub(" ", t)
    return _WS.sub(" ", t).strip()


# ─────────────────────────── audio helpers ───────────────────────────
def audio_seconds(path):
    try:
        with wave.open(path, "rb") as wf:
            return wf.getnframes() / float(wf.getframerate() or 16000)
    except Exception:
        return 0.0


# ─────────────────────────── dataset loaders ───────────────────────────
def _rng(seed):
    import random
    return random.Random(seed)


def _subsample(items, limit, seed):
    """Stratified, seeded subsample to `limit` items (0/None = keep all).
    Deterministic: same (items, limit, seed) -> identical subset across models."""
    if not limit or limit >= len(items):
        return items
    rng = _rng(seed)
    by = {}
    for it in items:
        by.setdefault(it["strat"], []).append(it)
    for v in by.values():
        rng.shuffle(v)
    strata = sorted(by.keys())
    out, i = [], 0
    # round-robin across strata until we hit `limit`
    while len(out) < limit:
        progressed = False
        for s in strata:
            if i < len(by[s]):
                out.append(by[s][i])
                progressed = True
                if len(out) >= limit:
                    break
        if not progressed:
            break
        i += 1
    return out


def load_gsc(limit=0, seed=1234):
    root = os.path.join(DATA, "gsc_test")
    items = []
    for w in GSC_WORDS:
        d = os.path.join(root, w)
        if not os.path.isdir(d):
            continue
        for fn in sorted(os.listdir(d)):
            if fn.endswith(".wav"):
                items.append({"uid": f"gsc/{w}/{fn}", "path": os.path.join(d, fn),
                              "ref": w, "strat": w, "ds": "gsc"})
    return _subsample(items, limit, seed)


def _find_fsc_root():
    """Locate the extracted FSC dir (the one containing data/test_data.csv)."""
    for base, dirs, files in os.walk(DATA):
        if os.path.basename(base) == "data" and "test_data.csv" in files:
            return os.path.dirname(base)
    return None


def load_fsc(limit=0, seed=1234, split="test"):
    root = _find_fsc_root()
    if not root:
        return []
    csvp = os.path.join(root, "data", f"{split}_data.csv")
    if not os.path.isfile(csvp):
        return []
    items = []
    with open(csvp, newline="", encoding="utf-8") as f:
        r = csv.DictReader(f)
        for row in r:
            # columns: <idx>,path,speakerId,transcription,action,object,location
            rel = row.get("path") or row.get("wav") or row.get("file")
            txt = row.get("transcription") or row.get("transcript") or ""
            if not rel or not txt.strip():
                continue
            intent = "|".join([row.get("action", ""), row.get("object", ""),
                               row.get("location", "")])
            p = os.path.join(root, rel.replace("/", os.sep))
            items.append({"uid": f"fsc/{os.path.basename(rel)}", "path": p,
                          "ref": txt, "strat": intent, "ds": "fsc",
                          "action": row.get("action", ""), "object": row.get("object", ""),
                          "location": row.get("location", "")})
    return _subsample(items, limit, seed)


# ─────────────────────────── model runners ───────────────────────────
def run_whisper(model_name, items, device, compute, beam, vad, on_row):
    from faster_whisper import WhisperModel
    t0 = time.perf_counter()
    model = WhisperModel(model_name, device=device, compute_type=compute)
    load_s = time.perf_counter() - t0
    for it in items:
        a = audio_seconds(it["path"])
        t0 = time.perf_counter()
        try:
            segs, _info = model.transcribe(
                it["path"], language="en", task="transcribe",
                beam_size=beam, vad_filter=vad)
            hyp = "".join(s.text for s in segs)
            err = ""
        except Exception as e:  # keep the sweep alive on a single bad clip
            hyp, err = "", f"{type(e).__name__}:{e}"
        dt = time.perf_counter() - t0
        on_row(model_name, device, compute, beam, it, hyp, dt, a, err)
    del model
    gc.collect()
    return load_s


def run_vosk(items, on_row):
    from vosk import Model, KaldiRecognizer
    if not os.path.isdir(VOSK_DIR):
        print(f"  [vosk] model dir missing ({VOSK_DIR}); skipping")
        return 0.0
    t0 = time.perf_counter()
    model = Model(VOSK_DIR)
    load_s = time.perf_counter() - t0
    for it in items:
        a = audio_seconds(it["path"])
        t0 = time.perf_counter()
        try:
            wf = wave.open(it["path"], "rb")
            rec = KaldiRecognizer(model, wf.getframerate())
            rec.SetWords(False)
            while True:
                data = wf.readframes(4000)
                if len(data) == 0:
                    break
                rec.AcceptWaveform(data)
            res = json.loads(rec.FinalResult())
            hyp, err = res.get("text", ""), ""
            wf.close()
        except Exception as e:
            hyp, err = "", f"{type(e).__name__}:{e}"
        dt = time.perf_counter() - t0
        on_row("vosk-small-en", "cpu", "kaldi", 0, it, hyp, dt, a, err)
    del model
    gc.collect()
    return load_s


# ─────────────────────────── metrics / aggregation ───────────────────────────
def aggregate(rows):
    """rows: list of dicts w/ model,ds,ref,hyp,infer_sec,audio_sec. Returns
    per-(model,ds) aggregate incl. corpus WER/CER, word-acc, latency stats."""
    import jiwer
    groups = {}
    for r in rows:
        groups.setdefault((r["model"], r["ds"]), []).append(r)
    out = []
    for (model, ds), rs in sorted(groups.items()):
        refs = [norm(r["ref"]) for r in rs]
        hyps = [norm(r["hyp"]) for r in rs]
        # jiwer needs non-empty refs; ours always are. Empty hyp = deletions (ok).
        try:
            wer = jiwer.wer(refs, hyps)
        except Exception:
            wer = float("nan")
        try:
            cer = jiwer.cer(refs, hyps)
        except Exception:
            cer = float("nan")
        exact = sum(1 for a, b in zip(refs, hyps) if a == b) / max(1, len(rs))
        # keyword-hit: all reference tokens present in the hypothesis (order-free).
        # For GSC single words this = "target word recognized" IGNORING Whisper's
        # short-clip hallucinated filler — the honest isolated-word recall metric,
        # decoupled from WER (which is meaningless when N_ref=1 and the model adds
        # extra words). For FSC it = "all command words captured".
        def _hit(ref, hyp):
            rt = set(ref.split())
            ht = set(hyp.split())
            return 1 if rt and rt <= ht else 0
        kw_hit = sum(_hit(a, b) for a, b in zip(refs, hyps)) / max(1, len(rs))
        lat = sorted(r["infer_sec"] for r in rs)
        n = len(lat)
        p50 = lat[int(0.50 * (n - 1))] if n else 0.0
        p95 = lat[int(0.95 * (n - 1))] if n else 0.0
        mean = sum(lat) / n if n else 0.0
        tot_audio = sum(r["audio_sec"] for r in rs)
        tot_infer = sum(r["infer_sec"] for r in rs)
        rtf = (tot_infer / tot_audio) if tot_audio else 0.0
        out.append({
            "model": model, "ds": ds, "n": n,
            "wer": round(wer, 4), "cer": round(cer, 4),
            "word_acc": round(exact, 4), "kw_hit": round(kw_hit, 4),
            "lat_p50_ms": round(p50 * 1000, 1), "lat_p95_ms": round(p95 * 1000, 1),
            "lat_mean_ms": round(mean * 1000, 1), "rtf": round(rtf, 4),
            "errors": sum(1 for r in rs if r.get("err")),
        })
    return out


# ─────────────────────────── run driver ───────────────────────────
def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--pass", dest="pass_", choices=["pilot", "accuracy", "latency"],
                    default="pilot")
    ap.add_argument("--device", default=None)
    ap.add_argument("--compute", default=None)
    ap.add_argument("--beam", type=int, default=None)
    ap.add_argument("--vad", type=int, default=0, help="1=vad_filter on (default off; clips pre-segmented)")
    ap.add_argument("--models", default=",".join(DEFAULT_WHISPER))
    ap.add_argument("--vosk", type=int, default=1, help="1=include vosk baseline")
    ap.add_argument("--datasets", default=None, help="comma list: gsc,fsc")
    ap.add_argument("--limit-gsc", type=int, default=None)
    ap.add_argument("--limit-fsc", type=int, default=None)
    ap.add_argument("--seed", type=int, default=1234)
    ap.add_argument("--out", default=None)
    args = ap.parse_args()

    # per-pass defaults
    if args.pass_ == "pilot":
        device = args.device or "cuda"
        compute = args.compute or "float16"
        beam = args.beam if args.beam is not None else 5
        datasets = (args.datasets or "gsc,fsc").split(",")
        lg = args.limit_gsc if args.limit_gsc is not None else 25
        lf = args.limit_fsc if args.limit_fsc is not None else 25
    elif args.pass_ == "accuracy":
        device = args.device or "cuda"
        compute = args.compute or "float16"
        beam = args.beam if args.beam is not None else 5
        datasets = (args.datasets or "gsc,fsc").split(",")
        lg = args.limit_gsc if args.limit_gsc is not None else 0   # all
        lf = args.limit_fsc if args.limit_fsc is not None else 0   # all
    else:  # latency  -> PRODUCTION config, phrase-length audio (fsc)
        device = args.device or "cpu"
        compute = args.compute or "int8"
        beam = args.beam if args.beam is not None else 1
        datasets = (args.datasets or "fsc").split(",")
        lg = args.limit_gsc if args.limit_gsc is not None else 300
        lf = args.limit_fsc if args.limit_fsc is not None else 300

    datasets = [d.strip() for d in datasets if d.strip()]
    whisper_models = [m.strip() for m in args.models.split(",") if m.strip()]

    if device == "cuda":
        register_cuda_dlls()

    ts = datetime.datetime.now().strftime("%Y%m%d_%H%M%S")
    outdir = args.out or os.path.join(LOGS, f"asr_bench_{ts}_{args.pass_}")
    os.makedirs(outdir, exist_ok=True)

    # load eval items once -> paired across all models
    items = []
    if "gsc" in datasets:
        g = load_gsc(lg, args.seed)
        items += g
        print(f"[data] GSC: {len(g)} utterances")
    if "fsc" in datasets:
        fitems = load_fsc(lf, args.seed)
        items += fitems
        print(f"[data] FSC: {len(fitems)} utterances")
    if not items:
        print("[data] no items loaded — check asr_data/ (GSC extracted? FSC downloaded/extracted?)")
        sys.exit(2)

    meta = {
        "pass": args.pass_, "device": device, "compute": compute, "beam": beam,
        "vad": bool(args.vad), "seed": args.seed, "datasets": datasets,
        "whisper_models": whisper_models, "vosk": bool(args.vosk),
        "n_gsc": sum(1 for i in items if i["ds"] == "gsc"),
        "n_fsc": sum(1 for i in items if i["ds"] == "fsc"),
        "timestamp": ts,
    }
    with open(os.path.join(outdir, "run_meta.json"), "w") as f:
        json.dump(meta, f, indent=2)
    print(f"[run] pass={args.pass_} device={device} compute={compute} beam={beam} "
          f"models={whisper_models}{'+vosk' if args.vosk else ''} out={outdir}")

    # incremental CSV (crash-safe)
    csv_path = os.path.join(outdir, "per_utt.csv")
    csv_f = open(csv_path, "w", newline="", encoding="utf-8")
    writer = csv.writer(csv_f)
    writer.writerow(["model", "device", "compute", "beam", "ds", "uid",
                     "ref", "hyp", "audio_sec", "infer_sec", "rtf", "err"])
    rows = []

    def on_row(model, dev, comp, bm, it, hyp, dt, a, err):
        rtf = (dt / a) if a else 0.0
        writer.writerow([model, dev, comp, bm, it["ds"], it["uid"], it["ref"],
                         hyp, round(a, 3), round(dt, 4), round(rtf, 3), err])
        csv_f.flush()
        rows.append({"model": model, "ds": it["ds"], "ref": it["ref"], "hyp": hyp,
                     "infer_sec": dt, "audio_sec": a, "err": err})

    # ---- whisper models ----
    for mn in whisper_models:
        print(f"[model] {mn} (device={device}, {compute}, beam={beam}) ...", flush=True)
        t0 = time.perf_counter()
        try:
            load_s = run_whisper(mn, items, device, compute, beam, bool(args.vad), on_row)
            print(f"  done in {time.perf_counter()-t0:.1f}s (load {load_s:.1f}s)")
        except Exception as e:
            print(f"  FAILED: {type(e).__name__}: {e}")

    # ---- vosk baseline (always CPU) ----
    if args.vosk:
        print("[model] vosk-small-en (cpu, kaldi) ...", flush=True)
        t0 = time.perf_counter()
        try:
            run_vosk(items, on_row)
            print(f"  done in {time.perf_counter()-t0:.1f}s")
        except Exception as e:
            print(f"  FAILED: {type(e).__name__}: {e}")

    csv_f.close()

    # ---- aggregate + summaries ----
    agg = aggregate(rows)
    with open(os.path.join(outdir, "summary.json"), "w") as f:
        json.dump({"meta": meta, "results": agg}, f, indent=2)

    lines = []
    lines.append(f"ASR benchmark — pass={args.pass_}  device={device} compute={compute} beam={beam}")
    lines.append(f"seed={args.seed}  GSC={meta['n_gsc']}  FSC={meta['n_fsc']}  ({ts})")
    lines.append("")
    lines.append("NOTE: GSC = isolated words -> read kwHit%/wordAcc% (WER/CER inflate on 1-word")
    lines.append("      clips when a model adds filler). FSC = phrases -> read WER%/CER%.")
    lines.append("")
    hdr = (f"{'model':<20} {'ds':<4} {'n':>5} {'WER%':>7} {'CER%':>7} "
           f"{'kwHit%':>7} {'wordAcc%':>9} {'p50ms':>8} {'p95ms':>8} {'RTF':>7} {'err':>4}")
    lines.append(hdr)
    lines.append("-" * len(hdr))
    for r in agg:
        lines.append(f"{r['model']:<20} {r['ds']:<4} {r['n']:>5} "
                     f"{r['wer']*100:>7.2f} {r['cer']*100:>7.2f} "
                     f"{r['kw_hit']*100:>7.2f} {r['word_acc']*100:>9.2f} "
                     f"{r['lat_p50_ms']:>8.1f} {r['lat_p95_ms']:>8.1f} {r['rtf']:>7.3f} {r['errors']:>4}")
    txt = "\n".join(lines)
    with open(os.path.join(outdir, "summary.txt"), "w", encoding="utf-8") as f:
        f.write(txt + "\n")
    print("\n" + txt)
    print(f"\n[done] wrote {outdir}")


if __name__ == "__main__":
    main()
