#!/usr/bin/env bash
# Copyright (C) 2026 SalSoftware
# SPDX-License-Identifier: AGPL-3.0-or-later
#
# The Microsoft Store package (MSIX) of SalPDF for one Windows RID, from artifacts/publish/<rid> (made by pack.sh; published
# here when it is missing or of another version). Runs on Windows; needs makeappx and makepri of the Windows SDK. How to submit it:
# docs/MICROSOFT-STORE.md.
#
#   bash packaging/msix.sh <rid> <version>      e.g. bash packaging/msix.sh win-x64 0.29.3
#
# The identity comes from Partner Center (Product management > Product identity). It is not secret, but without it the
# package is only good for testing:
#   MSIX_IDENTITY_NAME            Package/Identity/Name                     e.g. 12345SalSoftware.SalPDF
#   MSIX_PUBLISHER                Package/Identity/Publisher                e.g. CN=XXXXXXXX-XXXX-XXXX-XXXX-XXXXXXXXXXXX
#   MSIX_PUBLISHER_DISPLAY_NAME   Package/Properties/PublisherDisplayName   e.g. SalSoftware
# The package is not signed: the Store signs it. Windows does not install it as it is (packaging/test-msix.ps1 does, with a
# certificate of its own).
# Output: artifacts/store/SalPDF-<rid>-<version>.msix
set -euo pipefail
RID="${1:?rid}"; VERSION="${2:?version}"
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
cd "$ROOT"
case "$RID" in
  win-x64) ARCH=x64 ;;
  win-arm64) ARCH=arm64 ;;
  *) echo "unsupported rid $RID: the Microsoft Store takes win-x64 and win-arm64" >&2; exit 2 ;;
esac
export MSIX_IDENTITY_NAME="${MSIX_IDENTITY_NAME:-SalSoftware.SalPDF.Test}"
export MSIX_PUBLISHER="${MSIX_PUBLISHER:-CN=SalPDF Test}"
export MSIX_PUBLISHER_DISPLAY_NAME="${MSIX_PUBLISHER_DISPLAY_NAME:-SalSoftware}"
if [[ "$MSIX_PUBLISHER" == "CN=SalPDF Test" ]]; then
  echo "::warning title=Store package for testing only::MSIX_IDENTITY_NAME and MSIX_PUBLISHER are not set (docs/MICROSOFT-STORE.md)"
fi

# The Store wants four numbers, the first not 0 and the last 0. SalPDF is still at 0.x, so the first is one higher:
# 0.29.3 is 1.29.3.0 in the Store, and 1.0.0 will be 2.0.0.0. SalPDF itself shows its own version.
[[ "$VERSION" =~ ^([0-9]+)\.([0-9]+)\.([0-9]+)([-+].*)?$ ]] || { echo "version $VERSION is not major.minor.patch" >&2; exit 2; }
export MSIX_VERSION="$((BASH_REMATCH[1] + 1)).${BASH_REMATCH[2]}.${BASH_REMATCH[3]}.0"
export MSIX_ARCH="$ARCH"

# The newest Windows SDK, the tools for this computer.
kits="$(cygpath -u "$(cmd //c 'echo %ProgramFiles(x86)%' | tr -d '\r')")/Windows Kits/10/bin"
host=x64; [[ "$(uname -m)" == aarch64 || "${PROCESSOR_ARCHITECTURE:-}" == ARM64 ]] && host=arm64
sdk=""
for folder in $(cd "$kits" && ls -d 10.* | sort -rV); do
  if [ -f "$kits/$folder/$host/makeappx.exe" ] && [ -f "$kits/$folder/$host/makepri.exe" ]; then sdk="$kits/$folder/$host"; break; fi
done
[ -n "$sdk" ] || { echo "makeappx/makepri not found: install the Windows SDK" >&2; exit 1; }

PUBLISH="artifacts/publish/$RID"
[ "$(cat "$PUBLISH.version" 2>/dev/null)" = "$VERSION" ] || bash packaging/publish.sh "$RID" "$VERSION"
STAGE="artifacts/msix/$RID"
OUT="artifacts/store"
PACKAGE="$OUT/SalPDF-$RID-$VERSION.msix"
rm -rf "$STAGE" "$PACKAGE"
mkdir -p "$STAGE/app" "$STAGE/pri" "$OUT"
cp -r "$PUBLISH/." "$STAGE/app/"
find "$STAGE/app" -name '*.pdb' -delete
cp -r packaging/msix/Assets "$STAGE/app/Assets"
# The menu of Explorer: only in this package, the installer's copy has it from the registry.
powershell -NoProfile -ExecutionPolicy Bypass -File native/build-explorer.ps1 -Arch "$ARCH"
cp "native/build/explorer-$ARCH/SalPDF.Explorer.dll" "$STAGE/app/"
for python in python3 python; do
  if "$python" - "$STAGE/app/AppxManifest.xml" <<'PY'
import os, sys
from xml.sax.saxutils import escape
text = open("packaging/msix/AppxManifest.xml", encoding="utf-8").read()
for name, variable in {"Name": "MSIX_IDENTITY_NAME", "Publisher": "MSIX_PUBLISHER", "Version": "MSIX_VERSION",
                       "Architecture": "MSIX_ARCH", "PublisherDisplayName": "MSIX_PUBLISHER_DISPLAY_NAME"}.items():
    text = text.replace("{" + name + "}", escape(os.environ[variable], {'"': "&quot;"}))
open(sys.argv[1], "w", encoding="utf-8", newline="\n").write(text)
PY
  then break; fi
done
[ -f "$STAGE/app/AppxManifest.xml" ] || { echo "the manifest was not written: Python is needed" >&2; exit 1; }

# resources.pri: which logo file is for which size, scale and theme. Only the logos are listed in it, and all in one file
# (without the <packaging> part makepri would split them into packages of their own).
cp -r packaging/msix/Assets "$STAGE/pri/Assets"
export MSYS2_ARG_CONV_EXCL='*'
"$sdk/makepri.exe" createconfig /cf "$(cygpath -w "$STAGE")\\priconfig.xml" /dq en-US /pv 10.0.0 /o > /dev/null
sed -i '/<packaging>/,/<\/packaging>/d' "$STAGE/priconfig.xml"
"$sdk/makepri.exe" new /pr "$(cygpath -w "$STAGE/pri")" /cf "$(cygpath -w "$STAGE")\\priconfig.xml" \
  /mn "$(cygpath -w "$STAGE")\\app\\AppxManifest.xml" /of "$(cygpath -w "$STAGE/app")\\resources.pri" /o > /dev/null
# makeappx checks the manifest against its schema and that every file it names is there.
"$sdk/makeappx.exe" pack /d "$(cygpath -w "$STAGE/app")" /p "$(cygpath -w "$OUT")\\SalPDF-$RID-$VERSION.msix" /o /h SHA256 > "$STAGE/makeappx.log" \
  || { tail -n 30 "$STAGE/makeappx.log" >&2; exit 1; }
rm -rf "$STAGE/pri"
echo "$PACKAGE: $MSIX_IDENTITY_NAME $MSIX_VERSION $ARCH, $(wc -c < "$PACKAGE") bytes"
