#!/usr/bin/env bash
# Copyright (C) 2026 SalSoftware
# SPDX-License-Identifier: AGPL-3.0-or-later
#
# Publishes SalPDF.Desktop self-contained for one RID into artifacts/publish/<rid>: what every package is made of
# (packaging/pack.sh: the installers, packaging/msix.sh: the Microsoft Store package).
#
#   bash packaging/publish.sh <rid> <version>
#
# Needs the native engine in native/build/<rid> (native/build-mupdf.sh or native/build-mupdf-windows.ps1); the build
# fails if it is missing, so no package ever ships without its PDF engine.
set -euo pipefail
RID="${1:?rid}"; VERSION="${2:?version}"
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
cd "$ROOT"
NATIVE="native/build/$RID"
PUBLISH="artifacts/publish/$RID"
case "$RID" in
  win-*)   EXE="SalPDF.exe"; NATIVE_LIB="salpdf_mupdf.dll" ;;
  linux-*) EXE="SalPDF";     NATIVE_LIB="libsalpdf_mupdf.so" ;;
  osx-*)   EXE="SalPDF";     NATIVE_LIB="libsalpdf_mupdf.dylib" ;;
  *) echo "unsupported rid $RID" >&2; exit 2 ;;
esac
[ -f "$NATIVE/$NATIVE_LIB" ] || { echo "missing $NATIVE/$NATIVE_LIB - build the native engine first" >&2; exit 1; }

rm -rf "$PUBLISH" "$PUBLISH.version"
# ReadyToRun: the app code is compiled ahead of time, so the window (and a double-clicked PDF) opens much sooner.
# Only for what starting needs, and trimmed: see src/SalPDF.Desktop/SalPDF.Desktop.csproj.
dotnet publish src/SalPDF.Desktop -c Release -r "$RID" --self-contained true \
  -p:Version="$VERSION" -p:SalPdfMuPdfDir="$ROOT/$NATIVE" -p:PublishReadyToRun=true -o "$PUBLISH"
for f in "$EXE" "$NATIVE_LIB" LICENSE.txt THIRD-PARTY-NOTICES.md; do
  [ -f "$PUBLISH/$f" ] || { echo "publish output lacks $f" >&2; exit 1; }
done
cp "$NATIVE/BUILDINFO.txt" "$PUBLISH/salpdf_mupdf.BUILDINFO.txt"
# OCR language files (verified SHA-256), next to the executable as SalPDF.Desktop expects (tessdata/).
bash packaging/fetch-tessdata.sh "$PUBLISH/tessdata"
# Which version this is: msix.sh does not pack a folder left over from another one.
echo "$VERSION" > "$PUBLISH.version"
