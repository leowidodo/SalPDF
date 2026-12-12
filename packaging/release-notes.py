# Copyright (C) 2026 Leo R Widodo
# SPDX-License-Identifier: AGPL-3.0-or-later
#
# Prints the GitHub release notes (Markdown, English) of one version from packaging/changelog.json.
# Exit 1 when the changelog has no entry for that version. "0.29" and "0.29.0" are the same release; a build suffix
# ("-beta.1", "+abc") is ignored.
# Usage: python packaging/release-notes.py packaging/changelog.json 0.29.1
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
lines.append("Each download is listed below; installed copies update themselves through Check for updates.")
sys.stdout.reconfigure(encoding="utf-8")
print("\n".join(lines))
