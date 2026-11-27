#!/bin/bash
# ==================================================================================
#  collect_logs.command  —  macOS: RESEARCHER runs this AFTER each experiment session.
#
#  Gathers ALL of that session's data into one timestamped, participant-tagged folder
#  and zips it to send back:
#    * Quest study logs  — pulled over the already-connected WiFi adb (no need to touch
#                          the headset): StudyLogs/ (the objective-data truth source) + PipelineLogs/
#    * server logs       — server/study_logs/ (server-side events) + server/uploads/ (verify frames)
#
#  Double-click (it prompts for the participant id), or:  ./collect_logs.command P07
#  Does NOT delete anything from the headset or server — safe to run repeatedly.
# ==================================================================================
set -u

PKG="com.ziangchen.legoassembly"
QUEST_FILES="/storage/emulated/0/Android/data/$PKG/files"

cd "$(dirname "$0")" || { echo "[ERROR] cannot cd to script dir"; read -r _; exit 1; }
ROOT="$PWD"

# ---- participant id (arg or prompt) ----
PID="${1:-}"
[ -z "$PID" ] && read -r -p "Enter participant id (e.g. P07): " PID
[ -z "$PID" ] && PID="unknown"
PID="${PID// /_}"

STAMP="$(date +%Y%m%d_%H%M%S)"
OUT="$ROOT/collected/${PID}_${STAMP}"
mkdir -p "$OUT/quest" "$OUT/server"
echo "[collect] output folder: $OUT"

# ---- locate adb (bundled -> PATH) ----
[ -d "$ROOT/platform-tools" ] && xattr -dr com.apple.quarantine "$ROOT/platform-tools" 2>/dev/null
ADB=""
if [ -x "$ROOT/platform-tools/adb" ]; then ADB="$ROOT/platform-tools/adb"
elif command -v adb >/dev/null 2>&1; then ADB="$(command -v adb)"; fi

# ---- pull Quest logs over adb (best-effort; needs the headset reachable) ----
if [ -n "$ADB" ]; then
    echo "[collect] pulling Quest StudyLogs over adb ..."
    "$ADB" pull "$QUEST_FILES/StudyLogs"    "$OUT/quest/"
    "$ADB" pull "$QUEST_FILES/PipelineLogs" "$OUT/quest/" 2>/dev/null
    [ -d "$OUT/quest/StudyLogs" ] || echo "[WARN] no StudyLogs pulled — is the headset connected over adb (run deploy_headset first)?"
else
    echo "[WARN] adb not found — skipping the Quest pull. Copy StudyLogs off the headset manually."
fi

# ---- copy server logs + captures ----
echo "[collect] copying server study_logs + uploads ..."
[ -d "$ROOT/server/study_logs" ] && cp -R "$ROOT/server/study_logs" "$OUT/server/study_logs"
[ -d "$ROOT/server/uploads" ]    && cp -R "$ROOT/server/uploads"    "$OUT/server/uploads"

# ---- archive the whole session folder (tar is robust with any timestamp) ----
echo "[collect] archiving ..."
tar -czf "$OUT.tar.gz" -C "$ROOT/collected" "${PID}_${STAMP}"

echo
echo "[collect] DONE. Send this file to the researcher:"
echo "    $OUT.tar.gz"
read -r _
