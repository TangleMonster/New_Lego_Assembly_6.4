"""
export_instructions_unity.py — bake the per-step instruction store into a clean,
Unity-friendly JSON per model, dropped into the Unity project's Resources so the
Step-Summary panel can resolve instructions ON-DEVICE (no per-step round-trip).

The server keeps its own copy (instructions_store/*.json) to build VLM chat/verify
prompts; this is a MIRROR for the display panel only.

Reads  server/instructions_store/<collection>.json  (the plain-JSON store; parts
and substeps are double-encoded JSON strings there, as ChromaDB required scalar
metadata). Writes  unity/Assets/Resources/Instructions/<serverModelId>.json  with
real nested arrays (Unity uses Newtonsoft, so nested objects parse fine):

    {
      "model": "car_easy",
      "orientation": "…shared frame…",
      "steps": [
        {"step": 1, "document": "…", "instruction": "…",
         "parts": [{"color","name","part_id","quantity"}],
         "substeps": [{"node","instruction","parts_line","parts":[…]}]}
      ]
    }

The C# LocalInstructionStore.Resolve(step, sub) replays the SAME logic as the
server's GET /instructions/{step}?sub=<node> against this file.

Run (any interpreter, no chromadb needed):
    python export_instructions_unity.py
"""
import hashlib
import json
import os

HERE       = os.path.dirname(os.path.abspath(__file__))
STORE_DIR  = os.path.join(HERE, "instructions_store")
UNITY_ROOT = os.path.abspath(os.path.join(HERE, "..", "unity", "Assets"))
UNITY_DIR  = os.path.join(UNITY_ROOT, "Resources", "Instructions")

COLLECTION_PREFIX = "lego_assembly"


def collection_to_model_id(collection: str) -> str:
    """Inverse of rag._model_collection_name: 'lego_assembly' -> 'car_easy',
    'lego_assembly_<id>' -> '<id>'."""
    if collection == COLLECTION_PREFIX:
        return "car_easy"
    if collection.startswith(COLLECTION_PREFIX + "_"):
        return collection[len(COLLECTION_PREFIX) + 1:]
    return collection


def _loads(s, default):
    if not s:
        return default
    try:
        return json.loads(s)
    except (json.JSONDecodeError, TypeError):
        return default


def build_model_doc(store_path: str) -> dict:
    with open(store_path, "r", encoding="utf-8") as f:
        store = json.load(f)

    orientation = ""
    steps = []
    for rec in store.get("records", []):
        rid = rec.get("id", "")
        if rid == "orientation_frame":
            orientation = rec.get("document", "") or ""
            continue
        if not rid.startswith("step_"):
            continue
        meta = rec.get("metadata", {}) or {}
        try:
            step_num = int(meta.get("step_num") or int(rid.split("_", 1)[1]))
        except (ValueError, IndexError):
            continue
        steps.append({
            "step":        step_num,
            "document":    rec.get("document", "") or "",
            "instruction": meta.get("instruction", "") or "",
            "parts":       _loads(meta.get("parts"), []),
            "substeps":    _loads(meta.get("substeps"), []),
        })

    steps.sort(key=lambda s: s["step"])
    model_id = collection_to_model_id(store.get("name") or
                                      os.path.splitext(os.path.basename(store_path))[0])
    with open(store_path, "rb") as f:
        src_md5 = hashlib.md5(f.read()).hexdigest()
    # Provenance so a stale baked file is diagnosable on-device (LocalInstructionStore logs it): the
    # source-store md5 changes whenever any step text changes, so it flags a forgotten re-export.
    generated = {
        "source":     os.path.basename(store_path),
        "source_md5": src_md5,
        "steps":      len(steps),
        "substeps":   sum(len(s["substeps"]) for s in steps),
    }
    return {"model": model_id, "orientation": orientation, "generated": generated, "steps": steps}


def main():
    if not os.path.isdir(STORE_DIR):
        raise SystemExit(f"No store dir: {STORE_DIR} (run export_rag_to_json.py first)")
    # Skip gracefully on a server-only machine (no Unity project) so auto-chaining from the instruction
    # loader can't litter a deploy PC with stray Assets/ dirs — there you rebuild the APK from the dev box.
    if not os.path.isdir(UNITY_ROOT):
        raise SystemExit(f"Unity project not found at {UNITY_ROOT} — skipping mirror export "
                         f"(rebuild the APK from the dev machine instead).")
    os.makedirs(UNITY_DIR, exist_ok=True)

    written = 0
    for fn in sorted(os.listdir(STORE_DIR)):
        if not fn.endswith(".json"):
            continue
        doc = build_model_doc(os.path.join(STORE_DIR, fn))
        out_path = os.path.join(UNITY_DIR, f"{doc['model']}.json")
        with open(out_path, "w", encoding="utf-8") as f:
            json.dump(doc, f, ensure_ascii=False, indent=2)
        n_sub = sum(len(s["substeps"]) for s in doc["steps"])
        print(f"  {doc['model']}: {len(doc['steps'])} steps, {n_sub} substeps, "
              f"orientation {len(doc['orientation'])} chars -> {out_path}")
        written += 1
    print(f"Wrote {written} model file(s) to {UNITY_DIR}")


if __name__ == "__main__":
    main()
