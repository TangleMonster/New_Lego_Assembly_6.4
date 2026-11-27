"""
On-device (Quest 3) ASR latency SIMULATION by throttling this PC's CPU.

We cannot run the headset's real stack (no CUDA on Adreno; on-device Whisper = ARM
NEON CPU or Hexagon NPU). So we approximate the Quest 3 CPU budget on this i5-13400F:
  * cpu_threads=4  -> ~ the core budget a Quest app realistically gets (OS/compositor
    /tracking reserve the rest of the 8 cores).
  * affinity to the 4 E-cores (Gracemont, logical 12-15) -> weaker per-core, closer to
    Quest's Cortex-A performance cores than this chip's 4.6 GHz P-cores.
Both are still OPTIMISTIC vs Quest (x86+AVX2/VNNI > ARM NEON per clock; no mobile
thermal throttling here). A scaling factor is applied in the write-up.

Runs faster-whisper int8/beam1 (the CPU production config) on a fixed FSC slice.
"""
import csv, os, sys, time, statistics

HERE = os.path.dirname(os.path.abspath(__file__))
FSC = os.path.join(HERE, "asr_data", "fluent_speech_commands_dataset")
MODELS = ["tiny.en", "base.en", "small.en"]
N_CLIPS = 40
P_CORES = list(range(0, 12))     # 6 P-cores x2 HT
E_CORES = list(range(12, 16))    # 4 E-cores


def load_clips(n):
    rows = list(csv.DictReader(open(os.path.join(FSC, "data", "test_data.csv"), encoding="utf-8")))
    step = max(1, len(rows) // n)
    picked = rows[::step][:n]
    return [(os.path.join(FSC, r["path"].replace("/", os.sep))) for r in picked]


def set_affinity(cores, label):
    try:
        import psutil
        psutil.Process().cpu_affinity(cores)
        print(f"  affinity set -> {label} (cpus {cores})", flush=True)
        return True
    except Exception as e:
        print(f"  affinity NOT set ({label}): {e}", flush=True)
        return False


def bench(model_name, clips, cpu_threads):
    from faster_whisper import WhisperModel
    m = WhisperModel(model_name, device="cpu", compute_type="int8", cpu_threads=cpu_threads)
    lats, audio_tot, infer_tot = [], 0.0, 0.0
    import wave
    for p in clips:
        with wave.open(p, "rb") as wf:
            a = wf.getnframes() / float(wf.getframerate())
        t0 = time.perf_counter()
        segs, _ = m.transcribe(p, language="en", beam_size=1)
        _ = "".join(s.text for s in segs)
        dt = time.perf_counter() - t0
        lats.append(dt); audio_tot += a; infer_tot += dt
    del m
    lats.sort()
    n = len(lats)
    return {
        "p50_ms": round(lats[int(0.50 * (n - 1))] * 1000),
        "p95_ms": round(lats[int(0.95 * (n - 1))] * 1000),
        "mean_ms": round(sum(lats) / n * 1000),
        "rtf": round(infer_tot / audio_tot, 3),
    }


def main():
    variant = sys.argv[1] if len(sys.argv) > 1 else "pcore"  # pcore | ecore
    clips = load_clips(N_CLIPS)
    print(f"[sim] {len(clips)} FSC clips, cpu_threads=4, variant={variant}", flush=True)
    if variant == "ecore":
        set_affinity(E_CORES, "4 E-cores (Quest-closer)")
    else:
        set_affinity(P_CORES, "P-cores (strong, optimistic)")
    print(f"{'model':<12} {'p50ms':>7} {'p95ms':>7} {'meanms':>7} {'RTF':>6}", flush=True)
    print("-" * 42, flush=True)
    for mn in MODELS:
        r = bench(mn, clips, cpu_threads=4)
        print(f"{mn:<12} {r['p50_ms']:>7} {r['p95_ms']:>7} {r['mean_ms']:>7} {r['rtf']:>6}", flush=True)


if __name__ == "__main__":
    main()
