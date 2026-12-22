#!/usr/bin/env bash
# Copyright (C) 2026 SalSoftware
# SPDX-License-Identifier: AGPL-3.0-or-later
#
# Publishes SalPDF.Desktop self-contained for one RID and packs it with Velopack (vpk, pinned in dotnet-tools.json):
#   Windows: SalPDF-<rid>-<version>-Setup.exe (+ portable zip)   Linux: .AppImage   macOS: .pkg + portable zip, plus a .dmg
# Windows also gets SalPDF-<rid>-<version>-Installer.exe: the setup wizard (src/SalPDF.Setup) with that Setup.exe inside. It removes
# 0.28 and older copies, lets the user pick the folder and offers to make SalPDF the default PDF app.
# Each RID is its own Velopack channel, so an installed app only receives updates for its own OS/architecture.
#
#   bash packaging/pack.sh <rid> <version>      e.g. bash packaging/pack.sh linux-x64 0.1.0-ci.12
#   SALPDF_NO_PORTABLE=1 bash packaging/pack.sh win-x64 <version>   Setup.exe only, no portable zip (test builds)
#
# Needs the native engine in native/build/<rid> (native/build-mupdf.sh or native/build-mupdf-windows.ps1); the build
# fails if it is missing, so no installer ever ships without its PDF engine.
# Output: artifacts/releases/<rid>/
set -euo pipefail
RID="${1:?rid}"; VERSION="${2:?version}"
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
cd "$ROOT"
NATIVE="native/build/$RID"
PUBLISH="artifacts/publish/$RID"
OUT="artifacts/releases/$RID"
PACK_ID="SalPDF"
# Reverse-DNS id of the macOS bundle. Changing it later breaks updates of installed copies.
BUNDLE_ID="io.github.leowidodo.salpdf"

case "$RID" in
  win-*)   EXE="SalPDF.exe"; NATIVE_LIB="salpdf_mupdf.dll" ;;
  linux-*) EXE="SalPDF";     NATIVE_LIB="libsalpdf_mupdf.so" ;;
  osx-*)   EXE="SalPDF";     NATIVE_LIB="libsalpdf_mupdf.dylib" ;;
  *) echo "unsupported rid $RID" >&2; exit 2 ;;
esac
[ -f "$NATIVE/$NATIVE_LIB" ] || { echo "missing $NATIVE/$NATIVE_LIB - build the native engine first" >&2; exit 1; }

rm -rf "$PUBLISH" "$OUT"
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

args=(pack --packId "$PACK_ID" --packVersion "$VERSION" --packDir "$PUBLISH" --mainExe "$EXE"
      --packTitle "SalPDF" --packAuthors "SalSoftware" --runtime "$RID" --channel "$RID" --outputDir "$OUT")
# Icons are made from the vector logo by tools/SalPDF.IconGen (one format per OS).
case "$RID" in
  win-*)   args+=(--icon src/SalPDF.UI/Assets/salpdf.ico)
           if [ "${SALPDF_NO_PORTABLE:-0}" = 1 ]; then args+=(--noPortable); fi ;;
  linux-*) args+=(--categories "Office;Viewer" --icon src/SalPDF.UI/Assets/salpdf-256.png) ;;
  osx-*)   args+=(--bundleId "$BUNDLE_ID" --icon packaging/icons/salpdf.icns) ;;
esac
# What is new, in a few points: the app shows them in its window about this version (it reads them from the update feed).
NOTES="artifacts/publish/$RID-notes.md"
for python in python3 python; do
  "$python" packaging/release-notes.py packaging/changelog.json "$VERSION" --short > "$NOTES" 2> /dev/null && break
done || true
if [ -s "$NOTES" ]; then args+=(--releaseNotes "$NOTES")
else echo "::warning title=no highlights::packaging/changelog.json has no entry for $VERSION: the update window shows no news"; fi
dotnet tool restore
dotnet vpk "${args[@]}"

# Windows: the setup wizard, one file, with the Velopack Setup.exe embedded (it runs it to install, so updates still work).
if [[ "$RID" == win-* ]]; then
  setup=$(ls "$OUT"/*-Setup.exe | head -1)
  WIZARD="artifacts/publish/$RID-installer"
  rm -rf "$WIZARD"
  dotnet publish src/SalPDF.Setup -c Release -r "$RID" --self-contained true \
    -p:PublishSingleFile=true -p:PublishTrimmed=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true \
    -p:Version="$VERSION" -p:SalPdfSetupPayload="$ROOT/$setup" -o "$WIZARD"
  [ -f "$WIZARD/SalPDF.Setup.exe" ] || { echo "setup wizard publish lacks SalPDF.Setup.exe" >&2; exit 1; }
  cp "$WIZARD/SalPDF.Setup.exe" "$OUT/$PACK_ID-$RID-Installer.exe"
fi

# macOS: also a drag-to-Applications .dmg made from the portable .app (Velopack itself builds .pkg + zip).
if [[ "$RID" == osx-* ]]; then
  portable=$(ls "$OUT"/*Portable.zip | head -1)
  stage="$(mktemp -d)"
  ditto -x -k "$portable" "$stage"
  ln -s /Applications "$stage/Applications"
  hdiutil create -volname "SalPDF" -srcfolder "$stage" -ov -format UDZO "$OUT/SalPDF-$RID.dmg"
  rm -rf "$stage"
fi
# The version in the name of every download (SalPDF-win-x64-0.29.3-Installer.exe). vpk has no option for it; what it uploads
# is listed in assets.<rid>.json, so the names change there too. Update packages (.nupkg) have the version already.
for file in "$OUT/$PACK_ID-$RID"[-.]*; do
  [ -f "$file" ] || continue
  old="$(basename "$file")"; new="$PACK_ID-$RID-$VERSION${old#"$PACK_ID-$RID"}"
  mv "$file" "$OUT/$new"
  sed "s|\"$old\"|\"$new\"|g" "$OUT/assets.$RID.json" > "$OUT/assets.tmp" && mv "$OUT/assets.tmp" "$OUT/assets.$RID.json"
done
ls -la "$OUT"
