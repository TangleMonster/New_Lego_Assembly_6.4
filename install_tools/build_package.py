#!/usr/bin/env python3
"""Assemble the shippable Lego VLM server package(s) for participant-owned computers.

By DEFAULT this produces TWO platform-specific packages, BOTH CPU-pinned with the base.en whisper model
(2026-07-17 decision: every study machine runs voice on CPU with base.en - no adaptive/GPU variant;
server/.env pins WHISPER_DEVICE=cpu + WHISPER_MODEL=base.en, so start_server never downloads CUDA and
the cache ships exactly one whisper model):
    dist/lego_server_package_windows/      (+ .zip)     - Windows launchers + win adb
    dist/lego_server_package_macos/        (+ .tar.gz)  - macOS launchers + darwin adb (exec bit kept)
Beyond the launchers/adb differences the packages are identical: the server runtime + data, discovery
probe, a PRE-SEEDED HuggingFace model cache (base.en only), an optional bundled APK, and a README
tailored to that one platform.

Pass --combined to instead build the single legacy cross-platform folder (dist/lego_server_package/, with BOTH
launcher sets + both adb binaries in one folder).

This script lives in install_tools/ (repo-tooling, kept out of the repo root); it assembles content from the
REPO ROOT (server/, coordinates, rag_db) plus its OWN sibling launcher scripts. Run it from anywhere — paths
are resolved relative to the script, not the current directory. Needs a machine with the server deps installed
(so the model prefetch can import them), i.e. with server/.venv present:
    python install_tools/build_package.py                  # split build (downloads adb + seeds models - needs internet)
    python install_tools/build_package.py --skip-downloads # assemble code/launchers only (fast, offline; no adb/models)
    python install_tools/build_package.py --no-archive     # split, but leave the folders unzipped/untarred
    python install_tools/build_package.py --combined       # single legacy cross-platform folder instead of split
    python install_tools/build_package.py --combined --tar # ... and also its cross-platform .tar.gz
    python install_tools/build_package.py --whisper small.en # pin a different whisper model into the packages
    python install_tools/build_package.py --no-env          # don't bake the real API keys (ship .env.example only)
    python install_tools/build_package.py --apk build/lego.apk   # bundle the built Quest APK into each package root
                                                                 # (omit to auto-pick the newest *.apk at the REPO ROOT -
                                                                 # deploy_headset finds it by sitting in the SAME folder)

Ship each folder as its archive: the Windows .zip is fine (Windows ignores the Unix exec bit); the macOS one
MUST go as the .tar.gz / a .dmg (a .zip round-trip drops the .command + adb exec bit).
"""
import argparse
import glob
import os
import shutil
import subprocess
import sys
import tarfile
import tempfile
import urllib.request
import zipfile

THIS_DIR = os.path.dirname(os.path.abspath(__file__))   # install_tools/ - this script's own sibling launchers
ROOT = os.path.dirname(THIS_DIR)                         # repo root - server/, coordinates, rag_db, a dropped .apk

# Launcher/diagnostic files (siblings of this script, in install_tools/) copied to the package root.
# ROOT_FILES = everything (legacy --combined). WIN_/MAC_LAUNCHERS = the per-platform subsets for the split build.
ROOT_FILES = [
    "start_server.bat", "start_server.command",
    "deploy_headset.bat", "deploy_headset.command",
    "reconnect_adb.bat",
    "start_session.bat", "start_session.command",
    "end_session.bat", "end_session.command",
    "collect_logs.bat", "collect_logs.command",
    "uninstall.bat", "uninstall.command",
]
WIN_LAUNCHERS = ["start_server.bat", "deploy_headset.bat", "reconnect_adb.bat",
                 "start_session.bat", "end_session.bat", "collect_logs.bat", "uninstall.bat"]
MAC_LAUNCHERS = ["start_server.command", "deploy_headset.command",
                 "start_session.command", "end_session.command", "collect_logs.command", "uninstall.command"]
# The only platform-tools binaries the launchers actually invoke is adb (verified: start_server / deploy_headset
# / collect_logs call adb, nothing else). So each split package ships just adb (+ the two DLLs adb.exe needs on
# Windows) and drops fastboot/etc1tool/... - smaller, and never breaks anything.
WIN_ADB_FILES = ("adb.exe", "AdbWinApi.dll", "AdbWinUsbApi.dll")
MAC_ADB_FILES = ("adb",)

# ONLY the files the running server actually needs - NOT the whole server/*.py glob (that has ~32 dev-only
# bench/eval/generator/sim scripts). Verified against the runtime import graph: server.py imports only
# cropper + rag + study_logging + study_monitor (the /monitor dashboard; it in turn imports only
# study_logging and reads official_step_map_*.csv beside it). study_cli.py is the researcher's
# session-control CLI (stdlib-only). discovery_probe.py is the LAN diagnostic. Excluded as
# dead weight: *_bench/*_eval/*_test/quick_*/gen_*/export_*/update_instructions*/rescore*/rectify/
# composite_clean/accuracy_probe/asr_*/_ondevice_sim/_rebuild_*/make_splits/merge_participant.
RUNTIME_PY = ["server.py", "cropper.py", "rag.py", "study_logging.py", "study_monitor.py", "study_cli.py"]

# adb binaries. Windows adb is COPIED from a local Meta Quest Developer Hub install first (no network - best
# for China, where dl.google.com is slow/blocked). Anything still missing is downloaded with a hard timeout
# (so it never hangs) trying dl.google.com then the googledownloads.cn mirror; a total failure just warns.
MQDH_BIN = r"C:\Program Files\Meta Quest Developer Hub\resources\bin"
DOWNLOAD_TIMEOUT = 25  # seconds per attempt - fail fast instead of hanging on a blocked host
PLATFORM_TOOLS_URLS = {
    "windows": ["https://dl.google.com/android/repository/platform-tools-latest-windows.zip",
                "https://googledownloads.cn/android/repository/platform-tools-latest-windows.zip"],
    "darwin":  ["https://dl.google.com/android/repository/platform-tools-latest-darwin.zip",
                "https://googledownloads.cn/android/repository/platform-tools-latest-darwin.zip"],
}

# ── READMEs ───────────────────────────────────────────────────────────────────────────────────────────────
# WINDOWS_README / MACOS_README ship inside the split packages (single-platform, no cross-platform noise).
# README (combined) ships inside the legacy --combined folder. Keep the macOS firewall + chmod notes in sync
# between MACOS_README and README.

WINDOWS_README = """Lego Assembly - VLM Server package (Windows)
============================================

This folder runs the server that the Quest headset talks to. Keep it on the SAME WiFi as the headset.
(This is the Windows-only package - on a Mac, use the _macos package instead.)

FIRST-TIME SETUP (researcher, once, needs internet ~a few minutes):
  double-click  start_server.bat   (click "Yes" at the admin prompt - it opens the Windows firewall for you)
  It installs a private Python (via uv) + dependencies, then launches the server. Leave the window open.
  Voice transcription is pinned to the CPU with the compact base.en model (server\\.env: WHISPER_DEVICE=cpu),
  so setup never downloads CUDA libraries - it works the same on PCs with or without an NVIDIA GPU.
  API keys: server\\.env normally ships PRE-FILLED by the researcher's build - nothing to do. If VLM
  replies fail with auth errors (or the build used --no-env), open server\\.env and fill in the keys.
  If a previous server is still running (or its window was closed but the process survived),
  start_server.bat now detects and removes it automatically - just re-run it.

CONNECT THE HEADSET (participant, one USB plug):
  1) plug the headset into this computer with a USB cable
  2) put the headset on, tap "Allow" / "Always allow USB debugging"
  3) double-click deploy_headset.bat
  4) when it says so, UNPLUG the cable
  After every headset reboot: plug USB and run deploy_headset again (WiFi adb drops on reboot).

CHECK IT WORKS (optional, from any computer on the same WiFi):
  python discovery_probe.py     ->  "OK - server found at <ip>:8000"

EACH EXPERIMENT SESSION (researcher):
  1) BEFORE the participant starts:  double-click start_session.bat
     Enter the participant id (e.g. P07) and the condition when asked. This tags everything the server
     records with that participant/condition - skip it and the data lands untagged in _unsessioned.
  2) participant does the task
  3) AFTER they finish:  double-click end_session.bat
  4) double-click collect_logs.bat (while adb is still connected)
     Enter the participant id when asked. It pulls the headset's StudyLogs over adb + copies the server's
     study_logs\\ and uploads\\, into collected\\<participant>_<timestamp>\\ and packages it as a .tar.gz to send
     back. It deletes nothing, so it's safe to re-run.

The headset app finds this server automatically over the LAN (no IP to type). The admin "Yes" prompt at the
first start_server.bat opens the firewall for you, so discovery just works. IF the headset can't find the
server, confirm Windows Defender Firewall lists "python" as Allowed (Control Panel -> Windows Defender
Firewall -> Allow an app), or temporarily turn the firewall off for the study.

UNINSTALL (when the study is done, on this computer only):
  double-click uninstall.bat
  Removes the Python environment (.venv, several GB) this package installed, and the firewall rules. Does NOT
  touch the Quest headset or its app, and does NOT delete study_logs/uploads/collected data.
"""

MACOS_README = """Lego Assembly - VLM Server package (macOS)
==========================================

This folder runs the server that the Quest headset talks to. Keep it on the SAME WiFi as the headset.
(This is the macOS-only package - on a Windows PC, use the _windows package instead.)

Voice transcription on a Mac always runs on the CPU (Macs have no NVIDIA/CUDA GPU); this package
ships the compact base.en voice model with WHISPER_DEVICE=cpu preset - nothing to configure.

MAKE THE FILES RUNNABLE ONCE BEFORE THE FIRST DOUBLE-CLICK
  (If you extracted this from the shipped .tar.gz, the exec bits are already set - skip to FIRST-TIME SETUP.)
  A folder that arrived any other way can lose the "executable" bit on the shell scripts AND on the bundled
  adb binary, so a .command fails with "access privileges" and deploy_headset reports "adb not found". Fix
  them all with ONE command. Open Terminal (press Cmd+Space, type Terminal, press Return), type exactly:
           chmod +x
  then a SPACE, then DRAG these items from Finder onto the Terminal window one after another (each drag
  pastes its full path, spaces and all), then press Return:
           start_server.command   deploy_headset.command   start_session.command   end_session.command   collect_logs.command   uninstall.command   platform-tools/adb
  After this, every .command double-clicks normally.
  (If a .command still shows "unidentified developer": right-click it -> Open -> Open, once.)

FIRST-TIME SETUP (researcher, once, needs internet ~a few minutes):
  double-click  start_server.command
  It installs a private Python (via uv) + dependencies, then launches the server. Leave the window open.
  On the FIRST launch macOS also shows a password dialog - enter this Mac's login password. That
  one-time step allows the server's Python through the macOS firewall so the headset can reach this
  Mac (without it macOS silently drops the headset's packets); later launches skip the dialog.
  API keys: server/.env normally ships PRE-FILLED by the researcher's build - nothing to do. If VLM
  replies fail with auth errors (or the build used --no-env), open server/.env and fill in the keys.
  If a previous server is still running (or its Terminal was closed but the process survived),
  start_server.command now detects and removes it automatically - just re-run it.

CONNECT THE HEADSET (participant, one USB plug):
  1) plug the headset into this computer with a USB cable
  2) put the headset on, tap "Allow" / "Always allow USB debugging"
  3) double-click deploy_headset.command
  4) when it says so, UNPLUG the cable
  After every headset reboot: plug USB and run deploy_headset again (WiFi adb drops on reboot).

CHECK IT WORKS (optional, from any computer on the same WiFi):
  python discovery_probe.py     ->  "OK - server found at <ip>:8000"

EACH EXPERIMENT SESSION (researcher):
  1) BEFORE the participant starts:  double-click start_session.command
     Enter the participant id (e.g. P07) and the condition when asked. This tags everything the server
     records with that participant/condition - skip it and the data lands untagged in _unsessioned.
  2) participant does the task
  3) AFTER they finish:  double-click end_session.command
  4) double-click collect_logs.command (while adb is still connected)
     Enter the participant id when asked. It pulls the headset's StudyLogs over adb + copies the server's
     study_logs/ and uploads/, into collected/<participant>_<timestamp>/ and packages it as a .tar.gz to send
     back. It deletes nothing, so it's safe to re-run.

The headset app finds this server automatically over the LAN (no IP to type).

IF THE HEADSET CAN'T FIND THE SERVER (macOS firewall - the most common cause):
  The headset locates the server by UDP broadcast on port 8001. Unless this package's Python is on the
  macOS firewall's allow-list, macOS SILENTLY drops every broadcast and LAN packet the headset sends -
  no error anywhere (loopback traffic is exempt, so the server itself keeps working). start_server.command
  sets the allow-rule up automatically on its first launch via the admin password dialog. So if the
  headset can't find the server:
    1) if you cancelled that password dialog: quit the server (Ctrl+C / close the Terminal window) and
       double-click start_server.command again - approve the dialog this time.
    2) or check/fix by hand:  System Settings -> Network -> Firewall -> Options...  ->  find the
       "Python" / "python" entry  ->  switch it to "Allow incoming connections"  ->  OK,
       then restart the server.
  NOTE: test from a DIFFERENT computer or phone on the same WiFi (python discovery_probe.py) - a probe
  run on the server Mac itself can pass over loopback and hide the firewall block.

UNINSTALL (when the study is done, on this computer only):
  double-click uninstall.command
  Removes the Python environment (.venv, several GB) this package installed, and the macOS firewall
  rule it added (one admin password dialog). Does NOT touch the Quest headset or its app, and does NOT
  delete study_logs/uploads/collected data.
"""

README = """Lego Assembly - VLM Server package
==================================

This folder runs the server that the Quest headset talks to. Keep it on the SAME WiFi as the headset.

macOS ONLY - MAKE THE FILES RUNNABLE ONCE BEFORE THE FIRST DOUBLE-CLICK
  A downloaded folder loses the "executable" bit on the shell scripts AND on the bundled adb binary, so a
  .command fails with "access privileges" and deploy_headset reports "adb not found". Fix them all with ONE
  command. Open Terminal (press Cmd+Space, type Terminal, press Return), type exactly:
           chmod +x
  then a SPACE, then DRAG these items from Finder onto the Terminal window one after another (each drag
  pastes its full path, spaces and all), then press Return:
           start_server.command   deploy_headset.command   start_session.command   end_session.command   collect_logs.command   uninstall.command   platform-tools/adb
  After this, every .command double-clicks normally.
  (If a .command still shows "unidentified developer": right-click it -> Open -> Open, once. Windows needs none of this.)

FIRST-TIME SETUP (researcher, once, needs internet ~a few minutes):
  Windows :  double-click  start_server.bat   (click "Yes" at the admin prompt, for the firewall)
  macOS   :  double-click  start_server.command   (after the two commands above; enter the Mac's login
             password at the one-time dialog - it allows the server's Python through the macOS firewall)
  It installs a private Python (via uv) + dependencies, then launches the server. Leave the window open.
  API keys: server/.env normally ships PRE-FILLED by the researcher's build - nothing to do. If VLM
  replies fail with auth errors (or the build used --no-env), open server/.env and fill in the keys.

CONNECT THE HEADSET (participant, one USB plug):
  1) plug the headset into this computer with a USB cable
  2) put the headset on, tap "Allow" / "Always allow USB debugging"
  3) Windows: double-click deploy_headset.bat     macOS: double-click deploy_headset.command
  4) when it says so, UNPLUG the cable
  After every headset reboot: plug USB and run deploy_headset again (WiFi adb drops on reboot).

CHECK IT WORKS (optional, from any computer on the same WiFi):
  python discovery_probe.py     ->  "OK - server found at <ip>:8000"

EACH EXPERIMENT SESSION (researcher):
  1) BEFORE the participant starts:  double-click start_session.bat (macOS: start_session.command)
     Enter the participant id (e.g. P07) and the condition when asked. This tags everything the server
     records with that participant/condition - skip it and the data lands untagged in _unsessioned.
  2) participant does the task
  3) AFTER they finish:  double-click end_session.bat (macOS: end_session.command)
  4) Windows: double-click collect_logs.bat     macOS: double-click collect_logs.command
     (while adb is still connected)
     Enter the participant id when asked. It pulls the headset's StudyLogs over adb + copies the server's
     study_logs/ and uploads/, into collected/<participant>_<timestamp>/ and packages it as a .tar.gz to send
     back. It deletes nothing, so it's safe to re-run.

The headset app finds this server automatically over the LAN (no IP to type).

IF THE HEADSET CAN'T FIND THE SERVER (macOS firewall - the most common cause):
  The headset locates the server by UDP broadcast on port 8001. Unless this package's Python is on the
  macOS firewall's allow-list, macOS SILENTLY drops every broadcast and LAN packet the headset sends -
  no error anywhere (loopback traffic is exempt, so the server itself keeps working). Both platforms set
  the firewall up automatically on the first start_server run (Windows: the admin "Yes" prompt; macOS:
  the admin password dialog). So if the headset can't find the server on a Mac:
    1) if you cancelled that password dialog: quit the server and double-click start_server.command
       again - approve the dialog this time.
    2) or check/fix by hand:  System Settings -> Network -> Firewall -> Options...  ->  find the
       "Python" / "python" entry  ->  switch it to "Allow incoming connections"  ->  OK,
       then restart the server.
  NOTE: test from a DIFFERENT computer or phone on the same WiFi (python discovery_probe.py) - a probe
  run on the server Mac itself can pass over loopback and hide the firewall block.

UNINSTALL (when the study is done, on this computer only):
  Windows: double-click uninstall.bat     macOS: double-click uninstall.command
  Removes the Python environment (.venv, several GB) this package installed, and the
  firewall rules it added (both platforms). Does NOT touch the Quest headset or its app,
  and does NOT delete study_logs/uploads/collected data.
"""

# The whisper model EVERY package pins in .env and the only one it ships. base.en on CPU is the
# 2026-07-17 decision: sub-second voice response (~831 ms p50 @ 4.33% WER; small.en would be ~2.2 s
# @ 2.54%, see server/eval_logs/asr_results.md); no GPU/adaptive variant exists anymore. Override
# with --whisper.
CPU_WHISPER = "base.en"


def copy_server_subset(out_server):
    os.makedirs(out_server, exist_ok=True)
    # ONLY the runtime-needed modules (see RUNTIME_PY) - not the dev bench/eval/generator scripts.
    for name in RUNTIME_PY:
        src = os.path.join(ROOT, "server", name)
        if os.path.exists(src):
            shutil.copy2(src, out_server)
        else:
            print(f"[build] WARNING: runtime module missing: server/{name}")
    for j in glob.glob(os.path.join(ROOT, "server", "coordinates*.json")):
        shutil.copy2(j, out_server)
    # official step-number maps for the /monitor dashboard (study_monitor.py reads them beside itself;
    # a missing file silently hides the official-step feature for that model, so ship them explicitly).
    for c in glob.glob(os.path.join(ROOT, "server", "official_step_map_*.csv")):
        shutil.copy2(c, out_server)
    for f in (".env.example", "requirements.txt"):
        src = os.path.join(ROOT, "server", f)
        if os.path.exists(src):
            shutil.copy2(src, out_server)
    # the plain-JSON instruction store - rag.py reads instructions_store/<collection>.json at runtime.
    # (rag_db/ is the LEGACY ChromaDB dir - dead since the 2026-07-07 JSON migration; deliberately NOT shipped.)
    store_src = os.path.join(ROOT, "server", "instructions_store")
    if os.path.isdir(store_src):
        shutil.copytree(store_src, os.path.join(out_server, "instructions_store"), dirs_exist_ok=True)
    else:
        print("[build] WARNING: server/instructions_store not found - per-step instruction text will be EMPTY.")
    # the LAN probe lives next to the server code AND at the package root for convenience
    probe = os.path.join(ROOT, "server", "discovery_probe.py")
    if os.path.exists(probe):
        shutil.copy2(probe, out_server)


def _download(url, dest):
    """Download url -> dest with a hard timeout so a blocked/slow host can never hang the build."""
    req = urllib.request.Request(url, headers={"User-Agent": "curl/8"})
    with urllib.request.urlopen(req, timeout=DOWNLOAD_TIMEOUT) as r, open(dest, "wb") as f:
        shutil.copyfileobj(r, f)


def _extract_into(zip_path, dst):
    with tempfile.TemporaryDirectory() as ex:
        with zipfile.ZipFile(zip_path) as z:
            z.extractall(ex)
        inner = os.path.join(ex, "platform-tools")
        src = inner if os.path.isdir(inner) else ex
        # merge into a single platform-tools/ - win (adb.exe) and mac (adb) coexist by filename
        shutil.copytree(src, dst, dirs_exist_ok=True)


def fetch_platform_tools(dst):
    """Fetch BOTH platforms' platform-tools, merged into one dst/ (win adb.exe + mac adb coexist by filename).
    The split build then hands each package only its own adb via assemble_platform_tools()."""
    os.makedirs(dst, exist_ok=True)

    # Windows adb: copy from a local MQDH install first - no network (crucial in China where dl.google.com hangs).
    if os.path.isdir(MQDH_BIN):
        copied = False
        for fn in ("adb.exe", "AdbWinApi.dll", "AdbWinUsbApi.dll"):
            src = os.path.join(MQDH_BIN, fn)
            if os.path.exists(src):
                shutil.copy2(src, dst); copied = True
        if copied:
            print(f"[build] Windows adb copied from local MQDH ({MQDH_BIN}) - no download needed.")

    # Download whatever's still missing (mac darwin always; windows only if the MQDH copy didn't land adb.exe).
    for name, urls in PLATFORM_TOOLS_URLS.items():
        if name == "windows" and os.path.exists(os.path.join(dst, "adb.exe")):
            continue
        ok = False
        for url in urls:
            try:
                print(f"[build] downloading platform-tools ({name}) from {url.split('/')[2]} (timeout {DOWNLOAD_TIMEOUT}s) ...")
                with tempfile.NamedTemporaryFile(suffix=".zip", delete=False) as tf:
                    tmp = tf.name
                _download(url, tmp)
                _extract_into(tmp, dst)
                os.remove(tmp)
                ok = True
                break
            except Exception as e:
                print(f"[build]   {url.split('/')[2]} failed: {e}")
        if not ok:
            print(f"[build] WARNING: could not fetch {name} adb (network blocked?). That package will ship WITHOUT it.")
            if name == "darwin":
                print(f"[build]          For a Mac participant: drop a darwin 'adb' into {os.path.join(dst)}\\ ,")
                print(f"[build]          or have them run 'brew install android-platform-tools' before start_server.command.")
            else:
                print(f"[build]          Install Meta Quest Developer Hub, or drop adb.exe into {os.path.join(dst)}\\ .")


def assemble_platform_tools(src_pt, dst_pt, adb_files):
    """Copy just the adb binaries one platform needs (adb_files) from the merged src_pt into dst_pt.
    Returns True if adb landed. Only adb is ever used by the launchers, so we deliberately drop the rest."""
    if not os.path.isdir(src_pt):
        return False
    os.makedirs(dst_pt, exist_ok=True)
    got_adb = False
    for fn in adb_files:
        src = os.path.join(src_pt, fn)
        if os.path.exists(src):
            shutil.copy2(src, dst_pt)
            if fn in ("adb", "adb.exe"):
                got_adb = True
    return got_adb


def seed_models(hf_home, python_exe, whisper):
    args = [python_exe, os.path.join(THIS_DIR, "prefetch_models.py"), "--hf-home", hf_home, "--whisper", whisper]
    print(f"[build] seeding model cache with {python_exe} ...")
    rc = subprocess.call(args)
    if rc != 0:
        print("[build] WARNING: model prefetch failed - the package will download models on first run instead.")


def _find_apk(root):
    """Newest *.apk sitting directly at the repo root OR in install_tools/ (the two places the
    researcher drops the Unity build output). Not recursive - deploy_headset.bat/.command only looks
    in ITS OWN folder, so a nested apk wouldn't be found by the participant anyway; keeping this
    shallow avoids accidentally grabbing an unrelated apk buried in server/uploads/ (metacam's own
    helper apk) or Unity's Library/ build cache."""
    candidates = glob.glob(os.path.join(root, "*.apk")) + glob.glob(os.path.join(THIS_DIR, "*.apk"))
    return max(candidates, key=os.path.getmtime) if candidates else None


def _tar_exec_filter(ti):
    """In the .tar.gz, mark the shell launchers (.command/.sh) and the native platform-tools binaries
    (darwin/linux adb, fastboot, ... - no file extension) as mode 0755, so on extraction they are ALREADY
    executable and macOS participants never have to `chmod +x`. Everything else keeps its default mode (data
    files stay non-executable). Windows .bat/.exe/.dll ignore the Unix x-bit, so they're left alone.
    NOTE: only helps if the participant extracts with a tool that preserves permissions (macOS double-click /
    `tar -xzf`); a zip round-trip in between would strip it again."""
    base = ti.name.rsplit("/", 1)[-1]
    if base.endswith((".command", ".sh")):
        ti.mode = 0o755
    elif "/platform-tools/" in ("/" + ti.name) and ti.isfile() and "." not in base:
        ti.mode = 0o755
    return ti


def _zip_dir(folder, zip_path):
    """Zip `folder` into zip_path with the folder's own name as the single top-level entry."""
    base = zip_path[:-4] if zip_path.endswith(".zip") else zip_path
    shutil.make_archive(base, "zip", root_dir=os.path.dirname(folder), base_dir=os.path.basename(folder))


def find_deps_python():
    """A Python that has the server deps installed (to run the model prefetch). Prefer server/.venv."""
    cands = [
        os.path.join(ROOT, "server", ".venv", "Scripts", "python.exe"),  # Windows dev venv
        os.path.join(ROOT, "server", ".venv", "bin", "python"),          # posix dev venv
    ]
    for c in cands:
        if os.path.exists(c):
            return c
    return sys.executable


def bake_env(out_server):
    """Ship a READY-TO-RUN server/.env: the researcher's real API keys, minus (a) the two machine-specific
    ADB pins - a dev-PC headset serial (ADB_DEVICE) or adb path (ADB_PATH) baked into a participant
    machine silently breaks adb auto-pick there (the classic stale-pin gotcha) - and (b) the dev-only
    relay credentials (LMUAI_API_KEY / ALLOW_DEV_RELAY): lmuai must never be reachable from a study
    machine (participant-image privacy; server.py refuses it without ALLOW_DEV_RELAY=1 anyway)."""
    STRIP = ("ADB_DEVICE", "ADB_PATH", "LMUAI_API_KEY", "ALLOW_DEV_RELAY")
    src = os.path.join(ROOT, "server", ".env")
    if not os.path.exists(src):
        print("[build]   NOTE: server/.env not found - package ships .env.example only (fill keys on site).")
        return
    kept, stripped = [], []
    with open(src, encoding="utf-8") as fh:
        for line in fh.read().splitlines():
            key = line.split("=", 1)[0].strip()
            if key in STRIP and "=" in line and line.split("=", 1)[1].strip():
                stripped.append(key)
                kept.append(f"# {key}=  (stripped by build_package.py - machine-specific / dev-only)")
            else:
                kept.append(line)
    with open(os.path.join(out_server, ".env"), "w", encoding="utf-8", newline="\n") as fh:
        fh.write("\n".join(kept) + "\n")
    note = f" (stripped {'/'.join(stripped)})" if stripped else ""
    print(f"[build]   baked server/.env with the REAL API keys{note} - ship only to study machines.")


def pin_cpu_whisper(out_server, model):
    """Make a package CPU-only regardless of the machine it lands on: append WHISPER_DEVICE=cpu
    (server.py then never probes CUDA, and start_server.bat skips the ~1.5 GB CUDA download) and
    WHISPER_MODEL=<model> (the only whisper model the package ships). APPENDED, not rewritten -
    python-dotenv takes the last assignment, and bake_env stays the single owner of key stripping.
    .env.example is pinned too, so a --no-env build (where start_server copies example -> .env on
    site) keeps the pin."""
    block = ("\n# ---- CPU-pinned package (appended by build_package.py) ----\n"
             "WHISPER_DEVICE=cpu\n"
             f"WHISPER_MODEL={model}\n")
    pinned = []
    for fn in (".env", ".env.example"):
        path = os.path.join(out_server, fn)
        if os.path.exists(path):
            with open(path, "a", encoding="utf-8", newline="\n") as fh:
                fh.write(block)
            pinned.append(fn)
    if pinned:
        print(f"[build]   pinned WHISPER_DEVICE=cpu / WHISPER_MODEL={model} into {', '.join(pinned)}")
    else:
        print("[build]   WARNING: no .env/.env.example found to pin WHISPER_DEVICE=cpu into - on an "
              "NVIDIA machine the server would pick CUDA and miss the libraries this package never ships.")


def copy_hf_cache_cpu(src_hf, dst_hf, model):
    """Mirror the seeded HF cache into another package, dropping every whisper model except `model`
    (the pin in .env means the server there can never load anything else)."""
    keep = f"models--Systran--faster-whisper-{model}"

    def _drop_other_models(_dir, names):
        return [n for n in names if n.startswith("models--") and n != keep]

    shutil.copytree(src_hf, dst_hf, dirs_exist_ok=True, ignore=_drop_other_models)
    if not os.path.isdir(os.path.join(dst_hf, "hub", keep)):
        print(f"[build]   WARNING: {keep} is not in the seeded cache (prefetch failed?)"
              " - that package will download it on first run instead.")


def _copy_common(out, apk_src, include_env):
    """Everything a package needs that is NOT platform-specific: server subset, LAN probe, optional APK."""
    print(f"[build]   copying server code + data -> {os.path.basename(out)} ...")
    copy_server_subset(os.path.join(out, "server"))
    if include_env:
        bake_env(os.path.join(out, "server"))
    probe = os.path.join(ROOT, "server", "discovery_probe.py")
    if os.path.exists(probe):
        shutil.copy2(probe, out)   # also at package root (next to the launchers) for convenience
    if apk_src:
        shutil.copy2(apk_src, os.path.join(out, os.path.basename(apk_src)))


def _copy_launchers(out, launchers):
    for f in launchers:
        src = os.path.join(THIS_DIR, f)
        if os.path.exists(src):
            shutil.copy2(src, out)
        else:
            print(f"[build]   WARNING: launcher missing: {f}")


def build_platform(out, platform_label, launchers, adb_files, readme, apk_src, pt_src, include_env):
    """Assemble ONE single-platform package folder (no models yet - seeded by the caller)."""
    if os.path.exists(out):
        shutil.rmtree(out)
    os.makedirs(out, exist_ok=True)
    _copy_common(out, apk_src, include_env)
    _copy_launchers(out, launchers)
    with open(os.path.join(out, "README.txt"), "w", encoding="utf-8") as fh:
        fh.write(readme)
    if pt_src:
        if not assemble_platform_tools(pt_src, os.path.join(out, "platform-tools"), adb_files):
            print(f"[build]   WARNING: no {platform_label} adb in fetched platform-tools - "
                  f"{os.path.basename(out)} ships WITHOUT adb.")
    return out


def build_split(base, args, apk_src):
    """The default build: one Windows + one macOS package, BOTH CPU-pinned (WHISPER_DEVICE=cpu +
    WHISPER_MODEL=<--whisper, default base.en> in .env) and shipping exactly that one whisper model."""
    win_out = base + "_windows"
    dist_dir = os.path.dirname(base)

    # (platform label, out dir, launchers, adb files, readme)
    targets = [
        ("windows", win_out,         WIN_LAUNCHERS, WIN_ADB_FILES, WINDOWS_README),
        ("darwin",  base + "_macos", MAC_LAUNCHERS, MAC_ADB_FILES, MACOS_README),
    ]

    if apk_src:
        print(f"[build] bundling APK into every package: {os.path.basename(apk_src)}")
    else:
        print("[build] no .apk bundled (none at repo root, none via --apk) - drop one into each package root before shipping.")

    # Fetch BOTH platforms' adb ONCE into a temp, then hand each package only its own binaries.
    if args.skip_downloads:
        print("[build] --skip-downloads: skipping adb + model prefetch (packages are INCOMPLETE for shipping).")
        pt_src = None
    else:
        pt_src = os.path.join(dist_dir, "_platform_tools_both")
        if os.path.isdir(pt_src):
            shutil.rmtree(pt_src)
        fetch_platform_tools(pt_src)

    for label, out, launchers, adb_files, readme in targets:
        print(f"[build] assembling {os.path.basename(out)} ...")
        build_platform(out, label, launchers, adb_files, readme, apk_src, pt_src, not args.no_env)
        pin_cpu_whisper(os.path.join(out, "server"), args.whisper)

    # Models: seed ONCE (into the Windows package), then MIRROR into the others - avoids re-running
    # the multi-minute prefetch. The mirror filters to the pinned model only (belt-and-braces: the
    # seed itself already fetches just that one).
    if not args.skip_downloads:
        win_hf = os.path.join(win_out, "hf_cache")
        seed_models(win_hf, args.python or find_deps_python(), args.whisper)
        if os.path.isdir(win_hf):
            for _label, out, *_ in targets:
                if out == win_out:
                    continue
                print(f"[build] mirroring model cache into {os.path.basename(out)} ({args.whisper} only) ...")
                copy_hf_cache_cpu(win_hf, os.path.join(out, "hf_cache"), args.whisper)

    if pt_src and os.path.isdir(pt_src):
        shutil.rmtree(pt_src)   # temp - each package already has its own platform-tools/

    if not args.no_archive:
        for label, out, *_ in targets:
            if label == "windows":
                print(f"[build] writing {out}.zip ...")
                _zip_dir(out, out + ".zip")
            else:
                print(f"[build] writing {out}.tar.gz (preserving the .command/adb exec bit) ...")
                with tarfile.open(out + ".tar.gz", "w:gz") as t:
                    t.add(out, arcname=os.path.basename(out), filter=_tar_exec_filter)

    print("[build] done ->")
    for label, out, *_ in targets:
        ship = "" if args.no_archive else (
            f"   (ship {os.path.basename(out)}.zip)" if label == "windows"
            else f"   (ship {os.path.basename(out)}.tar.gz - NOT a .zip: it keeps the .command/adb exec bit)")
        print(f"[build]   {out}{ship}")
    if args.skip_downloads:
        print("[build] NOTE: --skip-downloads produced INCOMPLETE packages (no adb, no models) - not shippable.")


def build_combined(out, args, apk_src):
    """Legacy single cross-platform folder: BOTH launcher sets + both adb binaries in one dist/lego_server_package/."""
    if os.path.exists(out):
        print(f"[build] cleaning {out}")
        shutil.rmtree(out)
    os.makedirs(out, exist_ok=True)

    print("[build] copying server code + data ...")
    copy_server_subset(os.path.join(out, "server"))
    if not args.no_env:
        bake_env(os.path.join(out, "server"))
    pin_cpu_whisper(os.path.join(out, "server"), args.whisper)   # combined is CPU-pinned too - no adaptive variant exists

    print("[build] copying launchers ...")
    _copy_launchers(out, ROOT_FILES)
    probe = os.path.join(ROOT, "server", "discovery_probe.py")
    if os.path.exists(probe):
        shutil.copy2(probe, out)

    if apk_src:
        shutil.copy2(apk_src, os.path.join(out, os.path.basename(apk_src)))
        print(f"[build] bundled APK: {os.path.basename(apk_src)}")
    else:
        print("[build] no .apk bundled (none at repo root, none passed via --apk) - "
              "drop one into the package root, or pass --apk <path>, before shipping.")

    with open(os.path.join(out, "README.txt"), "w", encoding="utf-8") as f:
        f.write(README)

    if args.skip_downloads:
        print("[build] --skip-downloads: skipping adb + model prefetch (package is INCOMPLETE for shipping).")
    else:
        fetch_platform_tools(os.path.join(out, "platform-tools"))
        seed_models(os.path.join(out, "hf_cache"), args.python or find_deps_python(), args.whisper)

    if args.tar:
        tgz = out + ".tar.gz"
        print(f"[build] writing {tgz} ...")
        with tarfile.open(tgz, "w:gz") as t:
            t.add(out, arcname=os.path.basename(out), filter=_tar_exec_filter)

    print(f"[build] done -> {out}")
    if not args.skip_downloads:
        print("[build] ship this folder as a .tar.gz or .dmg (NOT a .zip - a zip drops the macOS .command exec bit).")


def main():
    ap = argparse.ArgumentParser(description="Assemble the Lego VLM server package(s).")
    ap.add_argument("--out", default=os.path.join(ROOT, "dist", "lego_server_package"),
                    help="base output path (split mode appends _windows / _macos)")
    ap.add_argument("--python", default=None, help="Python with server deps, for the model prefetch (default: server/.venv)")
    ap.add_argument("--whisper", default=CPU_WHISPER,
                    help=f"the ONE whisper model every package pins (WHISPER_DEVICE=cpu + WHISPER_MODEL=<this>) "
                         f"and ships in its cache (default {CPU_WHISPER})")
    ap.add_argument("--skip-downloads", action="store_true", help="skip adb download + model prefetch (fast, offline)")
    ap.add_argument("--combined", action="store_true",
                    help="build ONE legacy cross-platform folder instead of the default split win/mac packages")
    ap.add_argument("--tar", action="store_true", help="(--combined only) also write <out>.tar.gz")
    ap.add_argument("--no-archive", action="store_true",
                    help="(split mode) leave the package folders unarchived - skip the .zip / .tar.gz")
    ap.add_argument("--apk", default=None,
                    help="path to the built Quest .apk to bundle into each package root "
                         "(default: auto-pick the newest *.apk sitting at the repo root)")
    ap.add_argument("--no-env", action="store_true",
                    help="do NOT bake the real server/.env (API keys) into the packages - ship .env.example only. "
                         "Default is to bake it (minus the machine-specific ADB_DEVICE/ADB_PATH pins) so the "
                         "package runs out of the box on study machines.")
    args = ap.parse_args()

    base = os.path.abspath(args.out)
    apk_src = args.apk or _find_apk(ROOT)
    if apk_src and not os.path.exists(apk_src):
        print(f"[build] WARNING: --apk path not found: {apk_src}")
        apk_src = None

    if args.combined:
        build_combined(base, args, apk_src)
    else:
        build_split(base, args, apk_src)


if __name__ == "__main__":
    main()
