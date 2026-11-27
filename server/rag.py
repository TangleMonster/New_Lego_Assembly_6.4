"""
rag.py — per-step instruction store (plain JSON) for the LEGO Assembly Server.

Responsibilities:
  - Load instructions_store/<collection>.json into memory (one file per model)
  - Query step data by step number (EXACT id lookup) + the shared orientation frame

History: this used to be a ChromaDB "RAG", but the instruction path never did
semantic retrieval — every read is an exact lookup by step id
(query_by_step -> get(ids=["step_N"])). So it is really a per-model key/value
store. It now reads plain JSON, dropping the chromadb + sentence-transformers
dependencies (and their torch/embedding-model download).

The public API is unchanged (query_by_step / get_orientation_frame /
set_active_model / rag_status / clear_rag / import_rag_store / _ensure_client /
_get_collection), and _get_collection() returns an object exposing the tiny
subset of the old Collection API the writer scripts use (.get/.add/.delete/
.count/.name), so update_instructions*.py keep working unchanged — they just
rewrite the JSON file instead of a ChromaDB collection.

Migrate an existing ChromaDB store with:  python export_rag_to_json.py
"""

import json
import os
from collections import OrderedDict
from typing import Optional

# ─────────────────────── Config ───────────────────────

# Absolute (not relative): a relative path resolves against the CWD at first use,
# not this file's location — running the server from the wrong directory used to
# silently create an empty store elsewhere.
STORE_DIR       = os.path.join(os.path.dirname(os.path.abspath(__file__)), "instructions_store")
COLLECTION_NAME = "lego_assembly"

# The shared front/back/left/right framing is stored once under this id (not a
# step) and prepended to each step's instructions at query time.
ORIENTATION_ID  = "orientation_frame"


# ─────────────────────── JSON-backed collection ───────────────────────

class _JsonCollection:
    """A minimal, file-backed stand-in for the sliver of the ChromaDB Collection
    API this project uses: .get(ids, include) / .add / .delete / .count / .name.

    Records are {id: {"document": str, "metadata": dict}}, persisted to one JSON
    file. No embeddings — every read here is an exact id lookup, never semantic.
    """

    def __init__(self, name: str, path: str):
        self.name = name
        self._path = path
        self._records: "OrderedDict[str, dict]" = OrderedDict()
        self._load()

    def _load(self):
        if not os.path.isfile(self._path):
            return
        with open(self._path, "r", encoding="utf-8") as f:
            data = json.load(f)
        for rec in data.get("records", []):
            self._records[rec["id"]] = {
                "document": rec.get("document", "") or "",
                "metadata": rec.get("metadata", {}) or {},
            }

    def _save(self):
        os.makedirs(os.path.dirname(self._path), exist_ok=True)
        records = [{"id": i, "document": r["document"], "metadata": r["metadata"]}
                   for i, r in self._records.items()]
        with open(self._path, "w", encoding="utf-8") as f:
            json.dump({"name": self.name, "records": records}, f,
                      ensure_ascii=False, indent=2)

    # -- ChromaDB-compatible surface (only what callers use) ----------------

    def get(self, ids=None, include=None):
        """Mirror chromadb Collection.get: returns {"ids", ["documents"], ["metadatas"]}.
        `include` selects which extra fields come back (ids are always present);
        include=[] returns ids only. Unknown ids are silently skipped, matching
        chromadb — so callers can `if not result["ids"]: return None`."""
        if include is None:
            include = ["documents", "metadatas"]
        selected = (list(self._records) if ids is None
                    else [i for i in ids if i in self._records])
        out = {"ids": selected}
        if "documents" in include:
            out["documents"] = [self._records[i]["document"] for i in selected]
        if "metadatas" in include:
            out["metadatas"] = [dict(self._records[i]["metadata"]) for i in selected]
        return out

    def add(self, ids, documents, metadatas):
        for i, d, m in zip(ids, documents, metadatas):
            self._records[i] = {"document": d or "", "metadata": dict(m or {})}
        self._save()

    def delete(self, ids):
        for i in ids:
            self._records.pop(i, None)
        self._save()

    def count(self):
        return len(self._records)


# ─────────────────────── JSON-backed client ───────────────────────

class _JsonClient:
    """Stands in for chromadb.PersistentClient for the read-only introspection
    server._rag_provenance does: list_collections() -> names, get_collection(name)."""

    def list_collections(self):
        if not os.path.isdir(STORE_DIR):
            return []
        return sorted(f[:-5] for f in os.listdir(STORE_DIR) if f.endswith(".json"))

    def get_collection(self, name):
        return _get_collection(name)


# ─────────────────────── Singleton (model-aware) ───────────────────────
#
# Collections are cached by NAME so switching models is cheap and every reader
# routes through the ACTIVE collection. Like the old ChromaDB path, a re-import
# by a separate process needs a server restart to be seen (the cached object is
# not invalidated on external file writes).

_client: Optional[_JsonClient] = None
_collections: "dict[str, _JsonCollection]" = {}
_active_name: str = COLLECTION_NAME


def _collection_path(name: str) -> str:
    return os.path.join(STORE_DIR, f"{name}.json")


def _model_collection_name(model_id: Optional[str]) -> str:
    """Collection name for a model id. Default/None/'car_easy' → 'lego_assembly'."""
    if model_id in (None, "", "car_easy"):
        return COLLECTION_NAME
    return f"{COLLECTION_NAME}_{model_id}"


def set_active_model(model_id: Optional[str]) -> str:
    """Select which model's instruction collection subsequent queries use.
    Returns the active collection name (lazy — file opened on first access)."""
    global _active_name
    _active_name = _model_collection_name(model_id)
    return _active_name


def _ensure_client() -> _JsonClient:
    global _client
    if _client is None:
        _client = _JsonClient()
    return _client


def _get_collection(name: Optional[str] = None) -> _JsonCollection:
    """The collection named `name`, or the active model's collection if omitted."""
    name = name or _active_name
    col = _collections.get(name)
    if col is None:
        col = _JsonCollection(name, _collection_path(name))
        _collections[name] = col
    return col


# ─────────────────────── Import ───────────────────────

def _parts_from_added(parts_added: list) -> tuple:
    """
    Convert rag_store's structured `parts_added` into the canonical `parts` list
    [{color, name, part_id, quantity}] plus a human "Parts:" line for the document.
    Mirrors the schema produced by update_instructions.py so both import paths agree.
    """
    parts, segments = [], []
    for p in parts_added or []:
        color    = (p.get("color") or "").strip()
        name     = (p.get("lego_name") or "").strip()
        part_id  = (p.get("part_id") or "").strip()
        quantity = int(p.get("quantity") or 1)
        parts.append({"color": color, "name": name,
                      "part_id": part_id, "quantity": quantity})
        pid = f" ({part_id})" if part_id else ""
        piece = "piece" if quantity == 1 else "pieces"
        segments.append(f"{color} {name}{pid}, {quantity} {piece}".strip())
    return parts, "; ".join(segments)


def import_rag_store(json_path: str) -> dict:
    """
    Load rag_store.json (produced by lego_tool/rag_builder.py) into the store,
    writing the SAME clean schema as update_instructions.py:
        document = "Step N.\\nParts: <parts line>.\\nInstruction: <description>"
        metadata = {step_num, parts (JSON list), instruction}
    Pre-existing entries for the imported steps are deleted first so no stale
    (old-schema) metadata key survives.

    Returns: {"imported": N, "skipped": N}
    """
    collection = _get_collection()

    with open(json_path, "r", encoding="utf-8") as f:
        store = json.load(f)

    steps = store.get("steps", {})
    ids, documents, metadatas = [], [], []
    skipped = 0

    for step_key, step_data in steps.items():
        step_num = step_data.get("step_number") or int(step_key)

        # Skip entries that only have an error and no description
        if "error" in step_data and not step_data.get("action"):
            skipped += 1
            continue

        parts, parts_line = _parts_from_added(step_data.get("parts_added", []))

        # The descriptive (placement) text — everything but the parts list.
        instruction = " ".join(filter(None, [
            step_data.get("action", ""),
            step_data.get("placement_location", ""),
            step_data.get("orientation", ""),
            step_data.get("connection", ""),
            step_data.get("result_description", ""),
            step_data.get("verification_check", ""),
        ])).strip()

        parts_sentence = f"Parts: {parts_line}.\n" if parts_line else ""
        document = f"Step {step_num}.\n{parts_sentence}Instruction: {instruction}"

        metadata = {
            "step_num":    int(step_num),
            "parts":       json.dumps(parts, ensure_ascii=False),
            "instruction": instruction,
        }

        ids.append(f"step_{step_num}")
        documents.append(document)
        metadatas.append(metadata)

    if ids:
        # Delete first so a merging add can't keep old-schema keys.
        collection.delete(ids=ids)
        collection.add(ids=ids, documents=documents, metadatas=metadatas)

    print(f"[RAG] Imported {len(ids)} steps, skipped {skipped}")
    return {"imported": len(ids), "skipped": skipped}


# ─────────────────────── Query ───────────────────────

def query_by_step(step_num: int) -> Optional[dict]:
    """Exact lookup by step number. Returns metadata dict (+ 'document') or None."""
    collection = _get_collection()
    result = collection.get(
        ids=[f"step_{step_num}"],
        include=["metadatas", "documents"],
    )
    if not result["ids"]:
        return None
    meta = result["metadatas"][0]
    meta["document"] = result["documents"][0]
    return meta


def get_orientation_frame() -> str:
    """Return the shared orientation-frame text, or '' if not stored."""
    collection = _get_collection()
    result = collection.get(ids=[ORIENTATION_ID], include=["documents"])
    if not result["ids"]:
        return ""
    return result["documents"][0] or ""


# ─────────────────────── Status ───────────────────────

def rag_status() -> dict:
    try:
        col = _get_collection()
        step_count = sum(1 for i in col.get(include=[])["ids"]
                         if i.startswith("step_"))
        return {"loaded": step_count > 0, "step_count": step_count,
                "db_path": STORE_DIR}
    except Exception as e:
        return {"loaded": False, "step_count": 0, "error": str(e)}


def clear_rag() -> dict:
    try:
        col = _get_collection()
        all_ids = col.get()["ids"]
        if all_ids:
            col.delete(ids=all_ids)
        return {"ok": True, "deleted": len(all_ids)}
    except Exception as e:
        return {"ok": False, "error": str(e)}
