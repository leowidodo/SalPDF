#!/usr/bin/env bash
# Copyright (C) 2026 Leo R Widodo
# SPDX-License-Identifier: AGPL-3.0-or-later
#
# CI helper: runs a command, keeps its full log, and on failure publishes the last lines as an error annotation.
# Annotations are readable through the public GitHub API, while raw job logs of a public repo still need a login.
# Usage: bash native/ci-run-logged.sh <title> <command> [args...]
set -uo pipefail
title="$1"; shift
log="${RUNNER_TEMP:-/tmp}/ci-step-$$.log"
"$@" > "$log" 2>&1
rc=$?
tail -n 400 "$log"
if [ "$rc" -ne 0 ]; then
  py=$(command -v python || command -v python3)
  tail -n 80 "$log" | cut -c1-300 | "$py" -c "
import sys
text = sys.stdin.read().replace('%', '%25').replace('\r', '').replace('\n', '%0A')
print('::error title=' + sys.argv[1] + ' (exit ' + sys.argv[2] + ')::' + text)
" "$title" "$rc"
fi
exit "$rc"
