"""
dae_writer.py
Emit a *structured* COLLADA (.dae) that Unity imports natively into the required
hierarchy — model_name / step_NN / itemNo_ColorName — with no GLB step.

Strategy: keep the source Studio DAE's geometry/material/effect/image libraries
EXACTLY as-is (so geometry stays indexed and byte-faithful, and colours import in
the DAE's native sRGB which Unity handles correctly), and rewrite ONLY the scene
graph. The camera / light nodes and the flat library_nodes are dropped; each
part's <matrix> + <instance_geometry> is re-homed under its step group.

Notes on Unity's COLLADA importer:
  * It sorts sibling nodes ALPHABETICALLY by name, so steps are zero-padded
    (step_01 … step_21) to keep numeric order — AssemblyStepController reads steps
    by child index.
  * It bakes a (-1,-1,-1)+180° conversion onto the root; that is normal and renders
    correctly, so we leave the model's Y-flip matrix as Studio exported it.
"""

import re
from collections import Counter, defaultdict
from studio_io import parse_io

# one part entry inside <library_nodes>:
#   <node id="Inner-Node-…-N" name="pid_dot_dat">
#     <node name="Inner-Node-…-N">
#       <matrix>…</matrix>
#       <instance_geometry …>…</instance_geometry>
#     </node>
#   </node>
_PART_RE = re.compile(
    r'<node id="Inner-Node-[^"]*?-(\d+)"[^>]*>\s*'
    r'<node[^>]*>\s*'
    r'(<matrix>.*?</matrix>)\s*'
    r'(<instance_geometry.*?</instance_geometry>)\s*'
    r'</node>\s*</node>',
    re.DOTALL)


def _esc(s: str) -> str:
    return (s.replace("&", "&amp;").replace("<", "&lt;")
             .replace(">", "&gt;").replace('"', "&quot;"))


def _dedup_names(parts: list) -> list:
    """itemNo_ColorName, with a build-order _N suffix only on repeats."""
    base = [f"{p['item_no']}_{p['color_name']}" for p in parts]
    total = Counter(base)
    seen = defaultdict(int)
    names = []
    for b in base:
        if total[b] > 1:
            seen[b] += 1
            names.append(f"{b}_{seen[b]}")
        else:
            names.append(b)
    return names


def write_structured_dae(src_dae: str, io_path: str, out_path: str,
                         scale: float = None, model_name: str = None) -> str:
    """
    src_dae : a Studio-exported .dae (geometry source)
    io_path : the matching Studio .io (authoritative steps + itemNo + colour)
    scale   : optional uniform scale baked into the model root matrix
              (None keeps Studio's native Y-flip / unit size)
    """
    raw = open(src_dae, encoding="utf-8", errors="replace").read()

    # extract every part's matrix + instance_geometry in build order
    blocks = {}
    for m in _PART_RE.finditer(raw):
        blocks[int(m.group(1))] = (m.group(2), m.group(3))
    if not blocks:
        raise ValueError("no part nodes found in source DAE (library_nodes layout changed?)")

    studio = parse_io(io_path)
    model_name = model_name or studio["model_name"]
    names = _dedup_names(studio["parts"])

    n_parts = len(studio["parts"])
    missing = [i for i in range(n_parts) if i not in blocks]
    if missing:
        raise ValueError(f".io has {n_parts} parts but DAE is missing indices {missing[:5]}…")

    # model root matrix: Studio's Y-flip, optionally scaled
    if scale:
        s = float(scale)
        root_matrix = f"{s} 0 0 0 0 {-s} 0 0 0 0 {s} 0 0 0 0 1"
    else:
        root_matrix = "1 0 0 0 0 -1 0 0 0 0 1 0 0 0 0 1"

    out = [f'<node id="model_root" name="{_esc(model_name)}">',
           f'<matrix>{root_matrix}</matrix>']
    for si, step in enumerate(studio["steps"], 1):
        out.append(f'<node id="step_{si:02d}" name="step_{si:02d}">')
        for p in step:
            idx = p["index"]
            matrix, igeom = blocks[idx]
            out.append(f'<node id="part_{idx}" name="{_esc(names[idx])}">')
            out.append(matrix)
            out.append(igeom)
            out.append('</node>')
        out.append('</node>')
    out.append('</node>')
    visual_scene = ('<library_visual_scenes>\n<visual_scene id="VisualScene1">\n'
                    + "\n".join(out)
                    + '\n</visual_scene>\n</library_visual_scenes>')

    # keep geometry/material/effect/image libraries; drop camera/light/library_nodes;
    # swap in the structured visual scene.
    doc = raw
    doc = re.sub(r'<library_cameras>.*?</library_cameras>\s*', '', doc, flags=re.DOTALL)
    doc = re.sub(r'<library_lights>.*?</library_lights>\s*', '', doc, flags=re.DOTALL)
    doc = re.sub(r'<library_nodes>.*?</library_nodes>\s*', '', doc, flags=re.DOTALL)
    doc = re.sub(r'<library_visual_scenes>.*?</library_visual_scenes>',
                 lambda _m: visual_scene, doc, flags=re.DOTALL)

    with open(out_path, "w", encoding="utf-8") as f:
        f.write(doc)
    print(f"[DAE] structured → {out_path}")
    print(f"      model '{model_name}': {len(studio['steps'])} steps, {n_parts} parts")
    return out_path


if __name__ == "__main__":
    import sys
    if len(sys.argv) >= 4:
        scale = float(sys.argv[4]) if len(sys.argv) >= 5 else None
        write_structured_dae(sys.argv[1], sys.argv[2], sys.argv[3], scale=scale)
    else:
        print("usage: python dae_writer.py source.dae model.io out.dae [scale]")
