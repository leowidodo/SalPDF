# Copyright (C) 2026 Leo R Widodo
# SPDX-License-Identifier: AGPL-3.0-or-later
#
# CI helper: checks a native engine folder (native/build/<rid>) restored from a cache before it is used.
# Every file listed in SHA256SUMS must be there with that hash (SHA256SUMS itself is skipped: it is hashed while being
# written), and the library must load in this process. Exit 1 with a warning annotation says why it is not usable.
# Usage: python native/check-native.py native/build/<rid>
import ctypes
import hashlib
import os
import sys


def fail(reason: str) -> None:
    print(f"::warning title=cached native engine not used::{reason}".replace("\n", "%0A"))
    sys.exit(1)


folder = sys.argv[1]
sums = os.path.join(folder, "SHA256SUMS")
if not os.path.isfile(sums):
    fail(f"{sums} is missing; files: {sorted(os.listdir(folder)) if os.path.isdir(folder) else 'no folder'}")

library = None
with open(sums, encoding="ascii", errors="replace") as listing:
    for line in listing:
        parts = line.strip().split(None, 1)
        if len(parts) != 2:
            continue
        expected, name = parts[0].lower(), parts[1].lstrip("*").strip()
        if name == "SHA256SUMS":
            continue
        path = os.path.join(folder, name)
        if not os.path.isfile(path):
            fail(f"{name} is missing")
        digest = hashlib.sha256()
        with open(path, "rb") as data:
            for block in iter(lambda: data.read(1 << 20), b""):
                digest.update(block)
        if digest.hexdigest() != expected:
            fail(f"{name} does not match SHA256SUMS ({os.path.getsize(path)} bytes)")
        if name.startswith(("libsalpdf_mupdf", "salpdf_mupdf")):
            library = path

if library is None:
    fail("SHA256SUMS lists no salpdf_mupdf library")

# A Windows runner's Python may not match the library's architecture (win-arm64), so only Linux and macOS load it here.
if os.name != "nt":
    try:
        ctypes.CDLL(os.path.abspath(library))
    except OSError as error:
        fail(f"{os.path.basename(library)} does not load: {error}")

print(f"cached engine OK: {library}")
