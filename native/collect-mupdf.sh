#!/usr/bin/env bash
# Copyright (C) 2026 Leo R Widodo
# SPDX-License-Identifier: AGPL-3.0-or-later
#
# Collects the runtime files of a mupdfwrap C# build into native/build/<rid>/ (the layout spike/MuPdf.props expects):
# mupdf.cs + mupdfcsharp.{so,dll} + libmupdf/libmupdfcpp (.so.N / .dylib / mupdfcpp*.dll) + SHA256SUMS.
# Usage: bash native/collect-mupdf.sh <rid> <mupdf-source-dir>
set -euo pipefail
rid="$1"; src="$2"
out="$(cd "$(dirname "$0")" && pwd)/build/$rid"
rm -rf "$out"; mkdir -p "$out"
cp -v "$src/platform/csharp/mupdf.cs" "$out/"
dirs=()
for d in "$src/build" "$src/platform/win32"; do [ -d "$d" ] && dirs+=("$d"); done
find "${dirs[@]}" -type f \
  \( -name 'libmupdf*.so.*' -o -name 'mupdfcsharp.*' -o -name 'libmupdf*.dylib' -o -name 'mupdf*.dll' \) \
  -not -path '*/obj/*' -not -path '*Debug*' -not -name '*.cmd' -not -name '*.in' -not -name '*.cs' \
  -not -name '*.pdb' -not -name '*.lib' -not -name '*.exp' -not -name '*.o' -print0 |
  while IFS= read -r -d '' f; do cp -vL "$f" "$out/"; done
cd "$out"
if command -v sha256sum >/dev/null; then sha256sum * > SHA256SUMS; else shasum -a 256 * > SHA256SUMS; fi
ls -la
