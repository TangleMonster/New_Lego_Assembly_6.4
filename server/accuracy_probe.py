"""
accuracy_probe.py — comprehensive, fully-logged ablation harness for the
2026-06-28 placement-verification accuracy RE-investigation.

Runs a matrix of (image_mode x prompt x model) over the 6 labelled wrong-build
cases (reused from verify_bench.CASES + scoring) through the production
message-building + JSON-parsing + scoring path, and records EVERY call's raw
output, parsed verdict, per-fault score, latency, model, and the exact image(s)
used, into a timestamped folder:

    eval_logs/accuracy_<ts>/
        manifest.json     full matrix + git commit + per-config accuracy
        <config>.json     summary + every call's raw/parsed/score for that config
        summary.csv       one row per (config, case, rep)
        summary.md        human-readable leaderboard + per-case breakdown

Image modes (all sourced from existing assets — no device needed):
    composite : single composited metacam crop (THE PRODUCTION PATH)        — crops/<ts>_metacam_crop.jpg
    two_split : virtual half + physical half as TWO images (angle-matched)   — _artifacts/splits/
    two_clean : crisp top-down labeled render + physical half (TWO images)   — _artifacts/clean + splits
    rect      : single ArUco-rectified top-down of the whole board           — _artifacts/rect/ (only 3 cases)

Usage (from server/, with the venv; loads OPENROUTER_API_KEY from server import):
    .venv/Scripts/python.exe accuracy_probe.py --out-ts 20260628_1200 --reps 2 --configs core
    .venv/Scripts/python.exe accuracy_probe.py --out-ts 20260628_1200 --reps 2 --configs models
"""
import argparse, asyncio, base64, csv, json, os, subprocess, time
from openai import AsyncOpenAI

import server
import verify_bench as vb

aclient = AsyncOpenAI(api_key=server.OPENROUTER_API_KEY,
                      base_url="https://openrouter.ai/api/v1")

CROPS  = vb.CROPS
SPLITS = "_artifacts/splits"
CLEAN  = "_artifacts/clean"
RECT   = "_artifacts/rect"
TS = {"136_step2": "1781534136", "659_step3": "1781534659", "720_step4": "1781534720",
      "758_step5": "1781534758", "811_step6": "1781534811", "888_step16": "1781534888",
      "509_step7": "1783140509", "538_step7": "1783140538", "615_step9": "1783140615"}

PROD_MODEL = "anthropic/claude-sonnet-4.6"


def b64(p):
    return base64.b64encode(open(p, "rb").read()).decode()


def load_system(label):
    """BASELINE -> the live production audit system; a path -> file w/ {ORIENTATION} filled."""
    if label == "BASELINE":
        return server.build_static_placement_system()
    txt = open(label, encoding="utf-8").read()
    if "{ORIENTATION}" in txt:
        o = server.rag_module.get_orientation_frame()
        txt = txt.replace("{ORIENTATION}", ("ORIENTATION FRAME:\n" + o) if o else "")
    return txt


# ─────────────────────── the experiment matrix ───────────────────────
# Each config: name, image_mode, system label, model, plus an optional note.
TWO_IMG = "verify_prompts/cand_audit_2img_v2.txt"

CONFIGS = {
    # ── isolate "one image vs two images" with IDENTICAL pixels + angle (the 2026-06-28 user question:
    #    real+virtual are ALREADY same-angle, so why split?). concat = the two hi-res halves pasted into
    #    ONE side-by-side image (same content as two_split, just one image) + the production "two models
    #    side by side" prompt. If concat ~= two_split -> splitting is unnecessary; if two_split >> concat
    #    -> the per-image ~1.15MP downscale budget (2x with two images) is the real lever, not angle. ──
    "probe2": [
        {"name": "composite_prod",   "mode": "composite", "sys": "BASELINE", "model": PROD_MODEL,
         "note": "control: production single composited crop"},
        {"name": "concat_baseline",  "mode": "concat", "sys": "BASELINE", "model": PROD_MODEL,
         "note": "the two hi-res halves in ONE side-by-side image (same pixels/angle as two_split)"},
        {"name": "concat_2img_sys",  "mode": "concat", "sys": TWO_IMG, "model": PROD_MODEL,
         "note": "same concat image but with the 2-image audit prompt"},
        {"name": "two_split_audit",  "mode": "two_split", "sys": TWO_IMG, "model": PROD_MODEL,
         "note": "control: the SAME two halves as TWO separate images (the proven lever)"},
    ],
    # ── 2026-06-29 PROMPT-FIX A/B (P1): old v2 vs new v3 (gizmo-honesty + symmetric-pair +
    #    shift-vs-rotation gate + landmark-first directions). Within-run, product metric. ──
    "promptfix": [
        {"name": "two_split_v2_old", "mode": "two_split", "sys": "verify_prompts/cand_audit_2img_v2.txt", "model": PROD_MODEL,
         "note": "OLD 2-image prompt (control)"},
        {"name": "two_split_v3_new", "mode": "two_split", "sys": "verify_prompts/cand_audit_2img_v3.txt", "model": PROD_MODEL,
         "note": "NEW 2-image prompt (gizmo-honesty, symmetric-pair, shift-vs-rot gate, landmarks)"},
        {"name": "composite_v_new",  "mode": "composite", "sys": "BASELINE", "model": PROD_MODEL,
         "note": "production single composite with the LIVE (fixed) production prompt"},
    ],
    # ── core image-source ablation (production model, sonnet-4.6) ──
    "core": [
        {"name": "composite_prod",  "mode": "composite", "sys": "BASELINE", "model": PROD_MODEL,
         "note": "THE production path: single composited metacam crop + production audit prompt"},
        {"name": "two_split_audit", "mode": "two_split", "sys": TWO_IMG, "model": PROD_MODEL,
         "note": "best known lever: virtual + physical as two angle-matched images"},
        {"name": "two_clean_audit", "mode": "two_clean", "sys": TWO_IMG, "model": PROD_MODEL,
         "note": "crisp top-down labeled render as the virtual ref + physical half"},
        {"name": "rect_prod",       "mode": "rect", "sys": "BASELINE", "model": PROD_MODEL,
         "note": "single ArUco-rectified top-down whole board (only 3 cases exist)"},
    ],
    # ── model ablation on the best lever (two_split) — does a stronger model break the ceiling? ──
    "models": [
        {"name": "two_split_sonnet", "mode": "two_split", "sys": TWO_IMG, "model": "anthropic/claude-sonnet-4.6"},
        {"name": "two_split_opus",   "mode": "two_split", "sys": TWO_IMG, "model": "anthropic/claude-opus-4.8"},
        {"name": "two_split_gemini", "mode": "two_split", "sys": TWO_IMG, "model": "google/gemini-2.5-pro"},
        {"name": "two_split_gpt",    "mode": "two_split", "sys": TWO_IMG, "model": "openai/gpt-5.5"},
    ],
    # ── 2026-07-03 China-deployable model sweep on the best lever (two_split): pick the
    #    replacement for Claude before the user study locks its model. Every candidate has an
    #    official mainland API (DashScope / Zhipu / Ark / Moonshot / StepFun / Qianfan / MiniMax);
    #    benched via OpenRouter (same open weights, no domestic keys needed). Sonnet re-run
    #    in-run as the reference point. ──
    "domestic": [
        {"name": "ts_sonnet46",   "mode": "two_split", "sys": TWO_IMG, "model": "anthropic/claude-sonnet-4.6",
         "note": "reference: the blocked-in-CN production model"},
        {"name": "ts_qwen3vl235", "mode": "two_split", "sys": TWO_IMG, "model": "qwen/qwen3-vl-235b-a22b-instruct",
         "note": "Alibaba flagship VL → DashScope"},
        {"name": "ts_qwen3vl30",  "mode": "two_split", "sys": TWO_IMG, "model": "qwen/qwen3-vl-30b-a3b-instruct",
         "note": "Alibaba mid VL (latency-friendly) → DashScope"},
        {"name": "ts_glm46v",     "mode": "two_split", "sys": TWO_IMG, "model": "z-ai/glm-4.6v",
         "note": "Zhipu latest VL → bigmodel.cn"},
        {"name": "ts_seed20lite", "mode": "two_split", "sys": TWO_IMG, "model": "bytedance-seed/seed-2.0-lite",
         "note": "ByteDance Doubao/Seed → Volcengine Ark"},
        {"name": "ts_kimik26",    "mode": "two_split", "sys": TWO_IMG, "model": "moonshotai/kimi-k2.6",
         "note": "Moonshot vision → moonshot.cn"},
        {"name": "ts_step37f",    "mode": "two_split", "sys": TWO_IMG, "model": "stepfun/step-3.7-flash",
         "note": "StepFun fast VL → stepfun.com"},
        {"name": "ts_ernie45vl",  "mode": "two_split", "sys": TWO_IMG, "model": "baidu/ernie-4.5-vl-424b-a47b",
         "note": "Baidu VL → Qianfan"},
        {"name": "ts_minimaxm3",  "mode": "two_split", "sys": TWO_IMG, "model": "minimax/minimax-m3",
         "note": "MiniMax VL → minimaxi.com"},
    ],
    # ── 2026-07-04 rerun of the four reasoning-style models whose first domestic run was an
    #    artifact (empty content under max_tokens=1536): reasoning-aware budget + the
    #    reasoning-field fallback + EMPTY_CONTENT-as-error in run_one. ──
    "domestic_fix": [
        {"name": "fx_glm46v",    "mode": "two_split", "sys": TWO_IMG, "model": "z-ai/glm-4.6v",          "max_tokens": 8192},
        {"name": "fx_kimik26",   "mode": "two_split", "sys": TWO_IMG, "model": "moonshotai/kimi-k2.6",   "max_tokens": 8192},
        {"name": "fx_step37f",   "mode": "two_split", "sys": TWO_IMG, "model": "stepfun/step-3.7-flash", "max_tokens": 8192},
        {"name": "fx_minimaxm3", "mode": "two_split", "sys": TWO_IMG, "model": "minimax/minimax-m3",     "max_tokens": 8192},
    ],
    # ── same model ablation but on the REAL production composite (is it model or input?) ──
    "models_composite": [
        {"name": "composite_sonnet", "mode": "composite", "sys": "BASELINE", "model": "anthropic/claude-sonnet-4.6"},
        {"name": "composite_opus",   "mode": "composite", "sys": "BASELINE", "model": "anthropic/claude-opus-4.8"},
        {"name": "composite_gemini", "mode": "composite", "sys": "BASELINE", "model": "google/gemini-2.5-pro"},
        {"name": "composite_gpt",    "mode": "composite", "sys": "BASELINE", "model": "openai/gpt-5.5"},
    ],
}


_CONCAT_DIR = "_artifacts/concat"


def make_concat(case):
    """Paste the virtual half (left) + physical half (right) into ONE side-by-side image, at the
    SAME pixel content as two_split. Returns the saved path. Same camera angle as the source."""
    from PIL import Image
    os.makedirs(_CONCAT_DIR, exist_ok=True)
    out = f"{_CONCAT_DIR}/{TS[case['name']]}_concat.jpg"
    if os.path.exists(out):
        return out
    v = Image.open(f"{SPLITS}/{TS[case['name']]}_virtual.jpg").convert("RGB")
    p = Image.open(f"{SPLITS}/{TS[case['name']]}_physical.jpg").convert("RGB")
    h = min(v.height, p.height)
    v = v.resize((int(v.width * h / v.height), h))
    p = p.resize((int(p.width * h / p.height), h))
    canvas = Image.new("RGB", (v.width + p.width, h), (110, 110, 110))
    canvas.paste(v, (0, 0)); canvas.paste(p, (v.width, 0))
    canvas.save(out, quality=92)
    return out


def build_messages(mode, system, case):
    """Return (messages, img_desc_for_log). Mirrors the production / 2img message shape."""
    instr_data = server.rag_module.query_by_step(case["step"])
    instr = instr_data.get("document", f"Step {case['step']}.") if instr_data else f"Step {case['step']}."
    coords = vb.coord_list_str(case["pieces"])

    if mode == "concat":
        if not (os.path.exists(f"{SPLITS}/{TS[case['name']]}_virtual.jpg")):
            return None, []
        img = make_concat(case)
        data = server.build_step_data_block(case["step"], instr, coords,
                                            "verify placement. ONE image: VIRTUAL TARGET on the LEFT "
                                            "(floating IDs + gizmo), PHYSICAL BUILD on the RIGHT.")
        content = [{"type": "image_url", "image_url": {"url": f"data:image/jpeg;base64,{b64(img)}"}},
                   {"type": "text", "text": data}]
        used = [img]
        msgs = [{"role": "system", "content": [{"type": "text", "text": system,
                                                "cache_control": {"type": "ephemeral"}}]},
                {"role": "user", "content": content}]
        return msgs, used

    if mode == "composite":
        img = os.path.join(CROPS, case["img"])
        data = server.build_step_data_block(case["step"], instr, coords, "verify placement")
        content = [{"type": "image_url", "image_url": {"url": f"data:image/jpeg;base64,{b64(img)}"}},
                   {"type": "text", "text": data}]
        used = [img]

    elif mode == "rect":
        rp = f"{RECT}/{TS[case['name']]}_rect.jpg"
        if not os.path.exists(rp):
            return None, []
        data = server.build_step_data_block(case["step"], instr, coords, "verify placement")
        content = [{"type": "image_url", "image_url": {"url": f"data:image/jpeg;base64,{b64(rp)}"}},
                   {"type": "text", "text": data}]
        used = [rp]

    elif mode in ("two_split", "two_clean"):
        if mode == "two_clean":
            vpath, vmime = f"{CLEAN}/step{case['step']}_labeled.png", "image/png"
            v_desc = ("Image 1 = VIRTUAL TARGET: a crisp TOP-DOWN render of the correct build "
                      "(camera looks straight down; the car FRONT is the steering-wheel end). "
                      "It carries the floating IDs and the gizmo.")
        else:
            vpath, vmime = f"{SPLITS}/{TS[case['name']]}_virtual.jpg", "image/jpeg"
            v_desc = "Image 1 = VIRTUAL TARGET (floating IDs + gizmo)."
        ppath = f"{SPLITS}/{TS[case['name']]}_physical.jpg"
        if not (os.path.exists(vpath) and os.path.exists(ppath)):
            return None, []
        data = (f"Current step: Step {case['step']}.\nStep instructions:\n{instr}\n\n"
                f"Piece coordinate list (id, name, correct center):\n{coords}\n\n"
                f"{v_desc}\nImage 2 = PHYSICAL BUILD (the real bricks, photographed at an angle).\n"
                f"Task: verify placement.")
        content = [
            {"type": "text", "text": "Image 1 (VIRTUAL TARGET):"},
            {"type": "image_url", "image_url": {"url": f"data:{vmime};base64,{b64(vpath)}"}},
            {"type": "text", "text": "Image 2 (PHYSICAL BUILD):"},
            {"type": "image_url", "image_url": {"url": f"data:image/jpeg;base64,{b64(ppath)}"}},
            {"type": "text", "text": data},
        ]
        used = [vpath, ppath]
    else:
        raise ValueError(mode)

    msgs = [{"role": "system", "content": [{"type": "text", "text": system,
                                            "cache_control": {"type": "ephemeral"}}]},
            {"role": "user", "content": content}]
    return msgs, used


async def run_one(sem, cfg, system, case, rep, temperature):
    async with sem:
        msgs, used = build_messages(cfg["mode"], system, case)
        if msgs is None:
            return {"score": {"primary_pass": False, "id_set_ok": False, "rot_ok": False,
                              "shift_ok": False, "rep_ids": [], "gt_ids": sorted(case["gt"]),
                              "confidence": None, "reported": [], "skipped": True},
                    "raw": "(no asset for this case/mode)", "used": [], "error": ""}
        t0 = time.time()
        raw, err = "", ""
        try:
            resp = await aclient.chat.completions.create(
                model=cfg["model"], messages=msgs,
                max_tokens=cfg.get("max_tokens", 1536), temperature=temperature)
            msg = resp.choices[0].message
            raw = (msg.content or "").strip()
            if not raw:
                # Reasoning-style models can burn the whole budget on thinking and return the
                # verdict (or nothing) in message.reasoning (2026-07-04 audit finding). Fall back
                # so a recoverable verdict still scores; a truly empty reply becomes an ERROR row
                # (excluded from the accuracy denominator), not a silent 0.
                raw = (getattr(msg, "reasoning", None) or "").strip()
            if not raw:
                err = "EMPTY_CONTENT (no content/reasoning text — thinking likely burned max_tokens)"
        except Exception as e:
            err = f"{type(e).__name__}: {e}"
        dt = round(time.time() - t0, 2)
        if err:
            sc = {"primary_pass": False, "id_set_ok": False, "rot_ok": False, "shift_ok": False,
                  "rep_ids": [], "gt_ids": sorted(case["gt"]), "confidence": None, "reported": [],
                  "error": True}
        else:
            sc = vb.score_case(case, server.parse_json_response(raw))
        sc["latency_s"] = dt
        return {"score": sc, "raw": raw, "used": used, "error": err}


async def run_config(sem, cfg, reps, temperature, cases=None):
    system = load_system(cfg["sys"])
    cases = cases if cases is not None else vb.CASES
    jobs = [(case, rep) for case in cases for rep in range(reps)]
    results = await asyncio.gather(*[run_one(sem, cfg, system, c, r, temperature) for c, r in jobs])
    rows, per_case = [], {}
    prim = prod = idok = idrec = rotok = shiftok = nlat = latsum = nscored = 0
    for (case, rep), res in zip(jobs, results):
        sc = res["score"]
        rows.append({"config": cfg["name"], "model": cfg["model"], "mode": cfg["mode"],
                     "case": case["name"], "rep": rep, "score": sc,
                     "used": res["used"], "error": res["error"], "raw": res["raw"]})
        if sc.get("skipped") or res["error"]:
            continue  # error rows (API/EMPTY_CONTENT) are reported, not averaged as zeros
        nscored += 1
        prim += sc.get("primary_pass", False); prod += sc.get("product_pass", False)
        idok += sc.get("id_set_ok", False); idrec += sc.get("id_recall", False)
        rotok += sc.get("rot_ok", False); shiftok += sc.get("shift_ok", False)
        if sc.get("latency_s"):
            latsum += sc["latency_s"]; nlat += 1
        per_case.setdefault(case["name"], []).append(bool(sc.get("product_pass")))
    n = max(1, nscored)
    summary = {
        "config": cfg["name"], "model": cfg["model"], "mode": cfg["mode"],
        "note": cfg.get("note", ""), "n_scored": nscored,
        "product_acc": round(prod / n, 3), "primary_acc": round(prim / n, 3),
        "id_recall": round(idrec / n, 3), "id_acc": round(idok / n, 3),
        "rot_acc": round(rotok / n, 3), "shift_acc": round(shiftok / n, 3),
        "avg_latency": round(latsum / max(1, nlat), 2),
        "per_case_product": {k: round(sum(v) / len(v), 2) for k, v in per_case.items()},
        "n_errors": sum(1 for r in rows if r["error"]),
        "errors": [r["error"] for r in rows if r["error"]][:3],
    }
    return summary, rows


async def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--out-ts", required=True, help="timestamp suffix for eval_logs/accuracy_<ts>/")
    ap.add_argument("--configs", default="core", help="comma list of config groups: core,models,models_composite")
    ap.add_argument("--only", default="", help="comma list of config NAMES to keep (subset of the selected groups) — lets one run/agent own a single config")
    ap.add_argument("--cases", default="", help="comma list of case NAMES to run (subset of verify_bench.CASES; default all)")
    ap.add_argument("--reps", type=int, default=2)
    ap.add_argument("--temperature", type=float, default=0.0)
    ap.add_argument("--concurrency", type=int, default=5)
    args = ap.parse_args()

    groups = [g.strip() for g in args.configs.split(",") if g.strip()]
    configs = [c for g in groups for c in CONFIGS.get(g, [])]
    if args.only:
        keep = {s.strip() for s in args.only.split(",") if s.strip()}
        configs = [c for c in configs if c["name"] in keep]
        missing = keep - {c["name"] for c in configs}
        if missing:
            raise SystemExit(f"--only names not found in selected groups: {sorted(missing)}")
    cases = vb.CASES
    if args.cases:
        want = {s.strip() for s in args.cases.split(",") if s.strip()}
        cases = [c for c in vb.CASES if c["name"] in want]
        missing = want - {c["name"] for c in cases}
        if missing:
            raise SystemExit(f"--cases names not found in verify_bench.CASES: {sorted(missing)}")
    out_dir = os.path.join("eval_logs", f"accuracy_{args.out_ts}")
    os.makedirs(out_dir, exist_ok=True)
    try:
        commit = subprocess.check_output(["git", "rev-parse", "--short", "HEAD"]).decode().strip()
    except Exception:
        commit = "?"

    sem = asyncio.Semaphore(args.concurrency)
    summaries, all_rows = [], []
    for cfg in configs:
        print(f"\n=== running {cfg['name']} ({cfg['mode']}, {cfg['model']}) ===")
        summary, rows = await run_config(sem, cfg, args.reps, args.temperature, cases)
        summaries.append(summary); all_rows.extend(rows)
        with open(os.path.join(out_dir, f"{cfg['name']}.json"), "w", encoding="utf-8") as f:
            json.dump({"summary": summary, "rows": rows}, f, ensure_ascii=False, indent=2)
        print(f"  -> PRODUCT={summary['product_acc']*100:.0f}%  id_recall={summary['id_recall']*100:.0f}%  "
              f"(strict PRIMARY={summary['primary_acc']*100:.0f}%  ID-set={summary['id_acc']*100:.0f}%)  "
              f"lat={summary['avg_latency']}s  per-case={summary['per_case_product']}")
        if summary["errors"]:
            print(f"  !! errors: {summary['errors']}")

    # master CSV
    with open(os.path.join(out_dir, "summary.csv"), "w", newline="", encoding="utf-8") as f:
        w = csv.writer(f)
        w.writerow(["config", "model", "mode", "case", "rep", "product_pass", "id_recall",
                    "primary_pass", "id_set_ok", "rot_ok", "shift_ok", "extra_ids",
                    "confidence", "latency_s", "rep_ids", "gt_ids", "error"])
        for r in all_rows:
            sc = r["score"]
            w.writerow([r["config"], r["model"], r["mode"], r["case"], r["rep"],
                        int(bool(sc.get("product_pass"))), int(bool(sc.get("id_recall"))),
                        int(bool(sc.get("primary_pass"))), int(bool(sc.get("id_set_ok"))),
                        int(bool(sc.get("rot_ok"))), int(bool(sc.get("shift_ok"))), sc.get("extra_ids"),
                        sc.get("confidence"), sc.get("latency_s"),
                        sc.get("rep_ids"), sc.get("gt_ids"), r["error"]])

    # manifest + markdown leaderboard
    manifest = {"timestamp": args.out_ts, "git_commit": commit, "reps": args.reps,
                "temperature": args.temperature, "groups": groups,
                "cases": [c["name"] for c in cases], "summaries": summaries}
    with open(os.path.join(out_dir, "manifest.json"), "w", encoding="utf-8") as f:
        json.dump(manifest, f, ensure_ascii=False, indent=2)

    md = ["# Accuracy probe " + args.out_ts, f"commit `{commit}`  reps={args.reps}  temp={args.temperature}",
          "", "## Leaderboard (sorted by PRODUCT accuracy)", "",
          "| config | model | mode | PRODUCT | id_recall | strict PRIMARY | ID-set | lat | n |",
          "|---|---|---|---|---|---|---|---|---|"]
    for s in sorted(summaries, key=lambda s: -s["product_acc"]):
        md.append(f"| {s['config']} | {s['model'].split('/')[-1]} | {s['mode']} | "
                  f"{s['product_acc']*100:.0f}% | {s['id_recall']*100:.0f}% | {s['primary_acc']*100:.0f}% | "
                  f"{s['id_acc']*100:.0f}% | {s['avg_latency']}s | {s['n_scored']} |")
    md += ["", "## Per-case PRODUCT pass-rate", "",
           "| config | " + " | ".join(c["name"] for c in cases) + " |",
           "|---|" + "---|" * len(cases)]
    for s in summaries:
        cells = [f"{s['per_case_product'].get(c['name'], 0)*100:.0f}%" for c in cases]
        md.append(f"| {s['config']} | " + " | ".join(cells) + " |")
    with open(os.path.join(out_dir, "summary.md"), "w", encoding="utf-8") as f:
        f.write("\n".join(md))

    print(f"\nWrote {out_dir}/  (manifest.json, summary.csv, summary.md, per-config json)")
    print("LEADERBOARD:")
    for s in sorted(summaries, key=lambda s: -s["product_acc"]):
        print(f"  {s['config']:20} {s['mode']:10} PRODUCT={s['product_acc']*100:4.0f}%  "
              f"id_recall={s['id_recall']*100:4.0f}%  (strict={s['primary_acc']*100:4.0f}%)")


if __name__ == "__main__":
    asyncio.run(main())
