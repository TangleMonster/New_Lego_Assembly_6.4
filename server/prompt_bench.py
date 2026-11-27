"""
prompt_bench.py — empirical A/B harness for the placement-verification SYSTEM prompt.

Reuses the EXACT production prompt-building path (server templates + coordinates.json
+ RAG instructions + orientation frame) so a measured prompt is byte-for-byte what a
live verify would send. For each (prompt, image, step) it makes a real OpenRouter call
to the production model and records:
  - text tokens of the static template (the "fewer tokens" headline)
  - API usage: prompt_tokens / completion_tokens (+ cache fields when present)
  - wall-clock latency
  - the parsed verdict (wrong_pieces ids/coords/rotation, missing, confidence, is_complete)

Candidate prompts are *.txt files in --prompts-dir, each a template using the same
{step_num} {instructions} {coord_list} placeholders. The literal label BASELINE uses
server.PLACEMENT_VERIFICATION_PROMPT_TEMPLATE.

Usage (run with the server venv, from server/):
  .venv/Scripts/python.exe prompt_bench.py \
      --cases "uploads/1781101944_metacam_crop.jpg:2,uploads/1780782952_metacam_crop.jpg:2" \
      --prompts BASELINE \
      --reps 1 --temperature 0 --out bench_baseline.json
"""
import argparse
import base64
import json
import os
import time

from openai import OpenAI

import server  # faithful: templates, coords, rag, parse_json_response, _with_orientation
import rag as rag_module

MODEL = "anthropic/claude-sonnet-4.6"

client = OpenAI(
    api_key=os.environ["OPENROUTER_API_KEY"],
    base_url="https://openrouter.ai/api/v1",
)

try:
    import tiktoken
    _enc = tiktoken.get_encoding("cl100k_base")
    def ntok(s: str) -> int:
        return len(_enc.encode(s))
except Exception:
    def ntok(s: str) -> int:
        return round(len(s) / 4)


def coord_list_for(step: int) -> str:
    pieces = server.get_step_coordinates(step)
    return "\n".join(
        f"id={p.get('id')} name={p.get('name')} coord=("
        f"{', '.join(f'{c:.4f}' for c in p.get('coord', []))})"
        for p in pieces
    ) or "(no coordinates provided)"


def instructions_for(step: int) -> str:
    step_data = rag_module.query_by_step(step)
    instr = step_data.get("document", f"Step {step} instructions.") if step_data else f"Step {step}."
    return server._with_orientation(instr)


def build_system(template: str, step: int) -> str:
    return template.format(
        step_num=step,
        instructions=instructions_for(step),
        coord_list=coord_list_for(step),
    )


def load_prompts(spec: str, prompts_dir: str) -> dict[str, str]:
    """spec is comma-separated labels: BASELINE or a *.txt filename (without dir)."""
    out = {}
    for label in [s.strip() for s in spec.split(",") if s.strip()]:
        if label == "BASELINE":
            out["BASELINE"] = server.PLACEMENT_VERIFICATION_PROMPT_TEMPLATE
        else:
            path = label if os.path.isabs(label) else os.path.join(prompts_dir, label)
            with open(path, "r", encoding="utf-8") as f:
                out[os.path.splitext(os.path.basename(label))[0]] = f.read()
    return out


def run_one(template: str, img_bytes: bytes, step: int, user_text: str,
            temperature: float, max_tokens: int, cache: bool):
    system = build_system(template, step)
    b64 = base64.b64encode(img_bytes).decode()
    content = [
        {"type": "image_url", "image_url": {"url": f"data:image/jpeg;base64,{b64}"}},
        {"type": "text", "text": user_text},
    ]
    if cache:
        # Split the static rules (cacheable) from the per-step tail so the big
        # prefix can be served from Anthropic's prompt cache across steps/users.
        marker = "\n\nStep "  # everything before the first per-step line is static
        idx = system.find(marker)
        prefix, suffix = (system[:idx], system[idx:]) if idx > 0 else (system, "")
        sys_content = [{"type": "text", "text": prefix, "cache_control": {"type": "ephemeral"}}]
        if suffix:
            sys_content.append({"type": "text", "text": suffix})
        messages = [{"role": "system", "content": sys_content},
                    {"role": "user", "content": content}]
    else:
        messages = [{"role": "system", "content": system},
                    {"role": "user", "content": content}]

    t0 = time.time()
    resp = client.chat.completions.create(
        model=MODEL, messages=messages, max_tokens=max_tokens, temperature=temperature,
    )
    dt = time.time() - t0
    raw = resp.choices[0].message.content
    parsed = server.parse_json_response(raw)
    u = resp.usage
    cache_read = getattr(getattr(u, "prompt_tokens_details", None), "cached_tokens", None)
    return {
        "latency_s": round(dt, 2),
        "prompt_tokens": u.prompt_tokens,
        "completion_tokens": u.completion_tokens,
        "cached_tokens": cache_read,
        "system_text_tokens": ntok(system),
        "verdict": summarize(parsed),
        "raw": raw,
    }


def summarize(p: dict) -> dict:
    wp = p.get("wrong_pieces", []) or []
    return {
        "is_complete": p.get("is_complete"),
        "confidence": p.get("confidence"),
        "wrong_ids": [w.get("piece_id") for w in wp if isinstance(w, dict)],
        "wrong_coords": [w.get("wrong_coord") for w in wp if isinstance(w, dict)],
        "rotations": [w.get("rotation_error_deg") for w in wp if isinstance(w, dict)],
        "missing": p.get("missing_pieces", []),
        "n_wrong": len(wp),
        "feedback_len_words": len((p.get("feedback") or "").split()),
    }


def main():
    global MODEL
    ap = argparse.ArgumentParser()
    ap.add_argument("--cases", required=True, help="img:step,img:step")
    ap.add_argument("--prompts", default="BASELINE")
    ap.add_argument("--prompts-dir", default="bench_prompts")
    ap.add_argument("--reps", type=int, default=1)
    ap.add_argument("--temperature", type=float, default=0.0)
    ap.add_argument("--max-tokens", type=int, default=2048)
    ap.add_argument("--user-text", default="verify placement")
    ap.add_argument("--cache", action="store_true")
    ap.add_argument("--model", default=MODEL, help="OpenRouter model slug")
    ap.add_argument("--out", default="bench_out.json")
    args = ap.parse_args()

    MODEL = args.model
    print(f"model = {MODEL}")

    cases = []
    for c in args.cases.split(","):
        path, step = c.rsplit(":", 1)
        cases.append((path.strip(), int(step)))
    prompts = load_prompts(args.prompts, args.prompts_dir)

    results = []
    for label, template in prompts.items():
        for img_path, step in cases:
            with open(img_path, "rb") as f:
                img = f.read()
            for rep in range(args.reps):
                try:
                    r = run_one(template, img, step, args.user_text,
                                args.temperature, args.max_tokens, args.cache)
                except Exception as e:
                    r = {"error": str(e)}
                row = {"prompt": label, "image": os.path.basename(img_path),
                       "step": step, "rep": rep, **r}
                results.append(row)
                v = r.get("verdict", {})
                print(f"[{label:14}] {os.path.basename(img_path):28} step{step} rep{rep} "
                      f"| sys_tok={r.get('system_text_tokens'):>5} "
                      f"prompt_tok={r.get('prompt_tokens'):>6} comp_tok={r.get('completion_tokens'):>4} "
                      f"cache={r.get('cached_tokens')} lat={r.get('latency_s')}s "
                      f"| done={v.get('is_complete')} conf={v.get('confidence')} "
                      f"wrong={v.get('wrong_ids')} miss={v.get('missing')}")
                if "error" in r:
                    print("    ERROR:", r["error"])

    with open(args.out, "w", encoding="utf-8") as f:
        json.dump(results, f, ensure_ascii=False, indent=2)
    print(f"\nWrote {len(results)} rows → {args.out}")


if __name__ == "__main__":
    main()
