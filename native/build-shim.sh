#!/usr/bin/env bash
# Copyright (C) 2026 Leo R Widodo
# SPDX-License-Identifier: AGPL-3.0-or-later
#
# SPIKE-001 experiment: builds native/shim/salpdf_mupdf.c against an existing MuPDF shared build (Linux/macOS).
# Usage: bash native/build-shim.sh <mupdf-source-dir> <out-dir containing libmupdf.so.N or libmupdf.dylib>
set -euo pipefail
SRC="$1"; OUT="$2"
HERE="$(cd "$(dirname "$0")" && pwd)"
CC="${CC:-cc}"
if [ "$(uname -s)" = "Darwin" ]; then
  LIB=$(ls "$OUT"/libmupdf.dylib "$OUT"/libmupdf.*.dylib 2>/dev/null | grep -v cpp | head -1)
  "$CC" -O2 -fPIC -shared -fvisibility=hidden -I"$SRC/include" "$HERE/shim/salpdf_mupdf.c" "$LIB" \
    -Wl,-rpath,@loader_path -install_name @rpath/libsalpdf_mupdf.dylib -o "$OUT/libsalpdf_mupdf.dylib"
else
  LIB=$(ls "$OUT"/libmupdf.so.* | grep -v cpp | head -1)
  "$CC" -O2 -fPIC -shared -fvisibility=hidden -I"$SRC/include" "$HERE/shim/salpdf_mupdf.c" "$LIB" \
    -Wl,-rpath,'$ORIGIN' -o "$OUT/libsalpdf_mupdf.so"
fi
ls -la "$OUT"/libsalpdf_mupdf.*
