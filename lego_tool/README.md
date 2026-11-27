# LEGO Assembly Steps Converter

Converts a BrickLink Studio `.dae` export **+ the Studio `.io` project file** into a
Unity-ready `.glb`. The `.io` is the source of truth for the step structure, the
build order, the BrickLink item numbers and the colour names — so the result
preserves Studio's steps exactly and needs no instruction PDF.

## Generated GLB Structure

```
LEGO_60399_Car                 ← root node = model name from the .io
├── step_1
│   └── 65202_Black            ← {itemNo}_{ColorName}, world-space TRS
├── step_2
│   ├── 3710_Orange_1          ← duplicate name → _N by build/install order
│   └── 3710_Orange_2          ← shared mesh with 3710_Orange_1
├── step_3
│   ├── 85984_Lime_1
│   └── 3829c01_Light Gray
...
└── step_21
    ├── 11209_Black_1 … 11209_Black_4
```

**Key features:**
- **Studio steps preserved** — parsed from `model.ldr` inside the `.io` (`STEP`/`ROTSTEP`)
- **Leaf nodes named `itemNo_ColorName`**; only duplicates get a `_N` suffix, numbered by install order
- **Size control** — set the model's longest side in metres, or metres-per-LDU directly
- Same part_id instances share one Mesh (GPU-instancing friendly)
- Each part node carries the correct world-space transform (translation / rotation / scale)
- Material colours extracted automatically from the DAE

> The legacy DAE + instruction-PDF path is still available via `convert()` for older inputs.

---

## Installation

```bash
# Requires Python 3.9+
pip install -r requirements.txt
```

---

## Usage 1: Web Interface (Recommended)

```bash
cd lego_tool
python app.py
# Open browser → http://localhost:5000
```

Upload `.dae` + `.io`, set the model size → click Convert → download `.glb`

---

## Usage 2: Command Line

```bash
python converter.py  <model.dae>  <model.io>  <output.glb>  [model_size_metres]

# Example — fit the longest side to 0.25 m
python converter.py LEGO_60399_Car.dae LEGO_60399_Car.io car_steps.glb 0.25
```

---

## Usage 3: Python API

```python
from converter import convert_io

convert_io(
    dae_path='LEGO_60399_Car.dae',
    io_path='LEGO_60399_Car.io',
    output_path='car_steps.glb',
    scene_name=None,     # None → root node = model name from the .io
    model_size=0.25,     # longest side in metres (overrides `scale`)
    scale=0.04,          # metres per LDU when model_size is None
                         #   0.04   = legacy display size
                         #   0.0004 = real LEGO (1 LDU = 0.4 mm) for AR
)
```

---

## Studio Export Settings

You need **both** files from the same Studio project:
1. The project file itself — `File → Save As` → `.io`
2. The geometry — `File → Export As → Collada (.dae)`, default settings (Y-up, LDU units)

---

## Using in Unity

1. Drag the `.glb` file into the Unity Project window
2. The scene hierarchy is restored as `model_name / step_N / itemNo_ColorName`
3. Control visibility per step in C# scripts:

```csharp
// Show up to step N
void ShowUpToStep(Transform root, int targetStep) {
    for (int i = 0; i < root.childCount; i++) {
        var step = root.GetChild(i);
        step.gameObject.SetActive(i < targetStep);
    }
}
```

---

## Item numbers & colour names

- **Colour name** comes from `ldraw_colors.json` (LDraw colour code → name),
  generated from Studio's `data/StudioColorDefinition.txt`. Regenerate it if you
  add custom colours.
- **Item number** defaults to the LDraw part id in the `.io` (e.g. `3040b`). To
  force a specific BrickLink number for a part, pass an override map to
  `studio_io.parse_io(io_path, itemno_overrides={'3829c01': '3829'})`.

---

## File Structure

```
lego_tool/
├── app.py             ← Flask web server
├── converter.py       ← DAE → mesh/geometry + GLB builder (naming, size control)
├── studio_io.py       ← Parses the Studio .io/.ldr → authoritative step structure
├── ldraw_colors.json  ← LDraw colour code → colour name (bundled)
├── requirements.txt
├── README.md
├── templates/
│   └── index.html     ← Web interface
├── uploads/           ← Temporary uploads (auto-cleaned)
└── outputs/           ← Generated GLBs (auto-cleaned after 1 hour)
```
