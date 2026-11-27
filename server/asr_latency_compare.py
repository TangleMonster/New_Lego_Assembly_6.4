#!/usr/bin/env python3
"""
CPU-vs-GPU latency comparison for the ASR benchmark.

Reads the two latency-pass summary.json files (device=cpu int8 and device=cuda
float16, both beam=1 on the SAME FSC subset/seed) and emits a per-model
p50/p95 + speedup table. Validates the "move /transcribe to the idle GPU"
recommendation with measured numbers.

Usage: .venv/Scripts/python.exe asr_latency_compare.py <cpu_dir> <gpu_dir>
       (defaults to the known run dirs under eval_logs/)
"""
import json
import os
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
LOGS = os.path.join(HERE, "eval_logs")
CPU_DIR = os.path.join(LOGS, "asr_bench_20260702_192651_latency")
GPU_DIR = os.path.join(LOGS, "asr_bench_gpu_latency")

# accuracy (authoritative beam=5 GPU pass) for the FSC WER column
ACC_DIR = os.path.join(LOGS, "asr_bench_20260702_182003_accuracy")
ACC_MULTI = os.path.join(LOGS, "asr_bench_multilingual_ref")


def rows_by_model(d, ds="fsc"):
    obj = json.load(open(os.path.join(d, "summary.json"), encoding="utf-8"))
    return {r["model"]: r for r in obj["results"] if r["ds"] == ds}


def main():
    cpu_dir = sys.argv[1] if len(sys.argv) > 1 else CPU_DIR
    gpu_dir = sys.argv[2] if len(sys.argv) > 2 else GPU_DIR
    cpu = rows_by_model(cpu_dir)
    gpu = rows_by_model(gpu_dir)
    acc = {}
    for d in (ACC_DIR, ACC_MULTI):
        if os.path.isfile(os.path.join(d, "summary.json")):
            acc.update(rows_by_model(d))

    models = [m for m in gpu if m in cpu]
    # order by GPU p50
    models.sort(key=lambda m: gpu[m]["lat_p50_ms"])

    out = []
    out.append("# ASR latency — CPU vs GPU (same FSC-250 subset, beam=1)\n")
    out.append("CPU = device=cpu int8 (current production config). "
               "GPU = device=cuda float16 (idle RTX 3080). WER from the beam=5 accuracy pass.\n")
    out.append("| model | FSC WER% | CPU p50 ms | GPU p50 ms | speedup | CPU p95 | GPU p95 |")
    out.append("|---|---|---|---|---|---|---|")
    for m in models:
        c50, g50 = cpu[m]["lat_p50_ms"], gpu[m]["lat_p50_ms"]
        c95, g95 = cpu[m]["lat_p95_ms"], gpu[m]["lat_p95_ms"]
        wer = acc.get(m, {}).get("wer")
        werf = f"{wer*100:.2f}" if wer is not None else "-"
        spd = f"{c50/g50:.1f}x" if g50 else "-"
        tag = " ← prod" if m == "small" else (" ← rec" if m == "small.en" else "")
        out.append(f"| {m}{tag} | {werf} | {c50:.0f} | {g50:.0f} | {spd} | {c95:.0f} | {g95:.0f} |")
    txt = "\n".join(out) + "\n"
    with open(os.path.join(LOGS, "asr_latency_cpu_vs_gpu.md"), "w", encoding="utf-8") as f:
        f.write(txt)
    print(txt)
    print(f"[report] wrote {os.path.join(LOGS, 'asr_latency_cpu_vs_gpu.md')}")


if __name__ == "__main__":
    main()
