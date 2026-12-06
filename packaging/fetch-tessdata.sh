#!/usr/bin/env bash
# Copyright (C) 2026 Leo R Widodo
# SPDX-License-Identifier: AGPL-3.0-or-later
#
# Downloads the Tesseract language files SalPDF ships for OCR on scanned pages: tessdata_fast 4.1.0 (Apache-2.0),
# Indonesian and English, the same files as SalPDF 0.28. Each file is checked against its pinned SHA-256 (also pinned
# in src/SalPDF.UI/Services/OcrData.cs, which refuses any other file at run time); a mismatch fails the build.
#
#   bash packaging/fetch-tessdata.sh <directory>
#   SALPDF_TESSDATA_CACHE=<dir> bash packaging/fetch-tessdata.sh <directory>   copy from a local folder (offline builds);
#                                                                              the same SHA-256 check applies
set -euo pipefail
DEST="${1:?directory}"
BASE="https://github.com/tesseract-ocr/tessdata_fast/raw/4.1.0"
# bash 3.2 (macOS) has no associative arrays.
expected() {
  case "$1" in
    ind) echo 69786901da87ab8766c1ea7fbb10b28f2110c14da3f6c8f2735df131fba95d88 ;;
    eng) echo 7d4322bd2a7749724879683fc3912cb542f19906c83bcc1a52132556427170b2 ;;
  esac
}
# Hash from stdin: with a path argument Git Bash's sha256sum escapes backslashes in the output ("\<hash>").
sha256() { if command -v sha256sum >/dev/null; then sha256sum < "$1" | cut -c1-64; else shasum -a 256 < "$1" | cut -c1-64; fi; }

mkdir -p "$DEST"
for lang in ind eng; do
  file="$DEST/$lang.traineddata"
  cached="${SALPDF_TESSDATA_CACHE:-}/$lang.traineddata"
  if [ -n "${SALPDF_TESSDATA_CACHE:-}" ] && [ -f "$cached" ] && [ ! -f "$file" ]; then cp "$cached" "$file"; fi
  if [ ! -f "$file" ] || [ "$(sha256 "$file")" != "$(expected "$lang")" ]; then
    curl -fsSL --retry 3 -o "$file.part" "$BASE/$lang.traineddata"
    mv "$file.part" "$file"
  fi
  actual="$(sha256 "$file")"
  if [ "$actual" != "$(expected "$lang")" ]; then
    rm -f "$file"
    echo "SHA-256 mismatch for $lang.traineddata: $actual" >&2
    exit 1
  fi
done
cat > "$DEST/README.txt" <<'TXT'
Tesseract language data (tessdata_fast 4.1.0): ind.traineddata, eng.traineddata.
Copyright Google LLC and the Tesseract OCR contributors. Licensed under the Apache License 2.0.
Source: https://github.com/tesseract-ocr/tessdata_fast/tree/4.1.0
TXT
echo "tessdata ready in $DEST"
