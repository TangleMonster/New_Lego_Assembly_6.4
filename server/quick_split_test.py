"""Quick probe: does feeding the VIRTUAL and PHYSICAL crops as TWO separate zoomed
images (instead of one far-apart frame) let sonnet-4.6 see the error? Case 3 (720,
step 4): ground truth = id1 (lime) is on the wrong END of the car (front, should be rear)."""
import asyncio, base64, sys
from openai import AsyncOpenAI
import server, verify_bench as vb

aclient = AsyncOpenAI(api_key=server.OPENROUTER_API_KEY, base_url="https://openrouter.ai/api/v1")
CR = vb.CROPS

TWO_IMG_SYS = open("verify_prompts/cand_audit_2img.txt", encoding="utf-8").read()
orient = server.rag_module.get_orientation_frame()
TWO_IMG_SYS = TWO_IMG_SYS.replace("{ORIENTATION}",
    "ORIENTATION FRAME:\n" + orient if orient else "")

def b64(path):
    return base64.b64encode(open(path, "rb").read()).decode()

async def run(step, lpath, rpath, label):
    pieces = vb.C(step, [1,0] if step==3 else None)
    coords = vb.coord_list_str(pieces)
    instr = server.rag_module.query_by_step(step)
    instr = instr.get("document","") if instr else ""
    data = (f"Current step: Step {step}.\nStep instructions:\n{instr}\n\n"
            f"Piece coordinate list (id, name, correct center):\n{coords}\n\n"
            f"Image 1 = VIRTUAL TARGET (correct, carries the floating IDs + gizmo).\n"
            f"Image 2 = PHYSICAL BUILD (the real bricks you are grading).\n"
            f"Task: verify placement.")
    content = [
        {"type":"text","text":"Image 1 (VIRTUAL TARGET):"},
        {"type":"image_url","image_url":{"url":f"data:image/jpeg;base64,{b64(lpath)}"}},
        {"type":"text","text":"Image 2 (PHYSICAL BUILD):"},
        {"type":"image_url","image_url":{"url":f"data:image/jpeg;base64,{b64(rpath)}"}},
        {"type":"text","text":data},
    ]
    msgs=[{"role":"system","content":[{"type":"text","text":TWO_IMG_SYS,"cache_control":{"type":"ephemeral"}}]},
          {"role":"user","content":content}]
    r = await aclient.chat.completions.create(model=vb.MODEL, messages=msgs, max_tokens=1536, temperature=0.0)
    p = server.parse_json_response(r.choices[0].message.content)
    wp = [(w.get("piece_id"), w.get("rotation_error_deg"), w.get("wrong_coord")) for w in (p.get("wrong_pieces") or [])]
    print(f"[{label}] conf={p.get('confidence')} wrong={wp}")
    print("   feedback:", p.get("feedback"))
    print("   checks:", p.get("piece_checks"))

async def main():
    # case 3 (720, step4): gt id1 shifted to wrong end
    await run(4, f"{CR}/ref_720_L.jpg", f"{CR}/real_720_R.jpg", "720_split step4 (gt: id1 wrong end)")

asyncio.run(main())
