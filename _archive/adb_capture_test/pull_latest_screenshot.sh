#!/usr/bin/env bash
# Pull the newest Quest composited screenshot (the clear "eyes view") to the PC.
#
# Why this works:
#   - Quest hardware/MQDH screenshots ARE saved, sharp, as the composited eye view.
#   - On disk the FUSE path /sdcard/Oculus/Screenshots/*.jpg often reads 0 bytes.
#   - The real bytes live in MediaStore; read them via `adb exec-out content read`.
#   - exec-out (not `adb shell`) is required so Windows/CRLF translation does NOT
#     corrupt the JPEG binary.
#
# Usage:
#   ./pull_latest_screenshot.sh [output.jpg]
#
set -euo pipefail
export MSYS_NO_PATHCONV=1
export MSYS2_ARG_CONV_EXCL="*"

ADB="${ADB:-/c/Program Files/Unity/Hub/Editor/6000.0.50f1/Editor/Data/PlaybackEngines/AndroidPlayer/SDK/platform-tools/adb.exe}"
OUT="${1:-latest_screenshot.jpg}"

# Find the newest image row in MediaStore under Oculus/Screenshots, sorted by date_added desc.
# We grab _id and _size of the most recent entry.
ROW="$("$ADB" exec-out content query \
  --uri content://media/external/images/media \
  --projection _id:_size:date_added:relative_path \
  --where \"relative_path='Oculus/Screenshots/'\" \
  --sort \"date_added DESC\" 2>/dev/null | head -1)"

if [ -z "$ROW" ]; then
  echo "No screenshot rows found in MediaStore." >&2
  exit 1
fi

ID="$(printf '%s' "$ROW"  | grep -oE '_id=[0-9]+'   | head -1 | cut -d= -f2)"
SIZE="$(printf '%s' "$ROW" | grep -oE '_size=[0-9]+' | head -1 | cut -d= -f2)"

if [ -z "${ID:-}" ]; then
  echo "Could not parse _id from: $ROW" >&2
  exit 1
fi

echo "Newest screenshot: _id=$ID, size=${SIZE:-?} bytes"
"$ADB" exec-out content read --uri "content://media/external/images/media/$ID" > "$OUT"

ACTUAL="$(wc -c < "$OUT" | tr -d ' ')"
echo "Saved -> $OUT ($ACTUAL bytes)"
if [ "$ACTUAL" -lt 1000 ]; then
  echo "WARNING: file is suspiciously small; capture may have failed." >&2
  exit 1
fi
