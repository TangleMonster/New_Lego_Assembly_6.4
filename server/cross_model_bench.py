"""
cross_model_bench.py — unified INTERNATIONAL-model verify bench over ALL labelled test
scenarios (easy car + hard car), 2026-07-04. COMPOSITE mode (one crop image showing the
virtual target + physical build together — production-realistic, no fragile top/bottom split),
gizmo-free prompt, relative virtual-vs-physical comparison (no absolute tail convention needed).

Covers every photo under verify_test_imgs/{easy,hard}/ (user-classified folders):
  EASY (9 photos): 136_step2 rot90 | 659_step3 rot90 | 720_step4 shift(id1) | 758_step5 shift(0,1)
                   | 811_step6 rot180(0,1) | 888_step16 shift(0,1) | 509/538_step7 shift(id0) | 615_step9 rot180
  HARD (7 photos): step5 id0 rot180 x4 (935/953/967/987) | step6 id0 MISSING x3 (031/050/055)

Fault classes scored: rot90 (deg in {90,270}) | rot180 (deg 180) | shift (flagged, not called a
rotation) | missing (in missing_pieces / verdict missing). Per case:
  catch = ALL target ids caught with the right fault CLASS
  fp    = any correctly-placed partner id false-flagged
  pass  = catch AND no fp

Usage (from server/, venv; OPENROUTER_API_KEY):
  .venv/Scripts/python.exe cross_model_bench.py --models openai/gpt-5.5 --sys verify_prompts/cross_v0.txt --reps 2 --out-ts t1
"""
import argparse, asyncio, base64, csv, json, os, time
from openai import AsyncOpenAI

import server

aclient = AsyncOpenAI(api_key=server.OPENROUTER_API_KEY,
                      base_url="https://openrouter.ai/api/v1")
CROPS  = r"D:/CHEN ZIANG/Study/VU/Final Thesis/Ziang Chen/verify_test_imgs/crops"
SPLITS = "_artifacts/splits"   # two_split mode: {ts}_virtual.jpg + {ts}_physical.jpg (full-res per model)
BINARY = False                 # set by --binary: use the present/placed_correctly scorer

# reasoning-style models need a big reply budget (2026-07-04 audit); default 1536
BUDGET = {"openai/gpt-5.5": 8192, "x-ai/grok-4.20": 8192, "x-ai/grok-4.3": 8192,
          "google/gemini-2.5-pro": 8192,  # thinking model — 1536 got eaten by reasoning → 130-char truncated content (2026-07-04 audit)
          "z-ai/glm-4.6v": 8192, "moonshotai/kimi-k2.6": 8192}

# name, car, step, crop timestamp, targets {id: fault_class}, partners [ids], mode
# mode: "two_split" (virtual + physical full-res, default) | "composite" (single crop — used for
# the 2 diagonal shots whose virtual/physical overlap in y and can't be cleanly split; they are
# lower-resolution and thus harder, but scored identically and fairly across all models).
CASES = [
    ("136_step2",  "easy", 2,  "1781534136", {0: "rot90"},              [1], "two_split"),
    ("659_step3",  "easy", 3,  "1781534659", {0: "rot90"},              [1], "two_split"),
    ("720_step4",  "easy", 4,  "1781534720", {1: "shift"},              [0], "two_split"),
    ("758_step5",  "easy", 5,  "1781534758", {0: "shift", 1: "shift"},  [],  "two_split"),
    ("811_step6",  "easy", 6,  "1781534811", {0: "rot180", 1: "rot180"}, [], "two_split"),
    ("888_step16", "easy", 16, "1781534888", {0: "shift", 1: "shift"},  [],  "two_split"),
    ("509_step7",  "easy", 7,  "1783140509", {0: "shift"},              [1], "two_split"),
    ("538_step7",  "easy", 7,  "1783140538", {0: "shift"},              [1], "two_split"),
    ("615_step9",  "easy", 9,  "1783140615", {0: "rot180"},             [1], "two_split"),
    ("h1_935",     "hard", 5,  "1783184935", {0: "rot180"},             [1, 2], "two_split"),
    ("h1_953",     "hard", 5,  "1783184953", {0: "rot180"},             [1, 2], "two_split"),
    ("h1_967",     "hard", 5,  "1783184967", {0: "rot180"},             [1, 2], "two_split"),
    ("h1_987",     "hard", 5,  "1783184987", {0: "rot180"},             [1, 2], "two_split"),
    ("h2_031",     "hard", 6,  "1783185031", {0: "missing"},            [1], "composite"),
    ("h2_050",     "hard", 6,  "1783185050", {0: "missing"},            [1], "composite"),
    ("h2_055",     "hard", 6,  "1783185055", {0: "missing"},            [1], "two_split"),
]


def b64(p):
    return base64.b64encode(open(p, "rb").read()).decode()


def build_payloads(force_mode=None):
    """Resolve coords + instructions per case SYNCHRONOUSLY (switching active LEGO model per car,
    grouped so no async race on server global state). Returns name -> {data_block, crop}.
    force_mode: None keeps each case's own mode; "composite"/"two_split" overrides all cases
    (composite = the production-realistic single-image path)."""
    out = {}
    for car in ("easy", "hard"):
        server.load_coordinates(None if car == "easy" else "car_hard")
        server.rag_module.set_active_model("car_easy" if car == "easy" else "car_hard")
        for name, c_car, step, ts, targets, partners, mode in CASES:
            if c_car != car:
                continue
            if force_mode:
                mode = force_mode
            pieces = server.get_step_coordinates(step)
            coords = "\n".join(
                f"id={p.get('id')} name={p.get('name')} coord=("
                f"{', '.join(f'{v:.4f}' for v in p.get('coord', []))})" for p in pieces) or "(none)"
            sd = server.rag_module.query_by_step(step)
            instr = sd.get("document", f"Step {step}.") if sd else f"Step {step}."
            img_desc = ("The single image shows the VIRTUAL TARGET (floating numeric IDs) and the "
                        "PHYSICAL BUILD (the real bricks) together."
                        if mode == "composite" else
                        "Image 1 = VIRTUAL TARGET (floating numeric IDs). Image 2 = PHYSICAL BUILD "
                        "(the real bricks).")
            data = (f"Current step: Step {step}.\nStep instructions:\n{instr}\n\n"
                    f"Piece coordinate list (id, name, correct center):\n{coords}\n\n"
                    f"{img_desc} Task: verify placement of the physical build.")
            out[name] = {"data": data, "mode": mode,
                         "virtual":  f"{SPLITS}/{ts}_virtual.jpg",
                         "physical": f"{SPLITS}/{ts}_physical.jpg",
                         "crop": os.path.join(CROPS, f"{ts}_metacam_crop.jpg")}
    return out


def _rot(parsed, pid):
    for w in (parsed.get("wrong_pieces") or []):
        if isinstance(w, dict) and w.get("piece_id") == pid:
            try:
                return int(round(float(w.get("rotation_error_deg", 0) or 0))) % 360
            except (TypeError, ValueError):
                return 0
    for c in (parsed.get("piece_checks") or []):
        if isinstance(c, dict) and c.get("id") == pid and c.get("verdict") in ("rotated", "shifted"):
            try:
                return int(round(float(c.get("rotation_error_deg", 0) or 0))) % 360
            except (TypeError, ValueError):
                return 0
    return None


def _missing(parsed, pid):
    for m in (parsed.get("missing_pieces") or []):
        digits = "".join(ch for ch in str(m) if ch.isdigit())
        if m == pid or digits == str(pid):
            return True
    for c in (parsed.get("piece_checks") or []):
        if isinstance(c, dict) and c.get("id") == pid and (c.get("verdict") or "").lower() == "missing":
            return True
    return False


def _flagged(parsed, pid):
    for w in (parsed.get("wrong_pieces") or []):
        if isinstance(w, dict) and w.get("piece_id") == pid:
            return True
    if _missing(parsed, pid):
        return True
    for c in (parsed.get("piece_checks") or []):
        if isinstance(c, dict) and c.get("id") == pid and (c.get("verdict") or "ok").lower() != "ok":
            return True
    return False


def _catch_one(parsed, pid, fault):
    if fault == "missing":
        return _missing(parsed, pid)
    r = _rot(parsed, pid)
    if fault == "rot180":
        return r == 180
    if fault == "rot90":
        return r in (90, 270)
    if fault == "shift":
        # class-based: flagged as a shift (present in wrong_pieces / verdict shifted) and NOT called a rotation
        for w in (parsed.get("wrong_pieces") or []):
            if isinstance(w, dict) and w.get("piece_id") == pid:
                return (r or 0) == 0
        for c in (parsed.get("piece_checks") or []):
            if isinstance(c, dict) and c.get("id") == pid and (c.get("verdict") or "").lower() == "shifted":
                return (r or 0) == 0
        return False
    return False


def score(targets, partners, parsed):
    catch = all(_catch_one(parsed, pid, f) for pid, f in targets.items())
    fps = [pid for pid in partners if _flagged(parsed, pid)]
    return {"catch": bool(catch), "fp": bool(fps), "false_ids": fps, "passed": bool(catch) and not fps}


def _is_no(v):
    return v in (False, 0, "no", "No", "NO", "false", "False", "n", "N")


def score_binary(targets, partners, parsed):
    """Binary-framing scorer: per id the model returns present + placed_correctly (yes/no).
    A piece is 'flagged wrong' if present=no OR placed_correctly=no. catch = ALL target ids
    flagged; fp = any correct partner flagged. Fault CLASS is intentionally ignored (the whole
    point of the simpler framing)."""
    pieces = {p.get("id"): p for p in (parsed.get("pieces") or []) if isinstance(p, dict)}
    def wrong(pid):
        p = pieces.get(pid)
        if p is None:
            return False  # unmentioned id → treated as ok (not flagged)
        return _is_no(p.get("present")) or _is_no(p.get("placed_correctly"))
    catch = all(wrong(pid) for pid in targets)
    fps = [pid for pid in partners if wrong(pid)]
    return {"catch": bool(catch), "fp": bool(fps), "false_ids": fps, "passed": bool(catch) and not fps}


async def run_one(sem, system, model, case, payload, rep):
    name, car, step, ts, targets, partners, mode = case
    async with sem:
        if payload["mode"] == "composite":
            content = [
                {"type": "image_url", "image_url": {"url": f"data:image/jpeg;base64,{b64(payload['crop'])}"}},
                {"type": "text", "text": payload["data"]},
            ]
        else:
            content = [
                {"type": "text", "text": "Image 1 (VIRTUAL TARGET):"},
                {"type": "image_url", "image_url": {"url": f"data:image/jpeg;base64,{b64(payload['virtual'])}"}},
                {"type": "text", "text": "Image 2 (PHYSICAL BUILD):"},
                {"type": "image_url", "image_url": {"url": f"data:image/jpeg;base64,{b64(payload['physical'])}"}},
                {"type": "text", "text": payload["data"]},
            ]
        msgs = [{"role": "system", "content": system}, {"role": "user", "content": content}]
        t0 = time.time(); raw, err = "", ""
        try:
            resp = await aclient.chat.completions.create(
                model=model, messages=msgs, max_tokens=BUDGET.get(model, 1536), temperature=0.0)
            m = resp.choices[0].message
            raw = (m.content or "").strip() or (getattr(m, "reasoning", None) or "").strip()
            if not raw:
                err = "EMPTY_CONTENT"
        except Exception as e:
            err = f"{type(e).__name__}: {str(e)[:150]}"
        dt = round(time.time() - t0, 1)
        parsed = server.parse_json_response(raw) if raw and not err else {}
        scorer = score_binary if BINARY else score
        sc = scorer(targets, partners, parsed) if raw and not err else {"catch": False, "fp": False, "false_ids": [], "passed": False}
        sc.update({"latency_s": dt, "error": err})
        return {"model": model, "case": name, "car": car, "fault": "|".join(sorted(set(targets.values()))),
                "rep": rep, "score": sc, "raw": raw}


async def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--models", required=True)
    ap.add_argument("--sys", required=True)
    ap.add_argument("--reps", type=int, default=2)
    ap.add_argument("--concurrency", type=int, default=6)
    ap.add_argument("--out-ts", default="manual")
    ap.add_argument("--binary", action="store_true", help="score the present/placed_correctly binary schema")
    ap.add_argument("--mode", choices=["as-is", "composite", "two_split"], default="as-is",
                    help="override every case's image mode (composite = production single-image path)")
    args = ap.parse_args()
    global BINARY
    BINARY = args.binary
    models = [m.strip() for m in args.models.split(",") if m.strip()]
    system = open(args.sys, encoding="utf-8").read()
    payloads = build_payloads(None if args.mode == "as-is" else args.mode)
    print(f"[cross] sys={args.sys} mode={args.mode} models={len(models)} cases={len(CASES)} reps={args.reps}")

    sem = asyncio.Semaphore(args.concurrency)
    jobs = [run_one(sem, system, m, c, payloads[c[0]], r)
            for m in models for c in CASES for r in range(args.reps)]
    rows = await asyncio.gather(*jobs)

    out_dir = os.path.join("eval_logs", f"cross_{args.out_ts}")
    os.makedirs(out_dir, exist_ok=True)
    with open(os.path.join(out_dir, "rows.json"), "w", encoding="utf-8") as f:
        json.dump(rows, f, ensure_ascii=False, indent=2)

    summary = {}
    for m in models:
        sub = [r for r in rows if r["model"] == m]
        def rate(pred, pool):
            ok = [r for r in pool if not r["score"]["error"]]
            return round(sum(pred(r) for r in ok) / max(1, len(ok)), 2)
        easy = [r for r in sub if r["car"] == "easy"]
        hard = [r for r in sub if r["car"] == "hard"]
        by_fault = {}
        for f in sorted(set(r["fault"] for r in sub)):
            fr = [r for r in sub if r["fault"] == f]
            by_fault[f] = {"pass": rate(lambda r: r["score"]["passed"], fr),
                           "catch": rate(lambda r: r["score"]["catch"], fr),
                           "fp": rate(lambda r: r["score"]["fp"], fr)}
        summary[m] = {
            "overall_pass": rate(lambda r: r["score"]["passed"], sub),
            "overall_catch": rate(lambda r: r["score"]["catch"], sub),
            "overall_fp": rate(lambda r: r["score"]["fp"], sub),
            "easy_pass": rate(lambda r: r["score"]["passed"], easy),
            "hard_pass": rate(lambda r: r["score"]["passed"], hard),
            "by_fault": by_fault,
            "avg_latency": round(sum(r["score"]["latency_s"] for r in sub) / max(1, len(sub)), 1),
            "errors": sum(bool(r["score"]["error"]) for r in sub),
        }
    with open(os.path.join(out_dir, "summary.json"), "w", encoding="utf-8") as f:
        json.dump(summary, f, ensure_ascii=False, indent=2)

    print(f"\n{'model':34} overall(pass/catch/fp)  easy  hard   lat  err")
    for m in sorted(summary, key=lambda x: -summary[x]["overall_pass"]):
        s = summary[m]
        print(f"{m:34} {s['overall_pass']*100:3.0f}/{s['overall_catch']*100:3.0f}/{s['overall_fp']*100:3.0f}    "
              f"{s['easy_pass']*100:3.0f}  {s['hard_pass']*100:3.0f}  {s['avg_latency']:5.0f} {s['errors']}")
    print(f"\nWrote {out_dir}/")


if __name__ == "__main__":
    asyncio.run(main())
