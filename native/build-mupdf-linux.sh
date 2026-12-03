#!/usr/bin/env bash
# Copyright (C) 2026 Leo R Widodo
# SPDX-License-Identifier: AGPL-3.0-or-later
#
# SPIKE-001: builds MuPDF (AGPL-3.0) + its official SWIG C# bindings on Linux from a pinned tag.
# Output: native/build/linux-<x64|arm64>/{libmupdf.so.N, libmupdfcpp.so.N, mupdfcsharp.so, mupdf.cs, SHA256SUMS}
# (directory named after the .NET RID so spike/MuPdf.props finds it via NETCoreSdkRuntimeIdentifier)
set -euo pipefail
MUPDF_TAG="${MUPDF_TAG:-1.28.7}"
HERE="${SALPDF_NATIVE_DIR:-$(cd "$(dirname "$0")" && pwd)}"
SRC="${SALPDF_BUILD_ROOT:-$HERE/build/linux-src}/mupdf-$MUPDF_TAG"
case "$(uname -m)" in x86_64) ARCH=x64 ;; aarch64|arm64) ARCH=arm64 ;; *) ARCH="$(uname -m)" ;; esac
OUT="$HERE/build/linux-$ARCH"
mkdir -p "$(dirname "$SRC")" "$OUT"
cd "$(dirname "$SRC")"
if [ ! -d "$SRC/.git" ]; then
  git clone -q --depth 1 --branch "$MUPDF_TAG" --recurse-submodules --shallow-submodules \
    https://github.com/ArtifexSoftware/mupdf.git "$SRC"
fi
cd "$SRC"
echo "mupdf commit: $(git rev-parse HEAD)"
python3 -m venv .venv
. .venv/bin/activate
python -m pip install -q -U pip libclang swig setuptools
# Minimal `unzip -q -d DIR FILE` shim when unzip is not installed (MuPDF's docx template step needs it).
if ! command -v unzip >/dev/null; then
  cat > .venv/bin/unzip <<'PYEOF'
#!/usr/bin/env python3
import sys, zipfile
args = [a for a in sys.argv[1:] if a != "-q"]
dest = args[args.index("-d") + 1] if "-d" in args else "."
archive = [a for a in args if a not in ("-d", dest)][0]
zipfile.ZipFile(archive).extractall(dest)
PYEOF
  chmod +x .venv/bin/unzip
fi
echo "libclang $(pip show libclang | awk '/^Version/{print $2}'), swig $(swig -version | awk '/Version/{print $3}')"
# m: libmupdf.so, 0: C++ source, 1: libmupdfcpp.so, 2: SWIG C# source, 3: compile SWIG glue
python scripts/mupdfwrap.py -d build/shared-release -b -j "$(nproc)" --csharp m0123
# Only the SONAME files are needed at runtime: mupdfcsharp.so has RUNPATH=$ORIGIN and NEEDs libmupdf{,cpp}.so.N.
rm -f "$OUT"/*
for f in build/shared-release/libmupdf.so.* build/shared-release/libmupdfcpp.so.* build/shared-release/mupdfcsharp.so; do
  case "$f" in *.cmd|*.in) continue ;; esac
  cp -vL "$f" "$OUT"/
done
cp -v platform/csharp/mupdf.cs "$OUT"/
( cd "$OUT" && sha256sum * > SHA256SUMS )
ls -la "$OUT"
