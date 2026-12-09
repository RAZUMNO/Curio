#!/usr/bin/env bash
# Fail when a publish folder exceeds the install-size budget (spec §3, ST-5).
# Debug symbols (*.pdb) are not shipped, so they are excluded.
# Usage: scripts/check-publish-size.sh <publish-dir> <budget-MB>
set -euo pipefail
dir=${1:?usage: check-publish-size.sh <publish-dir> <budget-MB>}
budget=${2:?usage: check-publish-size.sh <publish-dir> <budget-MB>}

bytes=$(find "$dir" -type f ! -name '*.pdb' -exec stat -c %s {} + | awk '{ s += $1 } END { print s + 0 }')
mb=$(awk -v b="$bytes" 'BEGIN { printf "%.1f", b / 1048576 }')
echo "Install size: ${mb} MB (budget ${budget} MB, symbols excluded)"

if awk -v m="$mb" -v l="$budget" 'BEGIN { exit !(m > l) }'; then
  echo "::error::Install size ${mb} MB exceeds the ${budget} MB budget"
  exit 1
fi
