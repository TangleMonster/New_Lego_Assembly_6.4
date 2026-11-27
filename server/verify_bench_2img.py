"""Two-image variant of verify_bench. Feeds a VIRTUAL image + the PHYSICAL crop as two
separate images and scores against the same ground truth. The virtual image is either:
  --virtual split  -> oblique virtual crop from the metacam (_artifacts/splits)
  --virtual clean  -> crisp TOP-DOWN Unity render with IDs (_artifacts/clean)
Records per-call latency so single- vs two-image vs clean-render cost can be compared."""
import argparse, asyncio, base64, json, os, time
from openai import AsyncOpenAI
import server, verify_bench as vb

aclient = AsyncOpenAI(api_key=server.OPENROUTER_API_KEY, base_url="https://openrouter.ai/api/v1")
SPLITS, CLEAN = "_artifacts/splits", "_artifacts/clean"
TS = {"136_step2": "1781534136", "659_step3": "1781534659", "720_step4": "1781534720",
      "758_step5": "1781534758", "811_step6": "1781534811", "888_step16": "1781534888"}
VMODE = "split"


def b64(p):
    return base64.b64encode(open(p, "rb").read()).decode()


def load_system(path):
    txt = open(path, encoding="utf-8").read()
    if "{ORIENTATION}" in txt:
        o = server.rag_module.get_orientation_frame()
        txt = txt.replace("{ORIENTATION}", ("ORIENTATION FRAME:\n" + o) if o else "")
    return txt


def virtual_path(case):
    if VMODE == "clean":
        return f"{CLEAN}/step{case['step']}_labeled.png", "image/png"
    return f"{SPLITS}/{TS[case['name']]}_virtual.jpg", "image/jpeg"


async def run_case(system, case, temperature):
    vpath, vmime = virtual_path(case)
    ppath = f"{SPLITS}/{TS[case['name']]}_physical.jpg"
    instr = server.rag_module.query_by_step(case["step"])
    instr = instr.get("document", "") if instr else ""
    coords = vb.coord_list_str(case["pieces"])
    v_desc = ("Image 1 = VIRTUAL TARGET: a crisp TOP-DOWN render of the correct build "
              "(camera looks straight down; the car's FRONT is the steering-wheel end). "
              "It carries the floating IDs and the gizmo."
              if VMODE == "clean" else
              "Image 1 = VIRTUAL TARGET (floating IDs + gizmo).")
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
    msgs = [{"role": "system", "content": [{"type": "text", "text": system, "cache_control": {"type": "ephemeral"}}]},
            {"role": "user", "content": content}]
    t0 = time.time()
    r = await aclient.chat.completions.create(model=vb.MODEL, messages=msgs, max_tokens=1536, temperature=temperature)
    dt = time.time() - t0
    parsed = server.parse_json_response(r.choices[0].message.content)
    sc = vb.score_case(case, parsed)
    sc["latency_s"] = round(dt, 2)
    return sc, r.choices[0].message.content


async def main():
    global VMODE
    ap = argparse.ArgumentParser()
    ap.add_argument("--system", default="verify_prompts/cand_audit_2img_v2.txt")
    ap.add_argument("--virtual", choices=["split", "clean"], default="split")
    ap.add_argument("--reps", type=int, default=2)
    ap.add_argument("--temperature", type=float, default=0.0)
    ap.add_argument("--out", default="vb_2img.json")
    args = ap.parse_args()
    VMODE = args.virtual
    system = load_system(args.system)
    jobs = [(c, rep) for c in vb.CASES for rep in range(args.reps)]
    results = await asyncio.gather(*[run_case(system, c, args.temperature) for c, _ in jobs])
    rows, prim, idok, lat = [], 0, 0, []
    per_primary = {}
    for (c, rep), (sc, raw) in zip(jobs, results):
        rows.append({"case": c["name"], "rep": rep, "score": sc, "raw": raw})
        prim += sc["primary_pass"]; idok += sc["id_set_ok"]; lat.append(sc["latency_s"])
        per_primary.setdefault(c["name"], []).append(sc["primary_pass"])
        print(f"{c['name']:12} rep{rep} {'PASS' if sc['primary_pass'] else 'fail'} "
              f"| ids rep={sc['rep_ids']} gt={sc['gt_ids']} id_ok={int(sc['id_set_ok'])} "
              f"rot_ok={int(sc['rot_ok'])} shift_ok={int(sc['shift_ok'])} conf={sc['confidence']} "
              f"lat={sc['latency_s']}s | {sc['reported']}")
    n = len(jobs)
    pc = {k: round(sum(v)/len(v), 2) for k, v in per_primary.items()}
    print(f"\n[{VMODE}] PRIMARY-fault acc = {prim/n*100:.1f}%   ID-set acc = {idok/n*100:.1f}%   "
          f"avg latency = {sum(lat)/len(lat):.2f}s (min {min(lat)}, max {max(lat)})")
    print("per-case primary:", pc)
    json.dump({"mode": VMODE, "primary_acc": prim/n, "id_acc": idok/n,
               "avg_latency": sum(lat)/len(lat), "per_case": pc, "rows": rows},
              open(args.out, "w", encoding="utf-8"), ensure_ascii=False, indent=2)

asyncio.run(main())
