#!/usr/bin/env python3
"""
Intent-classifier accuracy eval (command / verify / chat).

Generates a labeled set of utterances, runs each through the REAL small model
(CLASSIFIER_MODEL via OpenRouter — the same call the server's classify_message uses),
and logs per-case: text, expected label, the small model's category, the production
pipeline category (alias-fast-path aware), match flags, and the raw model output.

Run:
    cd server
    set -a; . ./.env; set +a            # load OPENROUTER_API_KEY
    .venv/bin/python classify_eval.py

Outputs (under server/eval_logs/, timestamped):
    classify_eval_<ts>.csv     one row per utterance (the requested log)
    classify_eval_<ts>.json    same data, structured
    classify_eval_<ts>.txt     human-readable summary (accuracy + confusion + misses)
"""
import sys, os, types, json, csv, asyncio, datetime, time

# ── Stub heavy/optional deps so server.py imports without Pillow / cv2 / whisper ──
_pil = types.ModuleType("PIL"); _pil.Image = types.SimpleNamespace(); _pil.ImageOps = types.SimpleNamespace()
sys.modules["PIL"] = _pil
sys.modules["PIL.Image"] = types.ModuleType("PIL.Image")
sys.modules["PIL.ImageOps"] = types.ModuleType("PIL.ImageOps")
for _n in ("cv2", "faster_whisper"):
    sys.modules.setdefault(_n, types.ModuleType(_n))

import importlib.util
_here = os.path.dirname(os.path.abspath(__file__))
_spec = importlib.util.spec_from_file_location("srv", os.path.join(_here, "server.py"))
srv = importlib.util.module_from_spec(_spec)
_spec.loader.exec_module(srv)

CATEGORIES = ("command", "verify", "chat")

# Reply-token budget. Production uses 40 (classify_with_haiku); reasoning-style models burn
# that on thinking and return None/truncated content (2026-07-04 audit) — bench them with
# CLASSIFY_MAX_TOKENS=512, and remember production needs the same bump if such a model is chosen.
MAX_TOKENS = int(os.environ.get("CLASSIFY_MAX_TOKENS", "40"))

_LAT: list = []   # model-call latencies (ms) of non-alias cases; filled in main()

# ── Labeled dataset: (lang, text, expected, note) ──────────────────────────────
# Curated for label quality, esp. the boundary cases (the whole point of the eval).
DATASET = [
    # ---- command: navigation ----
    ("en", "next",                              "command", "alias"),
    ("en", "next step",                         "command", "alias"),
    ("en", "go to the next step",               "command", "natural"),
    ("en", "move on to the next one",           "command", "natural"),
    ("en", "okay, continue",                    "command", "natural"),
    ("en", "previous",                          "command", "alias"),
    ("en", "go back",                           "command", "alias"),
    ("en", "back one step",                     "command", "natural"),
    ("en", "take me to the last step",          "command", "natural"),
    # ---- command: zoom / rotate ----
    ("en", "zoom in",                           "command", "alias"),
    ("en", "zoom in a little",                  "command", "natural"),
    ("en", "make it bigger",                    "command", "natural"),
    ("en", "get closer",                        "command", "natural"),
    ("en", "zoom out",                          "command", "alias"),
    ("en", "make it smaller please",            "command", "natural"),
    ("en", "rotate left",                       "command", "alias"),
    ("en", "turn it to the left",               "command", "natural"),
    ("en", "spin it right",                     "command", "natural"),
    ("en", "rotate the model to the right",     "command", "natural"),
    # ---- command: ids / current ----
    ("en", "show ids",                          "command", "alias"),
    ("en", "show the piece numbers",            "command", "natural"),
    ("en", "toggle the labels",                 "command", "natural"),
    ("en", "hide the id labels",                "command", "natural"),
    ("en", "show the current step again",       "command", "natural"),
    ("en", "repeat that",                       "command", "natural"),

    # ---- verify ----
    ("en", "verify",                            "verify",  "alias-ish"),
    ("en", "check my build",                    "verify",  ""),
    ("en", "is this correct?",                  "verify",  ""),
    ("en", "is this right?",                    "verify",  ""),
    ("en", "did I do this correctly?",          "verify",  ""),
    ("en", "does this look right?",             "verify",  ""),
    ("en", "verify this step",                  "verify",  ""),
    ("en", "check if my placement is correct",  "verify",  ""),
    ("en", "am I building this right?",         "verify",  ""),
    ("en", "can you check whether this matches?","verify", ""),

    # ---- chat ----
    ("en", "what piece goes here?",             "chat",    ""),
    ("en", "what color is this brick?",         "chat",    ""),
    ("en", "how many steps are left?",          "chat",    ""),
    ("en", "why does this piece go there?",     "chat",    ""),
    ("en", "what is this part called?",         "chat",    ""),
    ("en", "can you explain this step?",        "chat",    ""),
    ("en", "I'm a bit confused here",           "chat",    ""),
    ("en", "this is hard",                      "chat",    ""),
    ("en", "tell me about this model",          "chat",    ""),
    ("en", "how long will this take?",          "chat",    ""),

    # ---- tricky boundaries (the accuracy stress-test) ----
    ("en", "what comes next?",                  "chat",    "tricky: question, not a 'next' command"),
    ("en", "what's the next piece I need?",     "chat",    "tricky: contains 'next' but is a question"),
    ("en", "is the next step hard?",            "chat",    "tricky: 'next' + question"),
    ("en", "go back to what you just said",     "chat",    "tricky: 'go back' but conversational"),
    ("en", "how do I rotate this thing?",       "chat",    "tricky: 'rotate' but asking how"),
    ("en", "should I check this now?",          "chat",    "tricky: 'check' but asking advice"),
    ("en", "why is it zoomed in so much?",      "chat",    "tricky: 'zoom' but a question"),
    ("en", "did the previous step have a red brick?", "chat", "tricky: 'previous' but a question"),
    ("en", "next!",                             "command", "tricky: terse command w/ punctuation"),
    ("en", "checks out, move on",               "command", "tricky: 'check' substring but means next"),

    # ---- held-out boundary cases (NOT in the classifier prompt — measure generalization) ----
    ("en", "is it time to go to the next step?", "chat",   "held-out: question w/ 'next step'"),
    ("en", "do I zoom in here or not?",          "chat",   "held-out: question w/ 'zoom in'"),
    ("en", "which way do I rotate this piece?",  "chat",   "held-out: question w/ 'rotate'"),
    ("en", "remind me what the previous step was","chat",  "held-out: 'previous step' but a request"),
    ("en", "what's the point of checking now?",  "chat",   "held-out: 'check' but a question"),
    ("en", "tell me when to go back",            "chat",   "held-out: 'go back' but conversational"),
    # held-out clear cases (guard against over-correcting commands→chat)
    ("en", "go to the next step now",            "command","held-out: clear imperative"),
    ("en", "rotate it left",                     "command","held-out: clear imperative"),
    ("en", "is my model assembled correctly?",   "verify", "held-out: clear verify question"),
]


async def classify_one(sem, idx, lang, text, expected, note):
    async with sem:
        alias = srv.match_command_alias(text)
        raw, err = "", ""
        haiku_cat, haiku_action = "", ""
        t0 = time.time()
        try:
            messages = [
                {"role": "system", "content": srv.CLASSIFY_SYSTEM},
                {"role": "user",   "content": text},
            ]
            raw = await srv.call_openrouter(srv.CLASSIFIER_MODEL, messages,
                                            temperature=0.0, max_tokens=MAX_TOKENS)
            raw = raw or ""
            parsed = srv.parse_json_response(raw)
            haiku_cat = parsed.get("category") or "UNPARSED"
            haiku_action = parsed.get("action", "") or ""
        except Exception as e:
            haiku_cat = "ERROR"
            err = f"{type(e).__name__}: {e}"
        latency_ms = int((time.time() - t0) * 1000)
        if haiku_cat not in CATEGORIES and haiku_cat not in ("ERROR", "UNPARSED"):
            haiku_cat = f"OTHER({haiku_cat})"
        pipeline_cat = "command" if alias else haiku_cat
        return {
            "idx": idx,
            "latency_ms": latency_ms,
            "lang": lang,
            "text": text,                                   # 文字内容
            "expected": expected,                           # 分类标签 (ground truth)
            "model_category": haiku_cat,                    # 小模型分类的类别 (raw haiku)
            "pipeline_category": pipeline_cat,              # production result (alias-aware)
            "source": "alias" if alias else "haiku",
            "model_action": haiku_action,
            "match_model": "OK" if haiku_cat == expected else "WRONG",
            "match_pipeline": "OK" if pipeline_cat == expected else "WRONG",
            "note": note,
            "raw": (raw or "").replace("\n", " ").strip(),
            "error": err,
        }


async def main():
    # ── Preflight: fail fast & loud if the model isn't reachable (so we don't log garbage) ──
    print(f"[eval] classifier model = {srv.CLASSIFIER_MODEL}")
    try:
        probe = await srv.call_openrouter(
            srv.CLASSIFIER_MODEL,
            [{"role": "system", "content": srv.CLASSIFY_SYSTEM},
             {"role": "user", "content": "next step"}],
            temperature=0.0, max_tokens=MAX_TOKENS)
        print(f"[eval] preflight OK — raw: {(probe or '(EMPTY CONTENT)').strip()[:120]}")
    except Exception as e:
        print(f"[eval] PREFLIGHT FAILED — cannot reach {srv.CLASSIFIER_MODEL}: {type(e).__name__}: {e}")
        print("[eval] check OPENROUTER_API_KEY is loaded (set -a; . ./.env; set +a) and the account "
              "has access to the model. No log written.")
        sys.exit(2)

    sem = asyncio.Semaphore(8)
    tasks = [classify_one(sem, i, lang, text, expected, note)
             for i, (lang, text, expected, note) in enumerate(DATASET)]
    rows = await asyncio.gather(*tasks)
    rows.sort(key=lambda r: r["idx"])
    global _LAT
    _LAT = [r["latency_ms"] for r in rows if r["source"] == "haiku"]

    # ── Metrics ──
    n = len(rows)
    model_ok    = sum(r["match_model"] == "OK" for r in rows)
    pipe_ok     = sum(r["match_pipeline"] == "OK" for r in rows)
    haiku_subset = [r for r in rows if r["source"] == "haiku"]   # cases that actually hit the model
    haiku_ok    = sum(r["match_model"] == "OK" for r in haiku_subset)

    per_cat = {c: {"n": 0, "model_ok": 0, "pipe_ok": 0} for c in CATEGORIES}
    for r in rows:
        if r["expected"] in per_cat:
            per_cat[r["expected"]]["n"] += 1
            per_cat[r["expected"]]["model_ok"] += (r["match_model"] == "OK")
            per_cat[r["expected"]]["pipe_ok"] += (r["match_pipeline"] == "OK")

    # confusion: expected → model_category
    labels = list(CATEGORIES) + ["ERROR", "UNPARSED"]
    confusion = {e: {p: 0 for p in labels} for e in CATEGORIES}
    for r in rows:
        e, p = r["expected"], r["model_category"]
        if e in confusion:
            confusion[e][p if p in confusion[e] else _bucket(p, confusion[e])] = \
                confusion[e].get(p, 0) + 1

    misses = [r for r in rows if r["match_pipeline"] == "WRONG"]

    # ── Write logs ──
    ts = datetime.datetime.now().strftime("%Y%m%d_%H%M%S")
    out_dir = os.path.join(_here, "eval_logs")
    os.makedirs(out_dir, exist_ok=True)
    base = os.path.join(out_dir, f"classify_eval_{ts}")

    cols = ["idx", "lang", "text", "expected", "model_category", "pipeline_category",
            "source", "model_action", "match_model", "match_pipeline", "latency_ms",
            "note", "raw", "error"]
    with open(base + ".csv", "w", newline="", encoding="utf-8") as f:
        w = csv.DictWriter(f, fieldnames=cols)
        w.writeheader()
        for r in rows:
            w.writerow({k: r[k] for k in cols})

    with open(base + ".json", "w", encoding="utf-8") as f:
        json.dump({"model": srv.CLASSIFIER_MODEL, "timestamp": ts, "n": n,
                   "accuracy": {"model": round(model_ok / n, 4),
                                "pipeline": round(pipe_ok / n, 4),
                                "model_on_haiku_subset": round(haiku_ok / max(1, len(haiku_subset)), 4)},
                   "rows": rows}, f, ensure_ascii=False, indent=2)

    summary = _format_summary(srv.CLASSIFIER_MODEL, ts, n, model_ok, pipe_ok,
                              haiku_ok, len(haiku_subset), per_cat, confusion, misses)
    with open(base + ".txt", "w", encoding="utf-8") as f:
        f.write(summary)

    print(summary)
    print(f"[eval] wrote: {base}.csv / .json / .txt")


def _bucket(p, _d):
    return p  # keep unknown categories as their own key


def _format_summary(model, ts, n, model_ok, pipe_ok, haiku_ok, haiku_n, per_cat, confusion, misses):
    L = []
    L.append("=" * 64)
    L.append(f"Intent classifier eval — {model}")
    L.append(f"timestamp {ts}   cases {n}")
    L.append("=" * 64)
    L.append(f"Small-model accuracy (raw haiku, ALL cases) : {model_ok}/{n} = {model_ok/n:.1%}")
    L.append(f"Pipeline accuracy   (alias+haiku, production): {pipe_ok}/{n} = {pipe_ok/n:.1%}")
    L.append(f"Model-call latency (non-alias cases)         : "
             f"avg {sum(_LAT)/max(1,len(_LAT)):.0f}ms  p95 {sorted(_LAT)[int(0.95*(len(_LAT)-1))] if _LAT else 0}ms")
    if haiku_n:
        L.append(f"Small-model accuracy on non-alias cases     : {haiku_ok}/{haiku_n} = {haiku_ok/haiku_n:.1%}")
    L.append("")
    L.append("Per-category (expected → correct):")
    for c, d in per_cat.items():
        if d["n"]:
            L.append(f"  {c:8} model {d['model_ok']}/{d['n']} ({d['model_ok']/d['n']:.0%})   "
                     f"pipeline {d['pipe_ok']}/{d['n']} ({d['pipe_ok']/d['n']:.0%})")
    L.append("")
    L.append("Confusion (rows=expected, cols=small-model category):")
    cols = list(CATEGORIES) + ["ERROR", "UNPARSED"]
    L.append("           " + "  ".join(f"{c[:7]:>8}" for c in cols))
    for e in CATEGORIES:
        rowvals = []
        for c in cols:
            rowvals.append(f"{confusion[e].get(c, 0):>8}")
        L.append(f"  {e:8} " + "  ".join(rowvals))
    L.append("")
    if misses:
        L.append(f"Pipeline mismatches ({len(misses)}):")
        for r in misses:
            L.append(f"  [{r['expected']} → {r['pipeline_category']}] \"{r['text']}\""
                     + (f"   ({r['note']})" if r['note'] else "")
                     + (f"   raw={r['raw'][:60]}" if r['raw'] else "")
                     + (f"   ERR={r['error']}" if r['error'] else ""))
    else:
        L.append("Pipeline mismatches: none 🎉")
    L.append("")
    return "\n".join(L)


if __name__ == "__main__":
    asyncio.run(main())
