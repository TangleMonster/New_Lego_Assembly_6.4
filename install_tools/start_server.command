#!/bin/bash
# ==================================================================================
#  start_server.command  —  macOS launcher for the Lego VLM server (participant Mac).
#
#  Double-click in Finder to launch. On FIRST run it bootstraps a self-contained
#  Python 3.12 + all deps via `uv` (no admin, no pre-installed Python needed); later
#  runs reuse the cached environment and start instantly.
#
#  Handles the same landmines as start_server.bat:
#    * points the server at a real adb (bundled platform-tools -> PATH), de-quarantined
#    * clears ONLY stale/offline adb entries (keeps a live WiFi headset)
#    * runs from server/ so ChromaDB finds rag_db/ (CWD-relative)
#    * uses the bundled HF cache (HF_HOME) so whisper/MiniLM don't re-download
#    * copies .env.example -> .env on first run (you still fill the API keys)
#  macOS firewall: on FIRST launch this script allowlists its Python in the macOS
#  application firewall via ONE admin password dialog. This is required: ALF silently
#  drops all LAN/broadcast inbound packets to adhoc-signed binaries like uv's CPython
#  (the "Allow incoming connections?" prompt never even shows), so without the rule the
#  headset can never reach the server. Later launches detect the rule and skip the dialog.
#
#  Gatekeeper: the very first double-click may be blocked ("unidentified developer").
#  If so, right-click this file -> Open -> Open. It only needs that once.
# ==================================================================================
set -u

HTTP_PORT="${HTTP_PORT:-8000}"
DISCOVERY_PORT="${DISCOVERY_PORT:-8001}"

# ---- run from the folder this script lives in (so rag_db/, .env, platform-tools/ resolve) ----
cd "$(dirname "$0")" || { echo "[ERROR] cannot cd to script dir"; read -r _; exit 1; }
ROOT="$PWD"

# ---- sanity: this script MUST sit next to the package's server/ folder (server/server.py) ----
if [ ! -f "$ROOT/server/server.py" ]; then
    echo "[ERROR] Wrong location: there is no server/server.py next to this script."
    echo "        This script is running from:  $ROOT"
    echo "        Run the start_server.command that sits INSIDE the lego_server_package_macos folder"
    echo "        - the one that also contains the 'server' and 'platform-tools' folders."
    read -r _; exit 1
fi

# ---- kill zombie servers from a previous launch (they hold the ports -> Errno 48) ----
#   Closing the Terminal window does not always kill the python underneath; the next
#   launch then fails with "[Errno 48] address already in use" and exits.
STALE_PIDS="$( { lsof -ti tcp:"$HTTP_PORT" -sTCP:LISTEN; lsof -ti udp:"$DISCOVERY_PORT"; } 2>/dev/null | sort -u )"
if [ -n "$STALE_PIDS" ]; then
    echo "[cleanup] ports $HTTP_PORT/$DISCOVERY_PORT already in use - cleaning up stale server processes ..."
    for p in $STALE_PIDS; do
        [ "$p" = "$$" ] && continue
        cmdline="$(ps -p "$p" -o command= 2>/dev/null)"
        case "$cmdline" in
            *server.py*)
                echo "[cleanup]   killing stale PID $p"
                kill -9 "$p" 2>/dev/null ;;
            *)
                echo "[WARN]   port held by a NON-server process (PID $p): $cmdline" ;;
        esac
    done
    sleep 2
    if lsof -ti tcp:"$HTTP_PORT" -sTCP:LISTEN >/dev/null 2>&1; then
        echo "[ERROR] port $HTTP_PORT is still in use by another program."
        echo "        Find it with:  lsof -i tcp:$HTTP_PORT"
        echo "        then close that program and run this script again."
        read -r _; exit 1
    fi
fi

# ---- de-quarantine bundled binaries so macOS lets adb run ----
[ -d "$ROOT/platform-tools" ] && xattr -dr com.apple.quarantine "$ROOT/platform-tools" 2>/dev/null

# ---- locate adb: bundled platform-tools -> PATH ----
ADB=""
if [ -x "$ROOT/platform-tools/adb" ]; then ADB="$ROOT/platform-tools/adb"
elif command -v adb >/dev/null 2>&1; then ADB="$(command -v adb)"; fi
if [ -n "$ADB" ]; then
    echo "[adb] using: $ADB"
    export ADB_PATH="$ADB"
else
    echo "[WARN] adb not found (bundled / PATH). Metacam capture will fail until adb is available."
fi

# ---- ensure uv (self-contained Python + dependency manager) ----
if ! command -v uv >/dev/null 2>&1; then
    export PATH="$HOME/.local/bin:$PATH"
fi
if ! command -v uv >/dev/null 2>&1; then
    echo "[setup] installing uv (one-time, needs internet)..."
    curl -LsSf https://astral.sh/uv/install.sh | sh || { echo "[ERROR] uv install failed"; read -r _; exit 1; }
    export PATH="$HOME/.local/bin:$PATH"
fi

# ---- create the venv + install deps on first run (cached afterwards) ----
if [ ! -x "$ROOT/.venv/bin/python" ]; then
    echo "[setup] creating Python 3.12 environment (first run, needs internet, a few minutes)..."
    uv venv "$ROOT/.venv" --python 3.12 || { echo "[ERROR] uv venv failed"; read -r _; exit 1; }
    uv pip install --python "$ROOT/.venv/bin/python" -r "$ROOT/server/requirements.txt" \
        || { echo "[ERROR] dependency install failed"; read -r _; exit 1; }
fi

# ---- macOS application firewall (ALF): allowlist the venv's Python (one-time admin dialog) ----
#   uv's CPython is only adhoc-signed, so ALF's "automatically allow signed software" does NOT
#   cover it: ALF then SILENTLY drops every non-loopback inbound packet (UDP discovery AND the
#   Quest's TCP connections) - no prompt, no error, tcpdump still shows the packets arriving.
#   Observed even with the firewall toggle OFF (stale filter state), so we always ensure the
#   rule exists and cycle the global state once to force the filter daemon to reload. ALF keys
#   rules on the REAL binary (the venv python is a symlink), hence the realpath below.
SFW="/usr/libexec/ApplicationFirewall/socketfilterfw"
PYBIN="$("$ROOT/.venv/bin/python" -c 'import os,sys;print(os.path.realpath(sys.executable))' 2>/dev/null)"
FW_MARKER="$ROOT/.venv/.firewall_allowlisted"
if [ -x "$SFW" ] && [ -n "$PYBIN" ]; then
    echo "[firewall] server python: $PYBIN"
    NEED_FW_FIX=1
    ALF_APPS="$("$SFW" --listapps 2>/dev/null)"
    if [ -n "$ALF_APPS" ]; then
        # firewall list is readable: trust it over the marker (rule may have been removed since)
        if printf '%s\n' "$ALF_APPS" | grep -F -A1 "$PYBIN" | grep -qi "allow incoming"; then
            NEED_FW_FIX=0
            echo "[firewall] allow-rule already present - OK, no admin prompt needed."
        fi
    elif [ -f "$FW_MARKER" ] && [ "$(cat "$FW_MARKER" 2>/dev/null)" = "$PYBIN" ]; then
        NEED_FW_FIX=0   # list not readable unprivileged on this macOS - trust our marker
        echo "[firewall] previously configured on this machine (marker found) - skipping."
    fi
    if [ "$NEED_FW_FIX" = "1" ]; then
        echo "[firewall] one-time setup: allowing the server's Python through the macOS firewall."
        echo "[firewall] macOS will now ask for this Mac's login password - that is expected."
        FW_STATE_BEFORE="$("$SFW" --getglobalstate 2>/dev/null)"
        FW_CMD="'$SFW' --setglobalstate on; '$SFW' --add '$PYBIN'; '$SFW' --unblockapp '$PYBIN'"
        case "$FW_STATE_BEFORE" in
            *"State = 0"*) FW_CMD="$FW_CMD; '$SFW' --setglobalstate off" ;;  # restore the user's OFF (cycle still reloads the daemon)
        esac
        if osascript -e 'on run argv' \
                     -e 'do shell script (item 1 of argv) with administrator privileges with prompt "Lego server one-time setup: allow its Python through the macOS firewall, so the Quest headset can reach this Mac."' \
                     -e 'end run' "$FW_CMD" >/dev/null; then
            printf '%s' "$PYBIN" > "$FW_MARKER"
            echo "[firewall] done - rule added (persists; no password needed on later launches)."
        else
            echo "[WARN] firewall setup was cancelled or failed. The server will still start, but"
            echo "       the HEADSET MAY NOT REACH IT (macOS silently drops its packets)."
            echo "       Fix by hand in Terminal:"
            echo "         sudo $SFW --add \"$PYBIN\""
            echo "         sudo $SFW --unblockapp \"$PYBIN\""
            echo "       or: System Settings -> Network -> Firewall -> Options -> python -> Allow."
        fi
        case "$FW_STATE_BEFORE" in
            *"State = 2"*)
                echo "[WARN] the macOS firewall is in 'Block all incoming connections' mode - that"
                echo "       mode IGNORES per-app rules. Turn that option off in System Settings ->"
                echo "       Network -> Firewall -> Options, or the headset cannot connect." ;;
        esac
    fi
fi

# ---- use the bundled HF model cache if present (avoids re-downloading whisper + MiniLM) ----
[ -d "$ROOT/hf_cache" ] && export HF_HOME="$ROOT/hf_cache"

# ---- clear only OFFLINE/stale adb entries (keep any live WiFi headset) ----
if [ -n "$ADB" ]; then
    "$ADB" start-server >/dev/null 2>&1
    "$ADB" devices | awk 'NR>1 && $2=="offline"{print $1}' | while read -r dev; do
        echo "[adb] dropping stale entry $dev"; "$ADB" disconnect "$dev" >/dev/null 2>&1
    done
fi

# ---- .env sanity ----
if [ ! -f "$ROOT/server/.env" ]; then
    echo "[WARN] server/.env missing — copying .env.example. FILL IN THE API KEYS before real use."
    cp "$ROOT/server/.env.example" "$ROOT/server/.env"
fi

# ---- open the experimenter monitor page once the server answers /health ----
#   Background poller (up to ~5 min: a first launch may download models before uvicorn binds);
#   opens http://localhost:$HTTP_PORT/monitor in the default browser exactly once.
(
    for _ in $(seq 1 150); do
        if curl -s -m 2 "http://localhost:$HTTP_PORT/health" >/dev/null 2>&1; then
            open "http://localhost:$HTTP_PORT/monitor"
            break
        fi
        sleep 2
    done
) &

# ---- launch from server/ so rag_db/ resolves ----
export HTTP_PORT DISCOVERY_PORT
echo
echo "[server] http://0.0.0.0:$HTTP_PORT   (discovery UDP $DISCOVERY_PORT)"
echo "[server] monitor page opens at http://localhost:$HTTP_PORT/monitor when the server is ready"
echo "[server] launching ..."
echo
cd "$ROOT/server" || exit 1
"$ROOT/.venv/bin/python" server.py

echo
echo "[server] process exited. Press Return to close."
read -r _
