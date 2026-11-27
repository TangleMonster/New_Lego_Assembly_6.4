#!/usr/bin/env python3
"""
Combine asr_bench.py run outputs into ONE decision table.

Reads every summary.json under the given dirs (default: all eval_logs/asr_bench_*),
buckets by pass, and merges per model:
  * accuracy passes -> FSC WER%/CER%, GSC kwHit%/wordAcc%   (device=cuda)
  * latency  pass   -> FSC CPU p50/p95 ms, RTF              (device=cpu int8 beam1)

Emits a markdown table (stdout + eval_logs/asr_results.md) sorted by FSC WER,
and flags the production model + the accuracy/latency knee.

Usage:  .venv/Scripts/python.exe asr_report.py [dir ...]
"""
import glob
import json
import os
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
LOGS = os.path.join(HERE, "eval_logs")
PROD_MODEL = "small"  # current server.py default (multilingual)


def load(dirs):
    acc, lat = {}, {}   # model -> {ds -> row}
    for d in dirs:
        sp = os.path.join(d, "summary.json")
        if not os.path.isfile(sp):
            continue
        obj = json.load(open(sp, encoding="utf-8"))
        pas = obj.get("meta", {}).get("pass")
        if pas == "latency":
            tgt = lat
        elif pas == "accuracy":
            tgt = acc
        else:
            continue  # ignore pilot / sanity runs
        for r in obj.get("results", []):
            tgt.setdefault(r["model"], {})[r["ds"]] = r
    return acc, lat


def main():
    dirs = sys.argv[1:] or sorted(glob.glob(os.path.join(LOGS, "asr_bench_*")) +
                                  glob.glob(os.path.join(LOGS, "asr_bench_multilingual_ref")))
    acc, lat = load(dirs)
    models = sorted(set(acc) | set(lat))

    rows = []
    for m in models:
        fsc = acc.get(m, {}).get("fsc", {})
        gsc = acc.get(m, {}).get("gsc", {})
        lfsc = lat.get(m, {}).get("fsc", {})
        rows.append({
            "model": m,
            "fsc_wer": fsc.get("wer"),
            "fsc_cer": fsc.get("cer"),
            "gsc_kwhit": gsc.get("kw_hit"),
            "cpu_p50": lfsc.get("lat_p50_ms"),
            "cpu_p95": lfsc.get("lat_p95_ms"),
            "cpu_rtf": lfsc.get("rtf"),
        })
    # sort by FSC WER (None last)
    rows.sort(key=lambda r: (r["fsc_wer"] is None, r["fsc_wer"] if r["fsc_wer"] is not None else 1e9))

    def fmt(v, s):
        return (s.format(v) if v is not None else "  -  ")

    out = []
    out.append("# ASR model benchmark — combined results\n")
    out.append("English-only; FSC=Fluent Speech Commands test (phrases, read WER), "
               "GSC=Google Speech Commands test (isolated words, read kwHit).")
    out.append("Accuracy: GPU float16 beam=5. Latency: CPU int8 beam=1 (production config), FSC.\n")
    out.append("| model | FSC WER% | FSC CER% | GSC kwHit% | CPU p50 ms | CPU p95 ms | CPU RTF |")
    out.append("|---|---|---|---|---|---|---|")
    for r in rows:
        tag = ""
        if r["model"] == PROD_MODEL:
            tag = " ← current prod (multi)"
        elif r["model"] == "small.en":
            tag = " ← recommended (knee)"
        out.append("| {}{} | {} | {} | {} | {} | {} | {} |".format(
            r["model"], tag,
            fmt(r["fsc_wer"] and r["fsc_wer"] * 100, "{:.2f}"),
            fmt(r["fsc_cer"] and r["fsc_cer"] * 100, "{:.2f}"),
            fmt(r["gsc_kwhit"] and r["gsc_kwhit"] * 100, "{:.2f}"),
            fmt(r["cpu_p50"], "{:.0f}"),
            fmt(r["cpu_p95"], "{:.0f}"),
            fmt(r["cpu_rtf"], "{:.3f}"),
        ))
    txt = "\n".join(out) + "\n"
    with open(os.path.join(LOGS, "asr_results.md"), "w", encoding="utf-8") as f:
        f.write(txt)
    print(txt)
    print(f"[report] wrote {os.path.join(LOGS, 'asr_results.md')}")


if __name__ == "__main__":
    main()
