#!/usr/bin/env bash
# Write the beads exports that get committed with the code. Run before every
# commit that should carry tracker state (auto-export is throttled to 60s and
# never includes memories). Cloud sessions cannot push refs/dolt/data, so these
# files are how issues and memories reach the next session.
set -euo pipefail
cd "$(dirname "$0")/.."

bd export -o .beads/issues.jsonl
bd export --include-memories | grep '"_type":"memory"' > .beads/memories.jsonl || true
echo "beads: $(wc -l < .beads/issues.jsonl) issues, $(wc -l < .beads/memories.jsonl) memories exported"
