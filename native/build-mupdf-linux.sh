#!/usr/bin/env bash
# Copyright (C) 2026 Leo R Widodo
# SPDX-License-Identifier: AGPL-3.0-or-later
#
# SPIKE-001: builds MuPDF (AGPL-3.0) + its official SWIG C# bindings on Linux from a pinned tag.
# Output: native/build/linux-<arch>/{libmupdf.so*, libmupdfcpp.so*, mupdfcsharp.so, mupdf.cs}
set -euo pipefail
MUPDF_TAG="${MUPDF_TAG:-1.28.7}"
HERE="${SALPDF_NATIVE_DIR:-$(cd "$(dirname "$0")" && pwd)}"
SRC="${SALPDF_BUILD_ROOT:-$HERE/build/linux-src}/mupdf-$MUPDF_TAG"
OUT="$HERE/build/linux-$(uname -m)"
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
cp -v build/shared-release/libmupdf.so* build/shared-release/libmupdfcpp.so* "$OUT"/ 2>/dev/null || true
cp -v build/shared-release/*csharp* "$OUT"/ 2>/dev/null || true
find build/shared-release platform/csharp -maxdepth 2 -name 'mupdf.cs' -exec cp -v {} "$OUT"/ \; 2>/dev/null || true
( cd "$OUT" && sha256sum * > SHA256SUMS )
ls -la "$OUT"
