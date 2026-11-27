"""
parallel_verify_test.py — does splitting one verify into N concurrent per-piece VLM
calls (and merging) beat a single full-step call on wall-clock? Tests the "split across
agents, merge on return" idea on a real capture, with the cached static system.

Each per-piece call still sees the WHOLE image + full coord list (so it can judge position
relative to the rest of the build) but is told to report ONLY one id. We measure:
  - single full call: latency + verdict
  - N parallel per-piece calls: wall-clock (= slowest call) + per-call latency + merged verdict
and the extra cost (image is re-sent per call; only the static system is cached).

Run from server/ with the venv:
  .venv/Scripts/python.exe parallel_verify_test.py uploads/1780782952_metacam_crop.jpg 2
"""
import asyncio
import base64
import sys
import time

from openai import AsyncOpenAI

import server

MODEL = "anthropic/claude-sonnet-4.6"
aclient = AsyncOpenAI(api_key=server.OPENROUTER_API_KEY,
                      base_url="https://openrouter.ai/api/v1")


def coord_list_for(step):
    return "\n".join(
        f"id={p.get('id')} name={p.get('name')} coord=("
        f"{', '.join(f'{c:.4f}' for c in p.get('coord', []))})"
        for p in server.get_step_coordinates(step)
    ) or "(no coordinates provided)"


def instr_for(step):
    sd = server.rag_module.query_by_step(step)
    return sd.get("document", f"Step {step}.") if sd else f"Step {step}."


async def call(static_system, data_text, img_b64):
    content = [
        {"type": "image_url", "image_url": {"url": f"data:image/jpeg;base64,{img_b64}"}},
        {"type": "text", "text": data_text},
    ]
    messages = [
        {"role": "system",
         "content": [{"type": "text", "text": static_system, "cache_control": {"type": "ephemeral"}}]},
        {"role": "user", "content": content},
    ]
    t0 = time.time()
    resp = await aclient.chat.completions.create(
        model=MODEL, messages=messages, max_tokens=1536, temperature=0.0)
    dt = time.time() - t0
    parsed = server.parse_json_response(resp.choices[0].message.content)
    return dt, parsed, resp.usage


async def main():
    img_path = sys.argv[1] if len(sys.argv) > 1 else "uploads/1780782952_metacam_crop.jpg"
    step = int(sys.argv[2]) if len(sys.argv) > 2 else 2
    img_b64 = base64.b64encode(open(img_path, "rb").read()).decode()
    static_system = server.build_static_placement_system()
    coord_list = coord_list_for(step)
    instr = instr_for(step)
    pieces = server.get_step_coordinates(step)
    print(f"model={MODEL} image={img_path} step={step} pieces={len(pieces)}\n")

    # Prime the prompt cache once so both variants start warm (fair comparison).
    await call(static_system, server.build_step_data_block(step, instr, coord_list, "verify placement"), img_b64)

    # --- Single full call ---
    dt, parsed, u = await call(
        static_system, server.build_step_data_block(step, instr, coord_list, "verify placement"), img_b64)
    wp = [w.get("piece_id") for w in (parsed.get("wrong_pieces") or []) if isinstance(w, dict)]
    print(f"[single ] lat={dt:.2f}s  prompt_tok={u.prompt_tokens} comp_tok={u.completion_tokens} "
          f"| conf={parsed.get('confidence')} wrong={wp} missing={parsed.get('missing_pieces')}")

    # --- N parallel per-piece calls ---
    def piece_block(p):
        return (
            f"Current step: Step {step}.\nStep instructions:\n{instr}\n\n"
            f"Full piece coordinate list (for context — judge position RELATIVE to these):\n{coord_list}\n\n"
            f"Task: Verify ONLY piece id={p.get('id')} ({p.get('name')}). If it is misplaced or "
            f"misrotated put it in wrong_pieces; if it is entirely absent put it in missing_pieces; "
            f"otherwise leave both empty. Ignore every other piece.")
    t0 = time.time()
    results = await asyncio.gather(*[call(static_system, piece_block(p), img_b64) for p in pieces])
    wall = time.time() - t0

    merged_wrong, merged_missing, confs, comp_sum, prompt_sum = [], [], [], 0, 0
    for (dt_i, parsed_i, u_i), p in zip(results, pieces):
        wp_i = [w.get("piece_id") for w in (parsed_i.get("wrong_pieces") or []) if isinstance(w, dict)]
        merged_wrong += wp_i
        merged_missing += (parsed_i.get("missing_pieces") or [])
        confs.append(parsed_i.get("confidence"))
        comp_sum += u_i.completion_tokens
        prompt_sum += u_i.prompt_tokens
        print(f"   piece id={p.get('id')}: lat={dt_i:.2f}s comp_tok={u_i.completion_tokens} "
              f"conf={parsed_i.get('confidence')} wrong={wp_i} missing={parsed_i.get('missing_pieces')}")
    print(f"[parallel] WALL={wall:.2f}s (slowest of {len(pieces)})  "
          f"total prompt_tok={prompt_sum} total comp_tok={comp_sum} "
          f"| merged wrong={merged_wrong} missing={merged_missing} confs={confs}")


if __name__ == "__main__":
    asyncio.run(main())
