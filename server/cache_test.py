"""
cache_test.py — validate the new cached LEAN placement path end-to-end:
  1. Prompt caching actually engages (cached_tokens > 0 on a repeat call within the TTL).
  2. Moving per-step data to the user turn still yields verdicts equivalent to finalist_lean.

Exercises the REAL production helpers from server.py so this == the live WS path.
Run from server/ with the venv:
  .venv/Scripts/python.exe cache_test.py uploads/1780782952_metacam_crop.jpg 2
"""
import base64
import json
import sys
import time

from openai import OpenAI

import server

MODEL = "anthropic/claude-sonnet-4.6"
client = OpenAI(api_key=server.OPENROUTER_API_KEY, base_url="https://openrouter.ai/api/v1")


def build_messages(step: int, img_bytes: bytes):
    coord_list = "\n".join(
        f"id={p.get('id')} name={p.get('name')} coord=("
        f"{', '.join(f'{c:.4f}' for c in p.get('coord', []))})"
        for p in server.get_step_coordinates(step)
    ) or "(no coordinates provided)"
    step_data = server.rag_module.query_by_step(step)
    instructions = step_data.get("document", f"Step {step}.") if step_data else f"Step {step}."

    static_system = server.build_static_placement_system()
    data_block = server.build_step_data_block(step, instructions, coord_list, "verify placement")
    return server.build_openai_messages_cached(static_system, data_block, img_bytes, "image/jpeg"), static_system


def usage_dict(u):
    d = {"prompt_tokens": u.prompt_tokens, "completion_tokens": u.completion_tokens}
    ptd = getattr(u, "prompt_tokens_details", None)
    if ptd is not None:
        d["cached_tokens"] = getattr(ptd, "cached_tokens", None)
    for k in ("cache_creation_input_tokens", "cache_read_input_tokens", "cost"):
        v = getattr(u, k, None)
        if v is not None:
            d[k] = v
    return d


def main():
    img_path = sys.argv[1] if len(sys.argv) > 1 else "uploads/1780782952_metacam_crop.jpg"
    step = int(sys.argv[2]) if len(sys.argv) > 2 else 2
    img = open(img_path, "rb").read()
    messages, static_system = build_messages(step, img)
    print(f"static system chars={len(static_system)} (cacheable block)")
    print(f"image={img_path} step={step}\n")

    for i in range(3):
        t0 = time.time()
        resp = client.chat.completions.create(
            model=MODEL, messages=messages, max_tokens=1536, temperature=0.0,
        )
        dt = time.time() - t0
        raw = resp.choices[0].message.content
        parsed = server.parse_json_response(raw)
        wp = parsed.get("wrong_pieces", []) or []
        print(f"call {i}: lat={dt:.2f}s usage={usage_dict(resp.usage)}")
        print(f"        verdict: conf={parsed.get('confidence')} "
              f"wrong={[w.get('piece_id') for w in wp if isinstance(w, dict)]} "
              f"missing={parsed.get('missing_pieces')} "
              f"feedback_words={len((parsed.get('feedback') or '').split())}")


if __name__ == "__main__":
    main()
