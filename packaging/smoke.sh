#!/usr/bin/env bash
# Copyright (C) 2026 Leo R Widodo
# SPDX-License-Identifier: AGPL-3.0-or-later
#
# Starts the published application (artifacts/publish/<rid>, what pack.sh packs): it must read text from a PDF on the
# command line, and open its window with that PDF. Uses the settings folder of the account, so meant for CI.
#
#   bash packaging/smoke.sh <rid>
set -euo pipefail
RID="${1:?rid}"
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
cd "$ROOT"
APP="$ROOT/artifacts/publish/$RID/SalPDF"
PDF="$ROOT/tests/corpus/letter/letter-01/source.pdf"
case "$RID" in
  win-*)   APP="$APP.exe"; PDF="$(cygpath -w "$PDF")"; LOGS="$(cygpath -u "$APPDATA")/SalPDF/logs" ;;
  osx-*)   LOGS="$HOME/Library/Application Support/SalPDF/logs" ;;
  *)       LOGS="${XDG_CONFIG_HOME:-$HOME/.config}/SalPDF/logs" ;;
esac
work="$(mktemp -d)"
text="$work/text.txt"; target="$text"
case "$RID" in win-*) target="$(cygpath -w "$text")" ;; esac
"$APP" extract-text "$PDF" --format text --output "$target"
[ -s "$text" ] || { echo "extract-text wrote no text" >&2; exit 1; }
echo "extract-text: $(wc -c < "$text") bytes"

run=("$APP" "$PDF")
case "$RID" in
  linux-*) if [ -z "${DISPLAY:-}" ]; then run=(xvfb-run -a "${run[@]}"); fi ;;
esac
# The log of the day may hold the starts of earlier runs: only a line more than before counts.
started() { cat "$LOGS"/*.log 2>/dev/null | grep "Window shown" || true; }
before="$(started | wc -l)"
"${run[@]}" > "$work/out.txt" 2>&1 &
pid=$!
shown=""
for _ in $(seq 1 90); do
  shown="$(started | tail -n +$((before + 1)) | tail -1)"
  [ -z "$shown" ] || break
  kill -0 "$pid" 2>/dev/null || break
  sleep 1
done
sleep 3 # the PDF's first page is drawn after the window shows
alive=no; kill -0 "$pid" 2>/dev/null && alive=yes
kill "$pid" 2>/dev/null || true
wait "$pid" 2>/dev/null || true
echo "window: ${shown:-not shown}; still running after 3 s: $alive"
if [ -z "$shown" ] || [ "$alive" = no ] || grep -qi "unhandled exception" "$work/out.txt"; then
  cat "$work/out.txt" >&2
  tail -n 40 "$LOGS"/*.log >&2 2>/dev/null || true
  exit 1
fi
