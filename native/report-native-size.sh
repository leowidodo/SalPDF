#!/usr/bin/env bash
# Copyright (C) 2026 Leo R Widodo
# SPDX-License-Identifier: AGPL-3.0-or-later
#
# SPIKE-001 gate 6: reports the native MuPDF runtime size of one RID (gate: <= 40 MB) as a CI notice annotation.
# Usage: bash native/report-native-size.sh <dir> <rid>
set -euo pipefail
dir="$1"; rid="$2"
total=0; lines=""
for f in "$dir"/*; do
  case "$f" in *.cs|*SHA256SUMS|*BUILDINFO.txt) continue ;; esac
  [ -f "$f" ] || continue
  size=$(wc -c < "$f" | tr -d ' ')
  total=$((total + size))
  lines="$lines$(basename "$f"): $size bytes%0A"
done
mb=$(awk -v t="$total" 'BEGIN { printf "%.1f", t / 1048576 }')
verdict=$(awk -v t="$total" 'BEGIN { print (t <= 40 * 1048576) ? "PASS" : "FAIL" }')
echo "::notice title=gate6 $rid native size::${lines}total: $mb MB (gate <= 40 MB: $verdict)"
echo "$rid native runtime: $mb MB ($verdict)"
