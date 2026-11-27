#!/bin/bash
# ==================================================================================
#  end_session.command  -  RESEARCHER runs this when the participant FINISHES a
#  session (started with start_session.command). After this, run collect_logs.command.
# ==================================================================================
ROOT="$(cd "$(dirname "$0")" && pwd)"
PY="$ROOT/.venv/bin/python"

if [ ! -x "$PY" ]; then
    echo "[ERROR] $PY not found - run start_server.command once first."
    read -r _
    exit 1
fi

echo "[session] ending the active session ..."
if "$PY" "$ROOT/server/study_cli.py" end --reason operator; then
    echo
    echo "[session] ENDED. Now run collect_logs.command to gather the data."
else
    echo
    echo "[WARN] no active session to end, or the server is not running."
fi
read -r -p "Press Enter to close..." _
