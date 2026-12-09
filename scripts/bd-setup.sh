#!/usr/bin/env bash
# Make `bd` (beads, the task tracker) usable in a fresh checkout or container:
# install the pinned version if missing, then restore the local database from
# the git-tracked exports `.beads/issues.jsonl` and `.beads/memories.jsonl`.
# Safe to run repeatedly.
set -euo pipefail
cd "$(dirname "$0")/.."

BD_VERSION=1.3.4

if ! command -v bd >/dev/null 2>&1; then
  npm install -g "@beads/bd@${BD_VERSION}" >/dev/null
fi

# `bd list` fails when the local database does not exist yet.
if ! bd list --limit 1 >/dev/null 2>&1; then
  bd bootstrap --non-interactive >/dev/null
  # Auto-export never writes memories, so they live in their own file.
  if [ -s .beads/memories.jsonl ]; then
    bd import .beads/memories.jsonl >/dev/null
  fi
fi

bd ready
