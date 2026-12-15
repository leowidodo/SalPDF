#!/usr/bin/env bash
# Copyright (C) 2026 Leo R Widodo
# SPDX-License-Identifier: AGPL-3.0-or-later
#
# Runs tests on libraries trimmed as in the published application (src/SalPDF.Desktop: PublishTrimmed, partial): code the
# trimmer removed by mistake fails only at run time, so "dotnet test", which is not trimmed, would not notice.
#
#   SALPDF_TESSDATA=<dir> bash packaging/test-trimmed.sh <rid> [test project ...]     default: SalPDF.UI.Tests SalPDF.Conversion.Tests
set -euo pipefail
RID="${1:?rid}"; shift
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
cd "$ROOT"
[ $# -gt 0 ] || set -- SalPDF.UI.Tests SalPDF.Conversion.Tests
export SALPDF_REQUIRE_MUPDF=1
status=0
for project in "$@"; do
  out="artifacts/test-trimmed/$RID/$project" # inside the repository: the tests look for tests/corpus above them
  rm -rf "$out"
  # The lock files of the test projects do not list the trimmer; versions stay pinned in Directory.Packages.props.
  dotnet publish "tests/$project" -c Release -r "$RID" --self-contained true -p:SalPdfTrimmedTests=true \
    -p:RestoreLockedMode=false -p:SalPdfMuPdfDir="$ROOT/native/build/$RID" -o "$out"
  echo "== $project, trimmed"
  "$out/$project" || status=1
done
# The restore above may have added the trimmer to the lock files; the package is built with the committed ones.
if [ "${CI:-}" = true ]; then git checkout -- '*packages.lock.json'; fi
exit $status
