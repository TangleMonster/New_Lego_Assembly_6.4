"""
merge_participant.py — merge the LOCAL Unity client study log (complete objective
behaviour/perf, uploaded to nowhere because WS died) with the SERVER-side study log
(voice ASR / chat / verify / capture / authoritative nav) into one clean, absolute-time
timeline, split into the two treatment segments, with idle/interruption detection.

Sources
  LOCAL : persistentDataPath/StudyLogs/study_20260705_171817.jsonl  (client, uses `tw` wall-clock)
  SERVER: server/study_logs/participant1.jsonl                       (server `ts` + client scraps)

Merge rule: keep EVERY local line (all client) + only side=="server" lines from the
server file (drop the duplicated, recv_ts-timestamped client scraps).

Each emitted line keeps its original fields plus injected:
  _t   absolute epoch seconds   _src "local"/"server"   _iso local HH:MM:SS.mmm
Output → server/study_logs/participant1_{full,easy,hard}.jsonl + participant1_summary.md
"""
import json, os, re, time, statistics as st
from datetime import datetime
from collections import Counter

HERE   = os.path.dirname(os.path.abspath(__file__))
LOCAL  = r"C:/Users/50669/AppData/LocalLow/DefaultCompany/New_Lego_Assembly_6_4/StudyLogs/study_20260705_171817.jsonl"
SERVER = os.path.join(HERE, "study_logs", "participant1.jsonl")
OUTDIR = os.path.join(HERE, "study_logs")

def parse_tw(s):
    try: return datetime.fromisoformat(s).timestamp()
    except Exception: return datetime.fromisoformat(re.sub(r'(\.\d{6})\d+', r'\1', s)).timestamp()

def E(hhmmss):  # 2026-07-05 local wall-clock -> epoch
    return time.mktime(time.strptime("2026-07-05 " + hhmmss, "%Y-%m-%d %H:%M:%S"))

def iso(t):
    lt = time.localtime(t)
    return time.strftime("%H:%M:%S", lt) + (".%03d" % int((t % 1) * 1000))

# ── load & tag ──
merged = []
n_local = n_srv_keep = n_srv_drop = 0
for l in open(LOCAL, encoding="utf-8"):
    l = l.strip()
    if not l: continue
    try: o = json.loads(l)
    except Exception: continue
    if not o.get("tw"): continue
    o["_t"] = parse_tw(o["tw"]); o["_src"] = "local"; o["_iso"] = iso(o["_t"])
    merged.append(o); n_local += 1
for l in open(SERVER, encoding="utf-8"):
    l = l.strip()
    if not l: continue
    try: o = json.loads(l)
    except Exception: continue
    if o.get("side") != "server":
        n_srv_drop += 1; continue          # drop duplicated client scraps
    o["_t"] = o["ts"]; o["_src"] = "server"; o["_iso"] = iso(o["_t"])
    merged.append(o); n_srv_keep += 1

merged.sort(key=lambda o: o["_t"])

# ── segment windows (server wall-clock) ──
SEGS = {
    "easy": (E("17:35:00"), E("17:45:29")),   # car_easy treatment (ends at car_hard switch)
    "hard": (E("17:45:29"), E("18:34:00")),   # car_hard treatment through device shutdown
}
def ev(o): return o.get("ev", "?")
def seg_events(a, b): return [o for o in merged if a <= o["_t"] < b]

def idle_gaps(evs, thr=15.0):
    """gaps in the LOCAL event stream (head_pose is continuous ~5Hz, so a >thr gap =
    recording interruption: play stall / Link drop, NOT a user pausing)."""
    loc = sorted(o["_t"] for o in evs if o["_src"] == "local")
    gaps = []
    for i in range(1, len(loc)):
        g = loc[i] - loc[i-1]
        if g > thr: gaps.append((loc[i-1], loc[i], g))
    return gaps

def step_progression(evs):
    """authoritative step via server nav/position; returns (list of (t,step), max)."""
    seq = [(o["_t"], o["data"].get("step")) for o in evs
           if o["_src"] == "server" and ev(o) == "nav/position" and o.get("data", {}).get("step") is not None]
    return seq

def longest_dwell(seq):
    """longest time spent before advancing to a new max step (user stuck / thinking)."""
    best = (0, None); mx = -1; t_at = None
    for t, s in seq:
        if s > mx:
            if t_at is not None and t - t_at > best[0]: best = (t - t_at, mx)
            mx = s; t_at = t
    return best

def pct(v, p): v = sorted(v); return v[min(len(v)-1, int(len(v)*p/100))]

lines_out = []
def summarize(name, a, b):
    evs = seg_events(a, b)
    span = b - a
    gaps = idle_gaps(evs)
    interrupt = sum(g for _, _, g in gaps)
    seq = step_progression(evs)
    steps = [s for _, s in seq]
    perf = [o["data"]["fps"] for o in evs if o["_src"] == "local" and ev(o) == "sys/perf"
            and o.get("data", {}).get("fps") is not None]
    def c(name_): return sum(1 for o in evs if ev(o) == name_)
    vu = [o["data"] for o in evs if o["_src"] == "server" and ev(o) == "voice/utterance"]
    chat = [o["data"] for o in evs if o["_src"] == "server" and ev(o) == "chat/reply"]
    verify = [o for o in evs if o["_src"] == "server" and ev(o) == "verify/call"]
    caps = c("capture/metacam")
    dwell, dwell_step = longest_dwell(seq)

    L = lines_out.append
    L(f"\n### {name.upper()}  [{iso(a)}–{iso(b)}]")
    L(f"- events merged: **{len(evs)}**  (local {sum(1 for o in evs if o['_src']=='local')} / server {sum(1 for o in evs if o['_src']=='server')})")
    L(f"- wall-clock span: **{span/60:.1f} min**")
    if gaps:
        L(f"- recording interruptions (>15s local gap): **{len(gaps)}**, total **{interrupt/60:.1f} min** → active ≈ **{(span-interrupt)/60:.1f} min**")
        for s0, s1, g in gaps:
            L(f"    · {iso(s0)} → {iso(s1)}  ({g/60:.1f} min)")
    else:
        L("- recording interruptions (>15s): none — continuous local trace")
    if steps:
        L(f"- step (authoritative nav): start **{steps[0]}** → end **{steps[-1]}**, max reached **{max(steps)}**")
        if dwell > 20: L(f"- longest single-step dwell: **{dwell/60:.1f} min** (stuck after step {dwell_step})")
    if perf:
        L(f"- FPS: median **{st.median(perf):.1f}**  p10 {pct(perf,10):.1f}  p90 {pct(perf,90):.1f}  min {min(perf):.1f}  (n={len(perf)})")
    L(f"- navigation: Next **{c('cmd/NextStepCommand')}** / Prev **{c('cmd/PrevStepCommand')}**  |  recenter {c('cmd/RecenterCommand')}")
    L(f"- interaction: gesture {c('input/gesture')} · controller {c('input/controller')} · voice-trigger {c('input/voice')} · flyin {c('fact/FlyInStarted')} · grab {c('model/grab')}")
    L(f"- head_pose samples: {c('sys/head_pose')}")
    if vu:
        had = sum(1 for d in vu if d.get('command_text'))
        L(f"- voice ASR (server): {len(vu)} utterances, {had} with transcript, intents {dict(Counter(d.get('intent') for d in vu))}")
    cl = [d['latency_ms'] for d in chat if d.get('latency_ms')]
    L(f"- chat replies (server): {len(chat)}" + (f", latency median {st.median(cl):.0f}ms max {max(cl):.0f}ms" if cl else ""))
    L(f"- verify calls (server): {len(verify)}   |   capture/metacam: {caps}")
    return evs

# ── write files ──
os.makedirs(OUTDIR, exist_ok=True)
def dump(path, evs):
    with open(path, "w", encoding="utf-8") as f:
        for o in evs:
            f.write(json.dumps(o, ensure_ascii=False) + "\n")

full = [o for o in merged if E("17:35:00") <= o["_t"] < E("18:34:00")]
dump(os.path.join(OUTDIR, "participant1_full.jsonl"), full)
easy_evs = summarize("easy", *SEGS["easy"]); dump(os.path.join(OUTDIR, "participant1_easy.jsonl"), easy_evs)
hard_evs = summarize("hard", *SEGS["hard"]); dump(os.path.join(OUTDIR, "participant1_hard.jsonl"), hard_evs)

header = [
    "# participant1 — merged study data (local client + server)",
    "",
    f"- **local source**: `{os.path.basename(LOCAL)}` — {n_local} client events",
    f"- **server source**: `participant1.jsonl` — kept {n_srv_keep} server events, dropped {n_srv_drop} duplicate client scraps",
    f"- merged & time-sorted on absolute epoch (local `tw`, server `ts`). Injected fields: `_t` `_src` `_iso`.",
    f"- files: `participant1_full.jsonl` ({len(full)} lines, 17:35–18:34), `participant1_easy.jsonl` ({len(easy_evs)}), `participant1_hard.jsonl` ({len(hard_evs)})",
]
md = "\n".join(header + lines_out) + "\n"
open(os.path.join(OUTDIR, "participant1_summary.md"), "w", encoding="utf-8").write(md)

# ASCII-safe console echo (Windows GBK console)
print(f"local={n_local}  server_kept={n_srv_keep}  server_dropped={n_srv_drop}  merged_full={len(full)}")
print(f"easy_lines={len(easy_evs)}  hard_lines={len(hard_evs)}")
print("wrote: participant1_full.jsonl / _easy.jsonl / _hard.jsonl / _summary.md")
