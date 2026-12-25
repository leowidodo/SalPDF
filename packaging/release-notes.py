# Copyright (C) 2026 SalSoftware
# SPDX-License-Identifier: AGPL-3.0-or-later
#
# Prints the GitHub release notes (Markdown, English) of one version from packaging/changelog.json.
# Exit 1 when the changelog has no entry for that version. "0.29" and "0.29.0" are the same release; a build suffix
# ("-beta.1", "+abc") is ignored.
# Usage: python packaging/release-notes.py packaging/changelog.json 0.29.1 [--short]
#
# --short: the few points ("highlights") the app shows in its window about a new version, for the update package
# (vpk --releaseNotes, carried in the update feed). Every language the entry has, each after a <!-- language --> line,
# read by src/SalPDF.UI/Services/ReleaseNotes.cs. An entry without highlights gives its summary.
import json
import re
import sys

LABELS = {"added": "Added", "improved": "Improved", "fixed": "Fixed"}


def normalize(version: str) -> str:
    version = re.sub(r"[-+].*$", "", version.strip().lower().lstrip("v"))
    return version + ".0" if re.fullmatch(r"\d+\.\d+", version) else version


def text(value) -> str:
    if isinstance(value, str):
        return value.strip()
    if isinstance(value, dict):
        for language in ("en", "id"):
            if isinstance(value.get(language), str) and value[language].strip():
                return value[language].strip()
    return ""


with open(sys.argv[1], encoding="utf-8") as source:
    changelog = json.load(source)
wanted = normalize(sys.argv[2])
release = next((r for r in changelog.get("releases", []) if normalize(str(r.get("version", ""))) == wanted), None)
if release is None:
    sys.exit(1)

if "--short" in sys.argv[3:]:
    points = release.get("highlights") or {k: [v] for k, v in (release.get("summary") or {}).items()}
    points = {k: [" ".join(p.split()) for p in v if p.strip()] for k, v in points.items()}
    sys.stdout.reconfigure(encoding="utf-8", newline="\n")
    print("\n".join(line for k, v in points.items() if v for line in [f"<!-- {k} -->", *(f"- {p}" for p in v), ""]))
    sys.exit(0 if any(points.values()) else 1)

lines = []
summary = text(release.get("summary"))
if summary:
    lines += [summary, ""]
for group in release.get("changes", []):
    items = [text(item) for item in group.get("items", [])]
    items = [item for item in items if item]
    if items:
        lines.append(f"### {LABELS.get(group.get('type'), 'Changes')}")
        lines += [f"- {item}" for item in items]
        lines.append("")
lines.append("**Windows:** we recommend [SalPDF in the Microsoft Store](https://apps.microsoft.com/detail/9P0ZZR8ZTCX1): Windows shows no "
             "warning and the Store keeps it up to date. A new version can take a few days to arrive there.")
lines.append("")
lines.append("Everything else is listed below: the Windows installer (`Installer.exe`, for computers without the Store), macOS and Linux. "
             "Copies installed from here update themselves through Check for updates.")
sys.stdout.reconfigure(encoding="utf-8")
print("\n".join(lines))
