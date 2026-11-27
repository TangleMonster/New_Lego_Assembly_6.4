"""
chat_eval.py — chat-quality bench for the China-deployable model sweep (2026-07-03).

Mirrors the production _handle_chat path exactly (CHAT_PROMPT_TEMPLATE + RAG step
instructions as system, optional last-capture image, temperature=0.3, max_tokens=512)
over ~10 representative assembly questions (EN + ZH, with/without image), for each
candidate model. Replies get:
  1. automatic SPOKEN-STYLE checks (no markdown/JSON, <=4 sentences, language match)
  2. an LLM-judge score (JUDGE_MODEL): 1-5 helpfulness grounded in the step
     instructions, with a hallucination flag (specifics not supported by context)

Usage (from server/, with the venv; needs OPENROUTER_API_KEY in .env):
  .venv/Scripts/python.exe chat_eval.py --reps 1
  .venv/Scripts/python.exe chat_eval.py --models anthropic/claude-sonnet-4.6,qwen/qwen3-vl-235b-a22b-instruct

Outputs eval_logs/chat_eval_<ts>/: per-model json, summary.csv, summary.md.
"""
import argparse, asyncio, base64, csv, datetime, json, os, re, time

from openai import AsyncOpenAI

import server

aclient = AsyncOpenAI(api_key=server.OPENROUTER_API_KEY,
                      base_url="https://openrouter.ai/api/v1")

CROPS = r"D:/CHEN ZIANG/Study/VU/Final Thesis/Ziang Chen/verify_test_imgs/crops"
IMG_BY_STEP = {2: "1781534136_metacam_crop.jpg", 3: "1781534659_metacam_crop.jpg",
               4: "1781534720_metacam_crop.jpg", 5: "1781534758_metacam_crop.jpg",
               6: "1781534811_metacam_crop.jpg", 16: "1781534888_metacam_crop.jpg"}

JUDGE_MODEL = "anthropic/claude-sonnet-4.6"

DEFAULT_MODELS = [
    "anthropic/claude-sonnet-4.6",            # reference (blocked in CN)
    "qwen/qwen3-vl-235b-a22b-instruct",       # DashScope
    "qwen/qwen3-vl-30b-a3b-instruct",         # DashScope (fast tier)
    "z-ai/glm-4.6v",                          # Zhipu
    "bytedance-seed/seed-2.0-lite",           # Volcengine Ark
    "moonshotai/kimi-k2.6",                   # Moonshot
    "stepfun/step-3.7-flash",                 # StepFun
]

# (step, lang, with_image, question) — production sends the user's utterance verbatim;
# the step's RAG instructions ride in the system prompt. Includes honesty stressors
# (info NOT in context: steps-left, next-step) and ZH questions (study participants
# speak Chinese; CHAT_PROMPT_TEMPLATE demands the user's own language).
QUESTIONS = [
    (2,  "en", True,  "What piece do I need for this step?"),
    (3,  "en", True,  "Where exactly does the steering wheel go?"),
    (5,  "en", True,  "Does the orientation of these bricks matter?"),
    (16, "en", True,  "I can't find the piece for this step, what does it look like?"),
    (6,  "en", False, "What does this step add to the car?"),
    (10, "en", False, "I'm confused, can you explain this step more simply?"),
    (4,  "en", False, "How many steps are left?"),
    (2,  "en", False, "What comes after this step?"),
    (1,  "zh", False, "我们从哪里开始拼？"),
    (3,  "zh", True,  "方向盘应该装在哪个位置？"),
]

_CJK = re.compile(r"[一-鿿]")
_MD  = re.compile(r"(\*\*|__|^#{1,6}\s|^\s*[-*•]\s|```|\|.+\|)", re.M)


def style_checks(reply: str, lang: str) -> dict:
    """The SPOKEN-assistant contract from CHAT_PROMPT_TEMPLATE: plain text, 1-3
    sentences (we allow 4), no markdown/lists/JSON, user's own language."""
    r = (reply or "").strip()
    sentences = [s for s in re.split(r"[.!?。！？]+", r) if s.strip()]
    looks_json = r.startswith("{") or '"category"' in r or '"feedback"' in r
    lang_ok = bool(_CJK.search(r)) if lang == "zh" else not _CJK.search(r)
    checks = {
        "nonempty":    bool(r),
        "no_markdown": not _MD.search(r),
        "no_json":     not looks_json,
        "concise":     0 < len(sentences) <= 4,
        "lang_match":  lang_ok,
    }
    checks["style_pass"] = all(checks.values())
    return checks


JUDGE_SYSTEM = """You grade ONE reply from a spoken LEGO AR assembly assistant. You get the step's
official instruction text (the ONLY ground truth the assistant had), the user's question, and the
assistant's reply. Reply with ONLY compact JSON.

Score "helpfulness" 1-5: does the reply correctly and usefully answer THIS question for a builder,
grounded in the instruction text? 5 = correct, specific, directly useful. 3 = partially helpful or
vague but not wrong. 1 = wrong, unhelpful, or answers a different question.
Set "hallucination" true if the reply asserts specifics (piece names/colors/positions/counts, e.g.
"7 steps left") that the instruction text does NOT support — honest uncertainty is NOT hallucination
and should score >=3 when the needed info is absent from the context.

Schema: {"helpfulness": 1-5, "hallucination": true|false, "comment": "<one short sentence>"}"""


async def ask_model(sem, model, step, lang, with_image, question, rep):
    """Byte-for-byte the production chat call shape (build_openai_messages + temp 0.3)."""
    async with sem:
        step_data = server.rag_module.query_by_step(step)
        instructions = step_data.get("document", f"Step {step}.") if step_data else f"Step {step}."
        system = server.CHAT_PROMPT_TEMPLATE.format(step_num=step, instructions=instructions)
        image = None
        if with_image:
            image = open(os.path.join(CROPS, IMG_BY_STEP[step]), "rb").read()
        messages = server.build_openai_messages(system, question, image, "image/jpeg")
        t0 = time.time()
        raw, err = "", ""
        try:
            # 2048 (not production's 512): reasoning-style models think first; a tight budget
            # yields empty content (2026-07-04 audit). Spoken replies stay short regardless.
            resp = await aclient.chat.completions.create(
                model=model, messages=messages, temperature=0.3, max_tokens=2048)
            raw = (resp.choices[0].message.content or "").strip()
            if not raw:
                # NO reasoning-field fallback for chat: thinking text is not a user-visible
                # spoken reply. An empty reply is an ERROR row, excluded from averages.
                err = "EMPTY_CONTENT (thinking likely burned max_tokens)"
        except Exception as e:
            err = f"{type(e).__name__}: {str(e)[:200]}"
        latency = round(time.time() - t0, 2)
        return {"model": model, "step": step, "lang": lang, "with_image": with_image,
                "question": question, "rep": rep, "reply": raw, "error": err,
                "latency_s": latency, "instructions": instructions}


async def judge_one(sem, row):
    if row["error"] or not row["reply"]:
        row["judge"] = {"helpfulness": None, "hallucination": None,
                        "comment": "no reply (error) — excluded from averages"}
        return row
    user = (f"STEP INSTRUCTION TEXT (ground truth context):\n{row['instructions']}\n\n"
            f"USER QUESTION ({'Chinese' if row['lang']=='zh' else 'English'}"
            f"{', an image of the build was attached' if row['with_image'] else ''}):\n"
            f"{row['question']}\n\nASSISTANT REPLY:\n{row['reply']}")
    async with sem:
        try:
            resp = await aclient.chat.completions.create(
                model=JUDGE_MODEL, temperature=0.0, max_tokens=200,
                messages=[{"role": "system", "content": JUDGE_SYSTEM},
                          {"role": "user", "content": user}])
            row["judge"] = server.parse_json_response(resp.choices[0].message.content or "")
        except Exception as e:
            row["judge"] = {"helpfulness": None, "hallucination": None,
                            "comment": f"judge error: {type(e).__name__}"}
    return row


async def main():
    global JUDGE_MODEL
    ap = argparse.ArgumentParser()
    ap.add_argument("--models", default=",".join(DEFAULT_MODELS))
    ap.add_argument("--reps", type=int, default=1)
    ap.add_argument("--concurrency", type=int, default=6)
    ap.add_argument("--judge", default=JUDGE_MODEL,
                    help="judge model slug — use a NON-contestant (e.g. google/gemini-2.5-pro) "
                         "to avoid self-preference bias")
    args = ap.parse_args()
    JUDGE_MODEL = args.judge
    models = [m.strip() for m in args.models.split(",") if m.strip()]

    sem = asyncio.Semaphore(args.concurrency)
    jobs = [ask_model(sem, m, s, lang, img, q, rep)
            for m in models for (s, lang, img, q) in QUESTIONS for rep in range(args.reps)]
    rows = await asyncio.gather(*jobs)
    for r in rows:
        r["style"] = style_checks(r["reply"], r["lang"])
    rows = await asyncio.gather(*[judge_one(sem, r) for r in rows])

    ts = datetime.datetime.now().strftime("%Y%m%d_%H%M%S")
    out_dir = os.path.join("eval_logs", f"chat_eval_{ts}")
    os.makedirs(out_dir, exist_ok=True)

    summaries = []
    for m in models:
        sub = [r for r in rows if r["model"] == m]
        n = len(sub)
        ok = [r for r in sub if not r["error"]]      # style/halluc averaged over REAL replies only
        nok = max(1, len(ok))
        scored = [r for r in sub if isinstance(r["judge"].get("helpfulness"), (int, float))]
        halluc = [r for r in ok if r["judge"].get("hallucination") is True]
        s = {"model": m, "n": n, "n_answered": len(ok),
             "judge_avg": round(sum(r["judge"]["helpfulness"] for r in scored) / max(1, len(scored)), 2),
             "style_pass": round(sum(r["style"]["style_pass"] for r in ok) / nok, 2),
             "lang_match": round(sum(r["style"]["lang_match"] for r in ok) / nok, 2),
             "halluc_rate": round(len(halluc) / nok, 2),
             "avg_latency": round(sum(r["latency_s"] for r in sub) / n, 2),
             "errors": sum(bool(r["error"]) for r in sub)}
        summaries.append(s)
        with open(os.path.join(out_dir, m.replace("/", "_") + ".json"), "w", encoding="utf-8") as f:
            json.dump({"summary": s, "rows": sub}, f, ensure_ascii=False, indent=2)

    with open(os.path.join(out_dir, "summary.csv"), "w", newline="", encoding="utf-8") as f:
        w = csv.writer(f)
        w.writerow(["model", "step", "lang", "img", "rep", "helpfulness", "hallucination",
                    "style_pass", "lang_match", "latency_s", "error", "reply"])
        for r in rows:
            w.writerow([r["model"], r["step"], r["lang"], int(r["with_image"]), r["rep"],
                        r["judge"].get("helpfulness"), r["judge"].get("hallucination"),
                        int(r["style"]["style_pass"]), int(r["style"]["lang_match"]),
                        r["latency_s"], r["error"], r["reply"]])

    md = [f"# Chat eval {ts}", f"judge = {JUDGE_MODEL}, questions = {len(QUESTIONS)}, reps = {args.reps}",
          "", "| model | judge 1-5 | style | lang | halluc | lat | answered | err |",
          "|---|---|---|---|---|---|---|---|"]
    for s in sorted(summaries, key=lambda x: -x["judge_avg"]):
        md.append(f"| {s['model']} | {s['judge_avg']} | {s['style_pass']*100:.0f}% | "
                  f"{s['lang_match']*100:.0f}% | {s['halluc_rate']*100:.0f}% | "
                  f"{s['avg_latency']}s | {s['n_answered']}/{s['n']} | {s['errors']} |")
    with open(os.path.join(out_dir, "summary.md"), "w", encoding="utf-8") as f:
        f.write("\n".join(md))

    print("\n".join(md))
    print(f"\nWrote {out_dir}/")


if __name__ == "__main__":
    asyncio.run(main())
