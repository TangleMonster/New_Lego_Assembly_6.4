#!/usr/bin/env python3
"""Pre-seed the HuggingFace model cache so the shipped server never downloads at a participant's site.

Downloads the EXACT models server.py loads at runtime, into an HF_HOME cache dir that the launcher
scripts point the server at (start_server.bat/.command set HF_HOME=<pkg>/hf_cache):
  * faster-whisper base.en   - voice transcription. Every package pins WHISPER_DEVICE=cpu +
                               WHISPER_MODEL=base.en in .env (2026-07-17 decision - no adaptive/GPU
                               variant), so this is the one model the server can ever load.
(all-MiniLM-L6-v2 is GONE: rag.py is plain-JSON now - no embedding model, no chromadb.)

Run it with a Python that already has the server deps installed (e.g. server/.venv). build_package.py calls
it automatically. Standalone:  python prefetch_models.py --hf-home dist/lego_server_package/hf_cache
"""
import argparse
import os
import sys


def main() -> int:
    ap = argparse.ArgumentParser(description="Pre-seed the HF cache for the Lego VLM server package.")
    ap.add_argument("--hf-home", required=True, help="target HF_HOME cache dir to seed")
    ap.add_argument("--whisper", default="base.en", help="faster-whisper model to pre-download (default base.en = the packages' pinned model)")
    ap.add_argument("--also-small", action="store_true", help="also fetch small.en (if a deployment pins WHISPER_MODEL=small.en)")
    args = ap.parse_args()

    hf = os.path.abspath(args.hf_home)
    os.makedirs(hf, exist_ok=True)
    # HF_HOME is the single canonical cache both faster-whisper and modern sentence-transformers honor
    # (both go through huggingface_hub). Set ONLY this so prefetch and runtime look in the same place.
    os.environ["HF_HOME"] = hf
    # Downloads go to huggingface.co by default (works on this build machine). If a machine CAN'T reach it,
    # run with  HF_ENDPOINT=https://hf-mirror.com  to route through the China mirror - huggingface_hub honors it.
    # (Only the build machine needs Hub access; the shipped package reads the seeded cache, no endpoint needed.)
    print(f"[prefetch] HF_HOME = {hf}")
    if os.environ.get("HF_ENDPOINT"):
        print(f"[prefetch] HF_ENDPOINT = {os.environ['HF_ENDPOINT']}")

    # whisper - faster-whisper. Constructing WhisperModel downloads the CTranslate2 model into HF_HOME.
    wanted = [args.whisper] + (["small.en"] if args.also_small and args.whisper != "small.en" else [])
    try:
        from faster_whisper import WhisperModel
        for m in wanted:
            print(f"[prefetch] faster-whisper {m} ...")
            WhisperModel(m, device="cpu", compute_type="int8")
    except Exception as e:
        print(f"[prefetch] ERROR fetching whisper {wanted}: {e}")
        return 1

    print(f"[prefetch] done - cache seeded at {hf}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
