#!/bin/bash
# ==================================================================================
#  start_session.command  -  RESEARCHER runs this at the START of each experiment
#  session, AFTER the server is already running (start_server.command).
#
#  It tags everything the server records from now on with the participant id and
#  condition (session id), so the data doesn't land untagged in _unsessioned.
#
#  Usage: double-click (it prompts), or:  ./start_session.command P07 vr_treatment
#  At the END of the session run end_session.command, then collect_logs.command.
# ==================================================================================
ROOT="$(cd "$(dirname "$0")" && pwd)"
PY="$ROOT/.venv/bin/python"

if [ ! -x "$PY" ]; then
    echo "[ERROR] $PY not found - run start_server.command once first (it creates the Python environment)."
    read -r _
    exit 1
fi

PID="$1"
if [ -z "$PID" ]; then read -r -p "Participant id (e.g. P07): " PID; fi
if [ -z "$PID" ]; then echo "[ERROR] participant id is required."; read -r _; exit 1; fi

COND="$2"
if [ -z "$COND" ]; then read -r -p "Condition (baseline / treatment): " COND; fi
if [ -z "$COND" ]; then echo "[ERROR] condition is required."; read -r _; exit 1; fi

echo "[session] starting: participant=$PID  condition=$COND"
# --force ends any session someone forgot to close, so this is always safe to run.
if "$PY" "$ROOT/server/study_cli.py" start "$PID" "$COND" --force; then
    echo
    echo "[session] STARTED. When the participant finishes: end_session.command, then collect_logs.command."
else
    echo
    echo "[ERROR] could not start the session - is the server running? (start_server.command)"
fi
read -r -p "Press Enter to close..." _
