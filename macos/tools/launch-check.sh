#!/bin/bash
#
# Starts the app of make-universal-app.sh twice, from the terminal and as the Finder does, and
# checks that it is still running after 15 seconds as the executable for this Mac.
#
# Usage: macos/tools/launch-check.sh <MDPlayer4Mac.app>

set -euo pipefail

APP="$(cd "$1" && pwd -P)"
WANT="$APP/Contents/MacOS/MDPlayer4Mac-$(uname -m)"
LOG="$(mktemp)"

"$APP/Contents/MacOS/MDPlayer4Mac" > "$LOG" 2>&1 &
PID=$!
sleep 15
if ! kill -0 "$PID" 2>/dev/null; then
    echo "error: the app ended within 15 seconds." >&2
    cat "$LOG"
    exit 1
fi
RUNNING="$(ps -o command= -p "$PID")"
kill "$PID"
wait "$PID" 2>/dev/null || true
case "$RUNNING" in
    "$WANT"*) echo "From the terminal: running after 15 seconds as $(basename "$WANT")." ;;
    *) echo "error: running as '$RUNNING', not '$WANT'." >&2; exit 1 ;;
esac

open -n "$APP"
sleep 15
if ! PID="$(pgrep -f "^$WANT")"; then
    echo "error: opened as the Finder does, the app is not running after 15 seconds." >&2
    exit 1
fi
echo "Opened as the Finder does: running after 15 seconds as $(basename "$WANT")."
lsappinfo info -only name,bundleid,bundlepath,arch "$(lsappinfo find pid="$PID")" || true
kill "$PID"
