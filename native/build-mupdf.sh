#!/usr/bin/env bash
# Copyright (C) 2026 Leo R Widodo
# SPDX-License-Identifier: AGPL-3.0-or-later
#
# Builds MuPDF (AGPL-3.0, pinned tag) statically together with native/shim/salpdf_mupdf.c into ONE shared library
# per RID (docs/adr/0001-pdf-engine.md). Linux and macOS; Windows uses native/build-mupdf-windows.ps1.
#
# Output: native/build/<rid>/{libsalpdf_mupdf.so | libsalpdf_mupdf.dylib, BUILDINFO.txt, SHA256SUMS}
# Env: MUPDF_TAG, SALPDF_BUILD_ROOT (where the MuPDF clone lives), CC, JOBS.
set -euo pipefail
MUPDF_TAG="${MUPDF_TAG:-1.28.7}"
HERE="$(cd "$(dirname "$0")" && pwd)"
ROOT="${SALPDF_BUILD_ROOT:-$HERE/build/src}"
SRC="$ROOT/mupdf-$MUPDF_TAG"
CC="${CC:-cc}"
OS="$(uname -s)"
case "$OS-$(uname -m)" in
  Linux-x86_64) RID=linux-x64 ;; Linux-aarch64|Linux-arm64) RID=linux-arm64 ;;
  Darwin-x86_64) RID=osx-x64 ;; Darwin-arm64) RID=osx-arm64 ;;
  *) echo "unsupported host $OS-$(uname -m)" >&2; exit 1 ;;
esac
JOBS="${JOBS:-$( (nproc || sysctl -n hw.ncpu) 2>/dev/null)}"
OUT="$HERE/build/$RID"
# Fallback fonts trimmed for size (gate 6); basic CJK stays. Keep in sync with build-mupdf-windows.ps1.
FONT_FLAGS="-DTOFU_CJK_EXT -DTOFU_EMOJI -DTOFU_HISTORIC -DTOFU_SIL"

mkdir -p "$ROOT" "$OUT"
if [ ! -d "$SRC/.git" ]; then
  git clone -q --depth 1 --branch "$MUPDF_TAG" --recurse-submodules --shallow-submodules \
    https://github.com/ArtifexSoftware/mupdf.git "$SRC"
fi
COMMIT="$(git -C "$SRC" rev-parse HEAD)"
# Fixes to the pinned MuPDF (native/patches, each explains itself), applied once. Keep in sync with build-mupdf-windows.ps1.
PATCHES=""
for patch in "$HERE"/patches/*.patch; do
  [ -e "$patch" ] || continue
  git -C "$SRC" apply --reverse --check "$patch" 2>/dev/null || git -C "$SRC" apply "$patch"
  PATCHES="$PATCHES $(basename "$patch")"
done

# tesseract=yes builds Tesseract + Leptonica (Apache-2.0 / BSD-2) from MuPDF's thirdparty tree for OCR. They are C++, so
# the shared library links the C++ runtime (libstdc++ statically on Linux, the system libc++ on macOS).
LIBDIR="build/salpdf-release-ocr"
make -C "$SRC" -j"$JOBS" build=release tesseract=yes OUT="$LIBDIR" \
  XCFLAGS="-fPIC -ffunction-sections -fdata-sections -fvisibility=hidden $FONT_FLAGS" libs
LIBS=("$SRC/$LIBDIR/libmupdf.a")
[ -f "$SRC/$LIBDIR/libmupdf-third.a" ] && LIBS+=("$SRC/$LIBDIR/libmupdf-third.a")

rm -f "$OUT"/*
# Export only the salpdf_* API; everything from the static MuPDF/third-party archives stays internal.
EXPORTS="$(mktemp)"
if [ "$OS" = "Darwin" ]; then
  LIB="$OUT/libsalpdf_mupdf.dylib"
  echo '_salpdf_*' > "$EXPORTS"
  "$CC" -O2 -fPIC -dynamiclib -fvisibility=hidden -I"$SRC/include" "$HERE/shim/salpdf_mupdf.c" "${LIBS[@]}" \
    -lc++ -Wl,-dead_strip -Wl,-exported_symbols_list,"$EXPORTS" -install_name @rpath/libsalpdf_mupdf.dylib -o "$LIB"
  strip -x "$LIB"
else
  LIB="$OUT/libsalpdf_mupdf.so"
  echo '{ global: salpdf_*; local: *; };' > "$EXPORTS"
  "$CC" -O2 -fPIC -shared -fvisibility=hidden -I"$SRC/include" "$HERE/shim/salpdf_mupdf.c" "${LIBS[@]}" \
    -Wl,-Bstatic -lstdc++ -Wl,-Bdynamic -lm -lpthread -Wl,--gc-sections -Wl,--version-script="$EXPORTS" -Wl,-z,defs -Wl,-s -o "$LIB"
fi
rm -f "$EXPORTS"

{
  echo "rid: $RID"
  echo "mupdf: $MUPDF_TAG ($COMMIT)"
  echo "compiler: $("$CC" --version | head -1)"
  echo "font flags: $FONT_FLAGS"
  echo "patches:${PATCHES:- none}"
  echo "shim sha256: $( (sha256sum "$HERE/shim/salpdf_mupdf.c" 2>/dev/null || shasum -a 256 "$HERE/shim/salpdf_mupdf.c") | cut -d' ' -f1)"
} > "$OUT/BUILDINFO.txt"
( cd "$OUT" && (sha256sum * 2>/dev/null || shasum -a 256 *) > SHA256SUMS )
cat "$OUT/BUILDINFO.txt"
ls -la "$OUT"
