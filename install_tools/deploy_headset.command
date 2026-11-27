#!/bin/bash
# ==================================================================================
#  deploy_headset.command  —  macOS: install the app + switch adb to WiFi (participant Mac).
#
#  Double-click with the headset plugged into this Mac via USB.
#  First run installs the app AND enables WiFi adb so the server can capture after you
#  unplug. After every headset REBOOT: plug USB and run again (it skips the install if
#  the app is already there and just re-establishes WiFi adb).
#
#  Steps:  1) plug the headset into this Mac with the USB cable
#          2) put the headset on and tap "Allow" / "Always allow USB debugging"
#          3) double-click this file  4) when it says so, unplug the cable
#
#  Gatekeeper: if the first double-click is blocked, right-click -> Open -> Open.
# ==================================================================================
set -u

PKG="com.ziangchen.legoassembly"

cd "$(dirname "$0")" || { echo "[ERROR] cannot cd to script dir"; read -r _; exit 1; }
ROOT="$PWD"

# ---- de-quarantine + locate adb ----
[ -d "$ROOT/platform-tools" ] && xattr -dr com.apple.quarantine "$ROOT/platform-tools" 2>/dev/null
ADB=""
if [ -x "$ROOT/platform-tools/adb" ]; then ADB="$ROOT/platform-tools/adb"
elif command -v adb >/dev/null 2>&1; then ADB="$(command -v adb)"; fi
if [ -z "$ADB" ]; then echo "[ERROR] adb not found (bundled platform-tools / PATH)."; read -r _; exit 1; fi

# ---- wait for a USB-connected headset (~60s). USB serials have NO colon; WiFi serials do. ----
echo "[1/5] Waiting for the headset over USB (plug in + approve \"Allow USB debugging\")..."
USB=""
for _ in $(seq 1 30); do
    USB="$("$ADB" devices | awk 'NR>1 && $2=="device"{print $1}' | grep -v ':' | head -1)"
    [ -n "$USB" ] && break
    sleep 2
done
if [ -z "$USB" ]; then
    echo "[ERROR] No headset detected over USB. Plug it in, approve USB debugging, then run again."
    read -r _; exit 1
fi
echo "      USB device: $USB"

# ---- install the app only if it isn't already installed ----
if "$ADB" -s "$USB" shell pm list packages 2>/dev/null | grep -qF "$PKG"; then
    echo "[2/5] App already installed — skipping install."
else
    APK="$(ls -t "$ROOT"/*.apk 2>/dev/null | head -1)"
    if [ -z "$APK" ]; then
        echo "[ERROR] No .apk found next to this script. Put the built APK here and run again."
        read -r _; exit 1
    fi
    echo "[2/5] Installing $APK ..."
    "$ADB" -s "$USB" install -r "$APK" || { echo "[ERROR] APK install failed."; read -r _; exit 1; }
fi

# ---- switch to WiFi adb ----
echo "[3/5] Enabling WiFi adb (tcpip 5555)..."
"$ADB" -s "$USB" tcpip 5555

# `tcpip` restarts adbd on the headset, so the USB connection drops for a few
# seconds — retry the IP read until the device is back (up to ~20s).
echo "[4/5] Reading the headset's WiFi IP..."
WIFI=""
for _ in $(seq 1 10); do
    sleep 2
    WIFI="$("$ADB" -s "$USB" shell ip route 2>/dev/null | grep -o 'src [0-9.]*' | awk '{print $2}' | head -1)"
    # Fallback: "no internet" WiFi (captive-portal check blocked, common in China) can
    # leave the main route table empty even though wlan0 still has an IP.
    if [ -z "$WIFI" ]; then
        WIFI="$("$ADB" -s "$USB" shell ip -4 addr show wlan0 2>/dev/null | grep -o 'inet [0-9.]*' | awk '{print $2}' | head -1)"
    fi
    [ -n "$WIFI" ] && break
done
if [ -z "$WIFI" ]; then
    echo "[ERROR] Could not read the headset's WiFi IP. Is the headset on WiFi?"
    read -r _; exit 1
fi
echo "      WiFi address: $WIFI:5555"
"$ADB" connect "$WIFI:5555"

# The WiFi connection needs its own debugging authorization when the USB prompt
# was approved without "Always allow from this computer" — poll for up to 60s.
STATE=""
HINTED=""
for _ in $(seq 1 30); do
    STATE="$("$ADB" devices | awk -v d="$WIFI:5555" '$1==d{print $2}')"
    [ "$STATE" = "device" ] && break
    if [ "$STATE" = "unauthorized" ] && [ -z "$HINTED" ]; then
        echo "      Headset shows UNAUTHORIZED: put the headset on and tap"
        echo "      \"Always allow from this computer\" -> Allow. Waiting up to 60s..."
        HINTED=1
    fi
    sleep 2
    "$ADB" connect "$WIFI:5555" >/dev/null 2>&1
done
if [ "$STATE" != "device" ]; then
    echo "[WARN] $WIFI:5555 is still '${STATE:-not connected}'. Approve the debugging"
    echo "       prompt in the headset, then run this script again."
fi

echo "[5/5] Device list:"
"$ADB" devices -l
echo
echo "Done. Once $WIFI:5555 shows as 'device' above, you can UNPLUG the USB cable."
read -r _
