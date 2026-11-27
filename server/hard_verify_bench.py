"""
hard_verify_bench.py — placement-verify bench for the HARD car (77243) on the 2026-07-04
user-labelled cases, with the GIZMO/orientation-frame REMOVED from the prompt (user request:
don't judge the gizmo). Two-image (virtual-top / physical-bottom split) path, no-gizmo prompt
(verify_prompts/hard_nogizmo_2img.txt), tail-on-the-right convention.

Cases (user-confirmed ground truth; hard car, virtual model on top / physical below, tail=right):
  test1  step 5  id0 (1748_Yellow rounded tile): direction reversed — the rounded end should
                 face the TAIL (right) but faces the FRONT (left) => a 180 rotation.  (ids 1,2 ok)
  test2  step 6  id0 (3024_Yellow_1): MISSING — not built at all.                      (id 1 ok)

Scoring is custom (verify_bench.score_case has no "missing" primary):
  test1 PASS  = id0 flagged as ROTATED with rotation_error_deg == 180 (in wrong_pieces or a
                piece_checks verdict), AND neither id1 nor id2 false-flagged.
  test2 PASS  = id0 reported MISSING (missing_pieces or a piece_checks 'missing' verdict),
                AND id1 not false-flagged.
Also records catch (primary fault right, ignoring partner) and false_positives separately.

Usage (from server/, venv; needs OPENROUTER_API_KEY):
  .venv/Scripts/python.exe hard_verify_bench.py --models baidu/ernie-4.5-vl-424b-a47b --reps 3
  .venv/Scripts/python.exe hard_verify_bench.py --reps 3   # default = all 9 models
"""
import argparse, asyncio, base64, csv, datetime, json, os, time
from openai import AsyncOpenAI

import server
server.load_coordinates("car_hard")
server.rag_module.set_active_model("car_hard")

aclient = AsyncOpenAI(api_key=server.OPENROUTER_API_KEY,
                      base_url="https://openrouter.ai/api/v1")

SPLITS = "_artifacts/splits"
DEFAULT_SYS = "verify_prompts/hard_nogizmo_2img.txt"

# model -> reply-token budget (reasoning-style models need a big budget; see 2026-07-04 audit)
MODELS = {
    "baidu/ernie-4.5-vl-424b-a47b":     1536,
    "bytedance-seed/seed-2.0-lite":     1536,
    "anthropic/claude-sonnet-4.6":      1536,
    "qwen/qwen3-vl-235b-a22b-instruct": 1536,
    "qwen/qwen3-vl-30b-a3b-instruct":   1536,
    "z-ai/glm-4.6v":                    8192,
    "moonshotai/kimi-k2.6":             8192,
    "stepfun/step-3.7-flash":           8192,
    "minimax/minimax-m3":               8192,
}

CASES = [
    {"name": "test1_step5_rot180", "ts": "1783184987", "step": 5,
     "fault": "rot180", "target_id": 0, "partner_ids": [1, 2]},
    {"name": "test2_step6_missing", "ts": "1783185055", "step": 6,
     "fault": "missing", "target_id": 0, "partner_ids": [1]},
]


def b64(p):
    return base64.b64encode(open(p, "rb").read()).decode()


def coord_list_str(step):
    pieces = server.get_step_coordinates(step)
    return pieces, ("\n".join(
        f"id={p['id']} name={p['name']} coord=("
        f"{', '.join(f'{c:.4f}' for c in p.get('coord', []))})" for p in pieces) or "(none)")


def build_messages(system, case):
    vpath = f"{SPLITS}/{case['ts']}_virtual.jpg"
    ppath = f"{SPLITS}/{case['ts']}_physical.jpg"
    step = case["step"]
    step_data = server.rag_module.query_by_step(step)
    instr = step_data.get("document", f"Step {step}.") if step_data else f"Step {step}."
    pieces, coords = coord_list_str(step)
    data = (f"Current step: Step {step}.\nStep instructions:\n{instr}\n\n"
            f"Piece coordinate list (id, name, correct center):\n{coords}\n\n"
            f"Image 1 = VIRTUAL TARGET (floating numeric IDs, no gizmo to judge).\n"
            f"Image 2 = PHYSICAL BUILD (real bricks). Tail is on the RIGHT in both.\n"
            f"Task: verify placement.")
    content = [
        {"type": "text", "text": "Image 1 (VIRTUAL TARGET):"},
        {"type": "image_url", "image_url": {"url": f"data:image/jpeg;base64,{b64(vpath)}"}},
        {"type": "text", "text": "Image 2 (PHYSICAL BUILD):"},
        {"type": "image_url", "image_url": {"url": f"data:image/jpeg;base64,{b64(ppath)}"}},
        {"type": "text", "text": data},
    ]
    return [{"role": "system", "content": system}, {"role": "user", "content": content}], pieces


def _piece_check_verdict(parsed, pid):
    for pc in (parsed.get("piece_checks") or []):
        if isinstance(pc, dict) and pc.get("id") == pid:
            return (pc.get("verdict") or "").lower(), pc.get("rotation_error_deg")
    return None, None


def _wrong_entry(parsed, pid):
    for w in (parsed.get("wrong_pieces") or []):
        if isinstance(w, dict) and w.get("piece_id") == pid:
            return w
    return None


def _rot_of(parsed, pid):
    w = _wrong_entry(parsed, pid)
    if w is not None:
        try:
            return int(round(float(w.get("rotation_error_deg", 0) or 0))) % 360
        except (TypeError, ValueError):
            return 0
    v, deg = _piece_check_verdict(parsed, pid)
    if deg is not None:
        try:
            return int(round(float(deg))) % 360
        except (TypeError, ValueError):
            return 0
    return None


def _is_missing(parsed, pid):
    mp = parsed.get("missing_pieces") or []
    for m in mp:
        if m == pid or str(m).strip() in (str(pid), f"id={pid}", f"id {pid}") or str(pid) == "".join(ch for ch in str(m) if ch.isdigit()):
            return True
    v, _ = _piece_check_verdict(parsed, pid)
    return v == "missing"


def _is_flagged(parsed, pid):
    """Any non-ok signal on this id: in wrong_pieces, in missing_pieces, or piece_check != ok."""
    if _wrong_entry(parsed, pid) is not None or _is_missing(parsed, pid):
        return True
    v, _ = _piece_check_verdict(parsed, pid)
    return v not in (None, "", "ok")


def score(case, parsed):
    tid = case["target_id"]
    if case["fault"] == "missing":
        catch = _is_missing(parsed, tid)
    else:  # rot180
        rot = _rot_of(parsed, tid)
        catch = (rot == 180)
    fps = [pid for pid in case["partner_ids"] if _is_flagged(parsed, pid)]
    return {"catch": bool(catch), "false_positives": fps,
            "passed": bool(catch) and not fps,
            "target_rot": _rot_of(parsed, tid) if case["fault"] != "missing" else None,
            "target_missing": _is_missing(parsed, tid)}


async def run_one(sem, system, model, case, rep):
    async with sem:
        msgs, _ = build_messages(system, case)
        t0 = time.time(); raw, err = "", ""
        try:
            resp = await aclient.chat.completions.create(
                model=model, messages=msgs, max_tokens=MODELS[model], temperature=0.0)
            m = resp.choices[0].message
            raw = (m.content or "").strip() or (getattr(m, "reasoning", None) or "").strip()
            if not raw:
                err = "EMPTY_CONTENT"
        except Exception as e:
            err = f"{type(e).__name__}: {str(e)[:160]}"
        dt = round(time.time() - t0, 1)
        parsed = server.parse_json_response(raw) if raw and not err else {}
        sc = score(case, parsed) if raw and not err else {"catch": False, "false_positives": [], "passed": False, "error": True}
        sc.update({"latency_s": dt, "error": err})
        return {"model": model, "case": case["name"], "rep": rep, "score": sc, "raw": raw}


async def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--models", default=",".join(MODELS))
    ap.add_argument("--reps", type=int, default=3)
    ap.add_argument("--concurrency", type=int, default=6)
    ap.add_argument("--out-ts", default="")
    ap.add_argument("--sys", default=DEFAULT_SYS, help="system-prompt file to bench")
    args = ap.parse_args()
    models = [m.strip() for m in args.models.split(",") if m.strip()]
    system = open(args.sys, encoding="utf-8").read()
    print(f"[hard_verify] sys={args.sys}  models={len(models)}  reps={args.reps}")

    sem = asyncio.Semaphore(args.concurrency)
    jobs = [run_one(sem, system, m, c, r)
            for m in models for c in CASES for r in range(args.reps)]
    rows = await asyncio.gather(*jobs)

    ts = args.out_ts or "manual"
    out_dir = os.path.join("eval_logs", f"hard_verify_{ts}")
    os.makedirs(out_dir, exist_ok=True)
    with open(os.path.join(out_dir, "rows.json"), "w", encoding="utf-8") as f:
        json.dump(rows, f, ensure_ascii=False, indent=2)

    summary = {}
    for m in models:
        sub = [r for r in rows if r["model"] == m]
        per_case = {}
        for c in CASES:
            cr = [r for r in sub if r["case"] == c["name"]]
            ok = [r for r in cr if not r["score"].get("error")]
            per_case[c["name"]] = {
                "pass_rate": round(sum(r["score"]["passed"] for r in ok) / max(1, len(ok)), 2),
                "catch_rate": round(sum(r["score"]["catch"] for r in ok) / max(1, len(ok)), 2),
                "fp_rate": round(sum(bool(r["score"]["false_positives"]) for r in ok) / max(1, len(ok)), 2),
                "n": len(ok), "errors": sum(bool(r["score"].get("error")) for r in cr),
                "avg_latency": round(sum(r["score"]["latency_s"] for r in cr) / max(1, len(cr)), 1),
            }
        allok = [r for r in sub if not r["score"].get("error")]
        summary[m] = {"overall_pass": round(sum(r["score"]["passed"] for r in allok) / max(1, len(allok)), 2),
                      "per_case": per_case,
                      "avg_latency": round(sum(r["score"]["latency_s"] for r in sub) / max(1, len(sub)), 1),
                      "errors": sum(bool(r["score"].get("error")) for r in sub)}

    with open(os.path.join(out_dir, "summary.json"), "w", encoding="utf-8") as f:
        json.dump(summary, f, ensure_ascii=False, indent=2)

    print(f"\n{'model':38} overall  test1(rot180)      test2(missing)     lat   err")
    for m in sorted(summary, key=lambda x: -summary[x]["overall_pass"]):
        s = summary[m]; t1 = s["per_case"]["test1_step5_rot180"]; t2 = s["per_case"]["test2_step6_missing"]
        print(f"{m:38} {s['overall_pass']*100:4.0f}%   "
              f"pass{t1['pass_rate']*100:3.0f}/catch{t1['catch_rate']*100:3.0f}/fp{t1['fp_rate']*100:3.0f}  "
              f"pass{t2['pass_rate']*100:3.0f}/catch{t2['catch_rate']*100:3.0f}/fp{t2['fp_rate']*100:3.0f}  "
              f"{s['avg_latency']:5.0f}s {s['errors']}")
    print(f"\nWrote {out_dir}/")


if __name__ == "__main__":
    asyncio.run(main())
