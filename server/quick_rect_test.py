"""Best-of-both test: image1 = clean TOP-DOWN Unity virtual render (with IDs),
image2 = the PHYSICAL car cropped from the ArUco-RECTIFIED top-down view (zoomed).
Both top-down (angle-matched) AND zoomed. Cases with a rectified image: 136/659/720."""
import asyncio, base64, os
from PIL import Image
from openai import AsyncOpenAI
import server, verify_bench as vb

aclient = AsyncOpenAI(api_key=server.OPENROUTER_API_KEY, base_url="https://openrouter.ai/api/v1")
RECT, CLEAN = "_artifacts/rect", "_artifacts/clean"
SYS = open("verify_prompts/cand_audit_2img_v2.txt", encoding="utf-8").read()
o = server.rag_module.get_orientation_frame()
SYS = SYS.replace("{ORIENTATION}", ("ORIENTATION FRAME:\n" + o) if o else "")

# physical-car box (fraction of the rectified WxH) per case
PBOX = {"136_step2": (0.55, 0.32, 0.82, 0.70), "659_step3": (0.49, 0.36, 0.78, 0.72),
        "720_step4": (0.53, 0.33, 0.80, 0.72)}
TS = {"136_step2": "1781534136", "659_step3": "1781534659", "720_step4": "1781534720"}


def rect_phys(case):
    im = Image.open(f"{RECT}/{TS[case['name']]}_rect.jpg").convert("RGB")
    W, H = im.size
    x0, y0, x1, y1 = PBOX[case["name"]]
    c = im.crop((int(W*x0), int(H*y0), int(W*x1), int(H*y1)))
    c = c.resize((c.width*2, c.height*2), Image.LANCZOS)
    p = f"_artifacts/rect/{TS[case['name']]}_phys.jpg"; c.save(p, quality=92); return p


def b64(p): return base64.b64encode(open(p, "rb").read()).decode()


async def run(case):
    v = f"{CLEAN}/step{case['step']}_labeled.png"
    p = rect_phys(case)
    instr = server.rag_module.query_by_step(case["step"]); instr = instr.get("document","") if instr else ""
    coords = vb.coord_list_str(case["pieces"])
    data = (f"Current step: Step {case['step']}.\nStep instructions:\n{instr}\n\n"
            f"Piece coordinate list (id, name, correct center):\n{coords}\n\n"
            f"Image 1 = VIRTUAL TARGET: a crisp TOP-DOWN render of the correct build (floating IDs + gizmo; front = steering-wheel end).\n"
            f"Image 2 = PHYSICAL BUILD: a TOP-DOWN rectified view of the real bricks (same overhead angle as image 1).\n"
            f"Task: verify placement.")
    content = [
        {"type":"text","text":"Image 1 (VIRTUAL TARGET, top-down):"},
        {"type":"image_url","image_url":{"url":f"data:image/png;base64,{b64(v)}"}},
        {"type":"text","text":"Image 2 (PHYSICAL BUILD, top-down):"},
        {"type":"image_url","image_url":{"url":f"data:image/jpeg;base64,{b64(p)}"}},
        {"type":"text","text":data}]
    msgs=[{"role":"system","content":[{"type":"text","text":SYS,"cache_control":{"type":"ephemeral"}}]},
         {"role":"user","content":content}]
    r=await aclient.chat.completions.create(model=vb.MODEL,messages=msgs,max_tokens=1536,temperature=0.0)
    sc=vb.score_case(case, server.parse_json_response(r.choices[0].message.content))
    print(f"{case['name']:12} {'PASS' if sc['primary_pass'] else 'fail'} | id_ok={int(sc['id_set_ok'])} "
          f"rot_ok={int(sc['rot_ok'])} shift_ok={int(sc['shift_ok'])} gt={sc['gt_ids']} rep={sc['rep_ids']} "
          f"conf={sc['confidence']} | {sc['reported']}")


async def main():
    cases=[c for c in vb.CASES if c["name"] in TS]
    await asyncio.gather(*[run(c) for c in cases for _ in range(2)])

asyncio.run(main())
