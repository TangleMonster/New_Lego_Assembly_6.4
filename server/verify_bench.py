"""
verify_bench.py — SCORING harness for the placement-verification prompt on the 6
labelled "wrong piece" captures in verify_test_imgs/. Each case is fed through the
EXACT production path (server.build_static_placement_system + build_step_data_block +
build_openai_messages_cached + parse_json_response, anthropic/claude-sonnet-4.6) and
the parsed verdict is scored against the user-supplied ground truth.

Ground truth (user, 2026-06-15), one case per image (timestamp order):
  136 step2  : id0 rotated 90, shifted ~2 studs length + ~1 stud width   (id1 ok)
  659 step3  : id0 (steering wheel) rotated 90 (CW), shifted ~2 studs length
  720 step4  : id1 shifted ~9 studs along length (front->tail)           (id0 ok)
  758 step5  : id0 & id1 BOTH shifted ~9 studs along length
  811 step6  : id0 & id1 BOTH rotated 180 (slope faces the other way)
  888 step16 : id0 & id1 BOTH shifted ~1 stud along length

Coordinate space (coordinates.json): x = width (left-right), y = length (front-back,
+y = front), z = height (more negative = up). ~20 units = 1 stud pitch in x/y.
The user's spoken "z axis" = the car's LENGTH = coordinates.json **y**.

NOTE the case-2 id swap: the floating labels in 659 read id0=steering, id1=lime, which
is the REVERSE of coordinates.json step-3 order (id0=lime, id1=steering). We feed the
image-consistent order so the prompt is tested under non-contradictory data; the
production order mismatch is reported separately to the user.

Usage (from server/, with the venv):
  .venv/Scripts/python.exe verify_bench.py --prompts BASELINE --reps 2 --out vb_baseline.json
  .venv/Scripts/python.exe verify_bench.py --prompts BASELINE,verify_prompts/cand_a.txt --reps 2
"""
import argparse
import asyncio
import base64
import json
import os
import time

from openai import AsyncOpenAI

import server

MODEL = "anthropic/claude-sonnet-4.6"
CROPS = r"D:/CHEN ZIANG/Study/VU/Final Thesis/Ziang Chen/verify_test_imgs/crops"

aclient = AsyncOpenAI(api_key=server.OPENROUTER_API_KEY,
                      base_url="https://openrouter.ai/api/v1")

STUD = 20.0  # coordinate units per stud pitch in x / y


def C(step, ido):
    """Pull coordinates.json pieces for a step; optionally reorder ids (image order)."""
    pieces = server.get_step_coordinates(step)
    by_id = {p["id"]: p for p in pieces}
    if ido is None:
        return pieces
    # ido is the list of original ids in the order they should be re-labelled 0,1,..
    out = []
    for new_id, orig in enumerate(ido):
        p = dict(by_id[orig])
        p["id"] = new_id
        out.append(p)
    return out


# ── Cases: image, step, coord pieces (image-consistent), and ground-truth scoring ──
# gt per case: dict id -> {"rot": 0|90|180, "shift": "none"|"small"|"big", "axis": "y"}
# gt per id: rot (0/90/180), shift (none/tiny/small/big), axis, and which is the
# PRIMARY fault the user cares about identifying ("rot" or "shift"). primary_pass
# (the agreed "piece + fault, tolerant" metric) needs id-set exact AND each piece's
# PRIMARY fault right; the secondary fault is not strictly required.
CASES = [
    {"name": "136_step2", "img": "1781534136_metacam_crop.jpg", "step": 2,
     "pieces": C(2, None),
     "gt": {0: {"rot": 90, "shift": "small", "axis": "y", "primary": "rot"}}},

    {"name": "659_step3", "img": "1781534659_metacam_crop.jpg", "step": 3,
     "pieces": C(3, None),  # coordinates.json now fixed: id0=steering, id1=lime (matches render)
     "gt": {0: {"rot": 90, "shift": "small", "axis": "y", "primary": "rot"}}},

    {"name": "720_step4", "img": "1781534720_metacam_crop.jpg", "step": 4,
     "pieces": C(4, None),
     "gt": {1: {"rot": 0, "shift": "big", "axis": "y", "primary": "shift"}}},

    {"name": "758_step5", "img": "1781534758_metacam_crop.jpg", "step": 5,
     "pieces": C(5, None),
     "gt": {0: {"rot": 0, "shift": "big", "axis": "y", "primary": "shift"},
            1: {"rot": 0, "shift": "big", "axis": "y", "primary": "shift"}}},

    {"name": "811_step6", "img": "1781534811_metacam_crop.jpg", "step": 6,
     "pieces": C(6, None),
     "gt": {0: {"rot": 180, "shift": "none", "axis": "y", "primary": "rot"},
            1: {"rot": 180, "shift": "none", "axis": "y", "primary": "rot"}}},

    {"name": "888_step16", "img": "1781534888_metacam_crop.jpg", "step": 16,
     "pieces": C(16, None),
     "gt": {0: {"rot": 0, "shift": "tiny", "axis": "y", "primary": "shift"},
            1: {"rot": 0, "shift": "tiny", "axis": "y", "primary": "shift"}}},

    # ── 2026-07-04 batch — NEW capture convention: the two cars sit side-by-side with the
    # TAIL pointing screen-RIGHT. gt confirmed by the user: 509/538 = id0 shifted ~1 stud
    # toward the tail (length axis y); 615 = id0 lime slope rotated 180° about the vertical
    # axis (slope face must point to the rear, not the front). Splits regenerated via the
    # blob-gap splitter (see DEV_LOG); crops via cropper.crop_by_paper.
    {"name": "509_step7", "img": "1783140509_metacam_crop.jpg", "step": 7,
     "pieces": C(7, None),
     "gt": {0: {"rot": 0, "shift": "tiny", "axis": "y", "primary": "shift"}}},

    {"name": "538_step7", "img": "1783140538_metacam_crop.jpg", "step": 7,
     "pieces": C(7, None),
     "gt": {0: {"rot": 0, "shift": "tiny", "axis": "y", "primary": "shift"}}},

    {"name": "615_step9", "img": "1783140615_metacam_crop.jpg", "step": 9,
     "pieces": C(9, None),
     "gt": {0: {"rot": 180, "shift": "none", "axis": "y", "primary": "rot"}}},
]


def coord_list_str(pieces):
    return "\n".join(
        f"id={p['id']} name={p['name']} coord=("
        f"{', '.join(f'{c:.4f}' for c in p['coord'])})" for p in pieces
    ) or "(no coordinates)"


def rot_ok(reported, gt_rot):
    r = reported % 360
    if gt_rot == 0:
        return r == 0
    if gt_rot == 180:
        return r == 180
    if gt_rot == 90:
        return r in (90, 270)
    return False


def shift_ok(wrong, correct, axis, kind):
    """Did the reported center move the right AMOUNT along the length(y) axis?"""
    if kind == "none":
        return True  # rotation-only fault; center shift not required
    ai = {"x": 0, "y": 1, "z": 2}[axis]
    try:
        d = abs(float(wrong[ai]) - float(correct[ai]))
    except (TypeError, ValueError, IndexError):
        return False
    if kind == "big":
        return d >= 5 * STUD            # >= ~5 studs (gt ~9)
    if kind == "small":
        return d >= 1.0 * STUD          # >= ~1 stud  (gt ~2, secondary to rotation)
    if kind == "tiny":
        return d >= 0.4 * STUD          # >= ~0.4 stud (gt ~1) — very lenient
    return False


def score_case(case, parsed):
    gt = case["gt"]
    wp = [w for w in (parsed.get("wrong_pieces") or []) if isinstance(w, dict)]
    rep_ids = sorted({w.get("piece_id") for w in wp if w.get("piece_id") is not None})
    gt_ids = sorted(gt.keys())
    correct_by_id = {p["id"]: p["coord"] for p in case["pieces"]}

    id_set_ok = rep_ids == gt_ids

    # rotation + shift only judged on the pieces the GT says are wrong
    rep_by_id = {}
    for w in wp:
        rep_by_id.setdefault(w.get("piece_id"), w)
    rot_results, shift_results = {}, {}
    for pid, spec in gt.items():
        w = rep_by_id.get(pid)
        if w is None:
            rot_results[pid] = False
            shift_results[pid] = (spec["shift"] == "none")
            continue
        rot_results[pid] = rot_ok(int(round(float(w.get("rotation_error_deg", 0) or 0))),
                                  spec["rot"])
        shift_results[pid] = shift_ok(w.get("wrong_coord"), correct_by_id.get(pid),
                                      spec["axis"], spec["shift"])
    rot_ok_all = all(rot_results.values())
    shift_ok_all = all(shift_results.values())
    # primary_pass = agreed metric: right pieces + each piece's PRIMARY fault (tolerant)
    primary_results = {}
    for pid, spec in gt.items():
        primary_results[pid] = rot_results[pid] if spec["primary"] == "rot" else shift_results[pid]
    primary_pass = id_set_ok and all(primary_results.values())
    case_pass = id_set_ok and rot_ok_all and shift_ok_all  # strict (all faults)

    # ── PRODUCT metric (2026-06-29): the user-aligned target, not the unwinnable strict one. ──
    # Two changes vs primary_pass: (1) id_recall instead of exact-set equality — finding ALL the
    # truly-wrong pieces counts, even if a symmetric twin is also flagged (over-flag is safe; the
    # animation just shows an extra in-place piece). (2) fault is judged by CLASS, not numeric
    # coordinate: a SHIFT counts as caught when the piece is flagged AND not mislabelled as a
    # rotation (rot≈0) — we drop the impossible stud-accurate wrong_coord from the pass gate.
    gt_id_set, rep_id_set = set(gt_ids), set(rep_ids)
    id_recall = gt_id_set.issubset(rep_id_set)
    extra_ids = sorted(rep_id_set - gt_id_set)
    fault_class = {}
    for pid, spec in gt.items():
        w = rep_by_id.get(pid)
        if w is None:
            fault_class[pid] = False
        elif spec["primary"] == "rot":
            fault_class[pid] = rot_results[pid]                       # quarter-turn must be right
        else:  # shift-primary: caught if flagged and NOT called a rotation (class, not magnitude)
            rep_rot = int(round(float(w.get("rotation_error_deg", 0) or 0))) % 360
            fault_class[pid] = (rep_rot == 0)
    product_pass = id_recall and all(fault_class.values())
    return {
        "rep_ids": rep_ids, "gt_ids": gt_ids,
        "id_set_ok": id_set_ok, "rot_ok": rot_ok_all, "shift_ok": shift_ok_all,
        "rot_detail": rot_results, "shift_detail": shift_results,
        "primary_pass": primary_pass, "case_pass": case_pass,
        "id_recall": id_recall, "extra_ids": extra_ids,
        "fault_class_detail": fault_class, "product_pass": product_pass,
        "confidence": parsed.get("confidence"),
        "reported": [{"id": w.get("piece_id"), "rot": w.get("rotation_error_deg"),
                      "wrong": w.get("wrong_coord")} for w in wp],
    }


def load_system(label):
    if label == "BASELINE":
        return server.build_static_placement_system()
    with open(label, "r", encoding="utf-8") as f:
        txt = f.read()
    # Candidate files may contain the token {ORIENTATION}; replace with the same
    # shared orientation-frame block production injects, so the comparison is fair.
    if "{ORIENTATION}" in txt:
        orient = server.rag_module.get_orientation_frame()
        block = ("ORIENTATION FRAME (how front/back/left/right are defined for this model):\n"
                 + orient) if orient else ""
        txt = txt.replace("{ORIENTATION}", block)
    return txt


IMG_SOURCE = "crop"   # "crop" = production metacam crop; "rect" = ArUco top-down rectified
TS = {"136_step2": "1781534136", "659_step3": "1781534659", "720_step4": "1781534720",
      "758_step5": "1781534758", "811_step6": "1781534811", "888_step16": "1781534888",
      "509_step7": "1783140509", "538_step7": "1783140538", "615_step9": "1783140615"}


async def run_case(system, case, temperature):
    if IMG_SOURCE == "rect":
        rp = f"_artifacts/rect/{TS[case['name']]}_rect.jpg"
        if not os.path.exists(rp):
            return {"primary_pass": False, "id_set_ok": False, "rot_ok": False,
                    "shift_ok": False, "rep_ids": [], "gt_ids": sorted(case["gt"]),
                    "confidence": None, "reported": [], "latency_s": 0,
                    "skipped": True}, "(no rectified image)"
        img = open(rp, "rb").read()
    else:
        img = open(os.path.join(CROPS, case["img"]), "rb").read()
    instr_data = server.rag_module.query_by_step(case["step"])
    instr = instr_data.get("document", f"Step {case['step']}.") if instr_data else f"Step {case['step']}."
    data_block = server.build_step_data_block(
        case["step"], instr, coord_list_str(case["pieces"]), "verify placement")
    messages = server.build_openai_messages_cached(system, data_block, img, "image/jpeg")
    t0 = time.time()
    resp = await aclient.chat.completions.create(
        model=MODEL, messages=messages, max_tokens=1536, temperature=temperature)
    dt = time.time() - t0
    parsed = server.parse_json_response(resp.choices[0].message.content)
    sc = score_case(case, parsed)
    sc["latency_s"] = round(dt, 2)
    return sc, resp.choices[0].message.content


async def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--prompts", default="BASELINE")
    ap.add_argument("--reps", type=int, default=1)
    ap.add_argument("--temperature", type=float, default=0.0)
    ap.add_argument("--img-source", choices=["crop", "rect"], default="crop")
    ap.add_argument("--out", default="vb_out.json")
    args = ap.parse_args()
    global IMG_SOURCE
    IMG_SOURCE = args.img_source

    labels = [s.strip() for s in args.prompts.split(",") if s.strip()]
    all_rows = []
    summary = {}
    for label in labels:
        system = load_system(label)
        # fire every case x rep concurrently
        jobs = [(case, rep) for case in CASES for rep in range(args.reps)]
        results = await asyncio.gather(
            *[run_case(system, case, args.temperature) for case, _ in jobs])
        prim = idok = 0
        lat = []
        per_case = {}
        for (case, rep), (sc, raw) in zip(jobs, results):
            all_rows.append({"prompt": label, "case": case["name"], "rep": rep,
                             "score": sc, "raw": raw})
            prim += sc["primary_pass"]; idok += sc["id_set_ok"]; lat.append(sc.get("latency_s", 0))
            per_case.setdefault(case["name"], []).append(sc["primary_pass"])
            flag = "PASS" if sc["primary_pass"] else "fail"
            print(f"[{label:10}] {case['name']:12} rep{rep} {flag} "
                  f"| ids rep={sc['rep_ids']} gt={sc['gt_ids']} "
                  f"id_ok={int(sc['id_set_ok'])} rot_ok={int(sc['rot_ok'])} "
                  f"shift_ok={int(sc['shift_ok'])} conf={sc['confidence']} lat={sc.get('latency_s')}s "
                  f"| reported={sc['reported']}")
        n = max(1, len(jobs))
        summary[label] = {"primary_acc": round(prim/n, 3), "id_acc": round(idok/n, 3),
                          "avg_latency": round(sum(lat)/len(lat), 2), "n": n,
                          "per_case": {k: round(sum(v) / len(v), 2) for k, v in per_case.items()}}
        print(f"  → {label}: PRIMARY={prim/n*100:.1f}%  ID={idok/n*100:.1f}%  "
              f"avg_lat={sum(lat)/len(lat):.2f}s")
        print(f"     per-case: {summary[label]['per_case']}\n")

    with open(args.out, "w", encoding="utf-8") as f:
        json.dump({"summary": summary, "rows": all_rows}, f, ensure_ascii=False, indent=2)
    print("SUMMARY:", json.dumps(summary, ensure_ascii=False))
    print(f"Wrote {args.out}")


if __name__ == "__main__":
    asyncio.run(main())
