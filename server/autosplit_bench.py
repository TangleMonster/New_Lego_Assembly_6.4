"""
autosplit_bench.py — end-to-end test of the AUTOMATIC two-image split path:
   full metacam capture -> cropper.crop_to_subject(aruco) -> cropper.split_two
   -> two-image audit prompt -> sonnet-4.6 -> parse -> score (vb.score_case).

Compares, per case, the SINGLE-image production path vs the AUTO-SPLIT two-image path,
and dumps the actual sub-crops to _artifacts/autosplit/ for visual inspection.
Records everything to eval_logs/autosplit_<ts>/.

Usage: .venv/Scripts/python.exe autosplit_bench.py --out-ts 20260629_xxxx --reps 2
"""
import argparse, asyncio, base64, json, os, time
from openai import AsyncOpenAI
import server, verify_bench as vb, cropper

aclient = AsyncOpenAI(api_key=server.OPENROUTER_API_KEY, base_url="https://openrouter.ai/api/v1")
MODEL = "anthropic/claude-sonnet-4.6"
SRC = r"D:/CHEN ZIANG/Study/VU/Final Thesis/Ziang Chen/verify_test_imgs"
TWO_IMG_SYS = "verify_prompts/cand_audit_2img_v2.txt"
TS = {"136_step2": "1781534136", "659_step3": "1781534659", "720_step4": "1781534720",
      "758_step5": "1781534758", "811_step6": "1781534811", "888_step16": "1781534888"}
OUTIMG = "_artifacts/autosplit"


def load_sys():
    txt = open(TWO_IMG_SYS, encoding="utf-8").read()
    if "{ORIENTATION}" in txt:
        o = server.rag_module.get_orientation_frame()
        txt = txt.replace("{ORIENTATION}", ("ORIENTATION FRAME:\n" + o) if o else "")
    return txt


def b64(b):
    return base64.b64encode(b).decode()


def _crop_is_clean(cmeta) -> bool:
    """Split only a CLEAN crop: ArUco tightened to the build (>=2 markers). On the zoomed-in
    1-marker captures the crop falls back to a cluttered heuristic frame where a geometric
    split carves off bins/hands instead of the two models — so we must NOT split those."""
    return cmeta.get("method") == "aruco" and cmeta.get("stage") == "build"


def prep_split(case):
    """full capture -> crop -> (split if clean). Returns (crops_or_None, cropped_bytes, info)."""
    raw = open(f"{SRC}/{TS[case['name']]}_metacam.jpg", "rb").read()
    cropped, cmeta = cropper.crop_to_subject(raw, "aruco")
    crop_tag = f"{cmeta.get('method')}/{cmeta.get('stage')}"
    if not _crop_is_clean(cmeta):
        return None, cropped, {"crop": crop_tag, "split": "skipped-cluttered-crop"}
    crops, smeta = cropper.split_two(cropped)
    info = {"crop": crop_tag, **smeta}
    if crops:
        os.makedirs(OUTIMG, exist_ok=True)
        for i, c in enumerate(crops):
            open(f"{OUTIMG}/{TS[case['name']]}_sp{i}.jpg", "wb").write(c)
    return crops, cropped, info


async def run_single(case, cropped, temperature):
    """Fallback = the production single-image audit path (build_static_placement_system)."""
    instr = server.rag_module.query_by_step(case["step"])
    instr = instr.get("document", "") if instr else ""
    coords = vb.coord_list_str(case["pieces"])
    data = server.build_step_data_block(case["step"], instr, coords, "verify placement")
    msgs = server.build_openai_messages_cached(
        server.build_static_placement_system(), data, cropped, "image/jpeg")
    t0 = time.time()
    r = await aclient.chat.completions.create(model=MODEL, messages=msgs, max_tokens=1536, temperature=temperature)
    sc = vb.score_case(case, server.parse_json_response(r.choices[0].message.content))
    sc["latency_s"] = round(time.time() - t0, 2)
    return sc, r.choices[0].message.content


async def run_split(system, case, crops, temperature):
    instr = server.rag_module.query_by_step(case["step"])
    instr = instr.get("document", "") if instr else ""
    coords = vb.coord_list_str(case["pieces"])
    data = (f"Current step: Step {case['step']}.\nStep instructions:\n{instr}\n\n"
            f"Piece coordinate list (id, name, correct center):\n{coords}\n\n"
            "You are given TWO crops of the SAME photo (same camera, same angle, same scale). "
            "ONE crop shows the floating ID numbers and the gizmo — that is the VIRTUAL TARGET. "
            "The OTHER crop is the PHYSICAL build you grade. They may be in either order.\n"
            "Task: verify placement.")
    content = [{"type": "text", "text": "Crop A:"},
               {"type": "image_url", "image_url": {"url": f"data:image/jpeg;base64,{b64(crops[0])}"}},
               {"type": "text", "text": "Crop B:"},
               {"type": "image_url", "image_url": {"url": f"data:image/jpeg;base64,{b64(crops[1])}"}},
               {"type": "text", "text": data}]
    msgs = [{"role": "system", "content": [{"type": "text", "text": system, "cache_control": {"type": "ephemeral"}}]},
            {"role": "user", "content": content}]
    t0 = time.time()
    r = await aclient.chat.completions.create(model=MODEL, messages=msgs, max_tokens=1536, temperature=temperature)
    dt = round(time.time() - t0, 2)
    sc = vb.score_case(case, server.parse_json_response(r.choices[0].message.content))
    sc["latency_s"] = dt
    return sc, r.choices[0].message.content


async def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--out-ts", required=True)
    ap.add_argument("--reps", type=int, default=2)
    ap.add_argument("--temperature", type=float, default=0.0)
    args = ap.parse_args()
    out_dir = os.path.join("eval_logs", f"autosplit_{args.out_ts}")
    os.makedirs(out_dir, exist_ok=True)
    system = load_sys()

    # split every case first (records which split cleanly vs fell back to single-image)
    prepped = {}
    print("=== split stage ===")
    for case in vb.CASES:
        crops, cropped, info = prep_split(case)
        prepped[case["name"]] = (crops, cropped, info)
        print(f"  {case['name']:12} {'2-img(split)' if crops else 'FALLBACK->1img':14} {info}")

    jobs = [(case, rep) for case in vb.CASES for rep in range(args.reps)]
    sem = asyncio.Semaphore(5)

    async def guarded(case, rep):
        async with sem:
            crops, cropped, _ = prepped[case["name"]]
            if crops:
                return ("split", *await run_split(system, case, crops, args.temperature))
            return ("single", *await run_single(case, cropped, args.temperature))

    results = await asyncio.gather(*[guarded(c, r) for c, r in jobs])

    rows, per_case = [], {}
    prim = idok = rotok = n = 0
    for (case, rep), (path, sc, raw) in zip(jobs, results):
        rows.append({"case": case["name"], "rep": rep, "path": path,
                     "score": sc, "split": prepped[case["name"]][2], "raw": raw})
        n += 1; prim += sc["primary_pass"]; idok += sc["id_set_ok"]; rotok += sc["rot_ok"]
        per_case.setdefault(case["name"], []).append(bool(sc["primary_pass"]))
        print(f"  [{case['name']:12} r{rep}] {path:6} {'PASS' if sc['primary_pass'] else 'fail'} "
              f"id={int(sc['id_set_ok'])} rot={int(sc['rot_ok'])} ids={sc['rep_ids']} gt={sc['gt_ids']} "
              f"conf={sc['confidence']}")
    summary = {"n": n, "primary_acc": round(prim / max(1, n), 3), "id_acc": round(idok / max(1, n), 3),
               "rot_acc": round(rotok / max(1, n), 3),
               "per_case": {k: round(sum(v) / len(v), 2) for k, v in per_case.items()},
               "path": {c["name"]: ("split" if prepped[c["name"]][0] else "single") for c in vb.CASES},
               "splits": {c["name"]: prepped[c["name"]][2] for c in vb.CASES}}
    with open(os.path.join(out_dir, "result.json"), "w", encoding="utf-8") as f:
        json.dump({"summary": summary, "rows": rows}, f, ensure_ascii=False, indent=2)
    print("\nSUMMARY:", json.dumps(summary, ensure_ascii=False))
    print(f"Wrote {out_dir}/result.json")


if __name__ == "__main__":
    asyncio.run(main())
