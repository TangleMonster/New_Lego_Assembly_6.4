#!/bin/bash
# ==================================================================================
#  uninstall.command  -  removes this server package's footprint from THIS COMPUTER.
#
#  Removes:
#    * the private Python environment start_server.command created (.venv/ - several GB)
#    * the macOS firewall allow-rule start_server.command added for that Python
#      (asks for the admin password once, like adding it did; skipping it is harmless)
#  Leaves alone (so nothing is lost / nothing on the headset is touched):
#    * the Quest headset app - this does NOT uninstall the APK; uninstall it on the
#      headset itself (Settings > Apps) if you want it gone, otherwise leave it installed
#    * server/study_logs, server/uploads, collected/  (your experiment data)
#    * hf_cache/, platform-tools/, server/ code  (part of the package itself, re-usable)
#
#  Usage: close the server window first, then double-click this file.
# ==================================================================================
set -u

cd "$(dirname "$0")" || { echo "[ERROR] cannot cd to script dir"; read -r _; exit 1; }
ROOT="$PWD"

echo "This will remove the local Python environment (.venv, several GB)."
echo "It will NOT touch the Quest headset or its app, and will NOT delete"
echo "study_logs / uploads / collected data."
echo
read -r -p "Continue? (y/N): " CONFIRM
case "$CONFIRM" in
    y|Y) ;;
    *) echo "Cancelled - nothing changed."; read -r _; exit 0 ;;
esac

# Resolve the REAL python binary the firewall rule points at BEFORE deleting .venv
# (the venv python is a symlink into uv's shared install; the marker file is the fallback).
SFW="/usr/libexec/ApplicationFirewall/socketfilterfw"
PYBIN=""
if [ -x "$ROOT/.venv/bin/python" ]; then
    PYBIN="$("$ROOT/.venv/bin/python" -c 'import os,sys;print(os.path.realpath(sys.executable))' 2>/dev/null)"
fi
[ -z "$PYBIN" ] && [ -f "$ROOT/.venv/.firewall_allowlisted" ] && PYBIN="$(cat "$ROOT/.venv/.firewall_allowlisted" 2>/dev/null)"

echo "[1/2] Removing the Python environment (.venv) ..."
if [ -d "$ROOT/.venv" ]; then
    rm -rf "$ROOT/.venv"
    echo "      done."
else
    echo "      nothing to remove (.venv not found)."
fi

echo "[2/2] Removing the macOS firewall rule start_server.command added ..."
if [ -x "$SFW" ] && [ -n "$PYBIN" ] && "$SFW" --listapps 2>/dev/null | grep -qF "$PYBIN"; then
    echo "      macOS will ask for this Mac's login password (Cancel just leaves the rule; harmless)."
    if osascript -e 'on run argv' \
                 -e 'do shell script (item 1 of argv) with administrator privileges with prompt "Lego server uninstall: remove its Python from the macOS firewall allow-list."' \
                 -e 'end run' "'$SFW' --remove '$PYBIN'" >/dev/null; then
        echo "      done."
    else
        echo "      skipped (cancelled/failed) - the leftover rule is harmless."
    fi
else
    echo "      nothing to remove (no rule found for this package's Python)."
fi

echo
echo "Uninstall complete. Your data (study_logs, uploads, collected/) was NOT touched,"
echo "and the Quest headset app was NOT uninstalled."
echo "To reinstall, just double-click start_server.command again (it re-creates .venv)."
read -r _
