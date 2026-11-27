"""
export_rag_to_json.py — ONE-TIME migration: dump the live ChromaDB instruction
store to plain JSON files under instructions_store/, in the exact shape the new
JSON-backed rag.py reads back. Run once while chromadb is still installed:

    .venv/Scripts/python.exe export_rag_to_json.py

Captures whatever the DB actually holds (regardless of which authoring script
wrote it: update_instructions_from_csv.py, update_instructions.py, or
import_rag_store), so no data is lost to a re-derive. After this, rag.py no
longer needs chromadb/sentence-transformers.
"""
import json
import os

import chromadb

DB_PATH = os.path.join(os.path.dirname(os.path.abspath(__file__)), "rag_db")
OUT_DIR = os.path.join(os.path.dirname(os.path.abspath(__file__)), "instructions_store")


def _coll_name(c):
    return c if isinstance(c, str) else getattr(c, "name", str(c))


def _sort_key(rec):
    rid = rec["id"]
    if rid.startswith("step_"):
        try:
            return (0, int(rid.split("_", 1)[1]))
        except ValueError:
            return (1, 0)
    return (2, 0)   # orientation_frame and any other non-step ids last


def main():
    os.makedirs(OUT_DIR, exist_ok=True)
    client = chromadb.PersistentClient(path=DB_PATH)
    cols = client.list_collections()
    print(f"Found {len(cols)} collection(s) in {DB_PATH}")
    for col in cols:
        name = _coll_name(col)
        c = client.get_collection(name)
        data = c.get(include=["documents", "metadatas"])
        ids = data["ids"]
        docs = data.get("documents") or [""] * len(ids)
        metas = data.get("metadatas") or [{}] * len(ids)
        records = [{"id": i, "document": d or "", "metadata": m or {}}
                   for i, d, m in zip(ids, docs, metas)]
        records.sort(key=_sort_key)
        out_path = os.path.join(OUT_DIR, f"{name}.json")
        with open(out_path, "w", encoding="utf-8") as f:
            json.dump({"name": name, "records": records}, f, ensure_ascii=False, indent=2)
        steps = sum(1 for r in records if r["id"].startswith("step_"))
        print(f"  {name}: {len(records)} records ({steps} steps) -> {out_path}")


if __name__ == "__main__":
    main()
