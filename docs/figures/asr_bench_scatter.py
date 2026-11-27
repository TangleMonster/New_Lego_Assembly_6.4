"""ASR model selection figure: FSC WER vs p50 latency (CPU int8 vs GPU float16).

Data source: server/eval_logs/asr_results.md + asr_latency_cpu_vs_gpu.md
(asr_bench.py, seed=1234, FSC official test subset, accuracy pass = GPU
float16 beam=5, latency passes = CPU int8 beam=1 / GPU float16 beam=1).

Run:  python asr_bench_scatter.py   ->  asr_bench_scatter.{pdf,png}
"""
import matplotlib.pyplot as plt
import matplotlib as mpl

# model: (FSC WER %, CPU p50 ms, GPU p50 ms or None)
DATA = {
    "tiny.en":          (6.06,  454, 127),
    "base.en":          (4.33,  831, 144),
    "distil-small.en":  (5.55, 2032, 162),
    "small":            (2.90, 2258, 194),
    "small.en":         (2.54, 2215, 195),
    "distil-medium.en": (3.46, 4989, 220),
    "medium.en":        (2.08, 5991, 299),
    "Vosk small-en":    (9.53,  842, None),
}

DEPLOYED = "base.en"          # shipped config: base.en on CPU
CPU_PARETO = ["tiny.en", "base.en", "small.en", "medium.en"]

C_CPU = "#1f77b4"
C_GPU = "#e8862c"
C_VOSK = "#8a8a8a"

# per-label text offsets (points) for the CPU markers, tuned against overlaps
LABEL_OFF = {
    "tiny.en":          (-4, -13),
    "base.en":          (7, 4),
    "distil-small.en":  (5, 5),
    "small":            (6, 3),
    "small.en":         (-2, -14),
    "distil-medium.en": (-20, 6),
    "medium.en":        (-14, 7),
    "Vosk small-en":    (-62, -3),
}

mpl.rcParams.update({
    "font.size": 8.5,
    "axes.labelsize": 9,
    "axes.linewidth": 0.8,
    "xtick.labelsize": 8,
    "ytick.labelsize": 8,
    "legend.fontsize": 7,
    "pdf.fonttype": 42,   # embed TrueType for camera-ready
})

fig, ax = plt.subplots(figsize=(5.6, 3.6), dpi=300)

# CPU -> GPU connector lines (same model, faster device)
for name, (wer, cpu, gpu) in DATA.items():
    if gpu is not None:
        ax.plot([cpu, gpu], [wer, wer], color="0.82", lw=0.7, zorder=1)

# CPU Pareto frontier
px = [DATA[m][1] for m in CPU_PARETO]
py = [DATA[m][0] for m in CPU_PARETO]
ax.plot(px, py, ls="--", lw=0.9, color=C_CPU, alpha=0.45, zorder=2)

for name, (wer, cpu, gpu) in DATA.items():
    is_vosk = name.startswith("Vosk")
    color = C_VOSK if is_vosk else C_CPU
    marker = "s" if is_vosk else "o"
    ax.scatter(cpu, wer, s=30, marker=marker, color=color, zorder=3,
               edgecolors="white", linewidths=0.5)
    if gpu is not None:
        ax.scatter(gpu, wer, s=26, marker="^", color=C_GPU, zorder=3,
                   edgecolors="white", linewidths=0.5)
    dx, dy = LABEL_OFF[name]
    ax.annotate(name, (cpu, wer), textcoords="offset points", xytext=(dx, dy),
                fontsize=7.5, color="0.25", zorder=4)

# highlight deployed config
dw, dc, _ = DATA[DEPLOYED]
ax.scatter(dc, dw, s=150, marker="o", facecolors="none",
           edgecolors="#2ca02c", linewidths=1.4, zorder=5)

ax.set_xscale("log")
ax.set_xticks([100, 200, 500, 1000, 2000, 5000])
ax.get_xaxis().set_major_formatter(mpl.ticker.ScalarFormatter())
ax.set_xlim(95, 9000)
ax.set_ylim(0, 10.5)
ax.set_xlabel("Median transcription latency, p50 (ms)")
ax.set_ylabel("Word error rate on FSC (%)")
ax.grid(True, which="both", color="0.92", lw=0.5)
ax.set_axisbelow(True)
for spine in ("top", "right"):
    ax.spines[spine].set_visible(False)

handles = [
    plt.Line2D([], [], marker="o", ls="none", color=C_CPU, markersize=4.5,
               label="Whisper, CPU int8"),
    plt.Line2D([], [], marker="^", ls="none", color=C_GPU, markersize=4.5,
               label="Whisper, GPU float16"),
    plt.Line2D([], [], marker="s", ls="none", color=C_VOSK, markersize=4.5,
               label="Vosk, CPU"),
    plt.Line2D([], [], ls="--", color=C_CPU, alpha=0.45, label="CPU"),
    plt.Line2D([], [], marker="o", ls="none", markerfacecolor="none",
               markeredgecolor="#2ca02c", markeredgewidth=1.2, markersize=6.5,
               label="deployed config (base.en, CPU)"),
]
leg = ax.legend(handles=handles, loc="upper right", frameon=True, fontsize=6.5,
                handletextpad=0.4, handlelength=1.4, borderpad=0.45,
                labelspacing=0.35)
leg.get_frame().set_edgecolor("0.75")
leg.get_frame().set_linewidth(0.6)

fig.tight_layout(pad=0.3)
fig.savefig("asr_bench_scatter.pdf")
fig.savefig("asr_bench_scatter.png")
print("wrote asr_bench_scatter.{pdf,png}")
