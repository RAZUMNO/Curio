#!/usr/bin/env bash
# Fail when a publish folder exceeds the install-size budget (spec §3, ST-5).
# Debug symbols (*.pdb) are not shipped, so they are excluded.
# Usage: scripts/check-publish-size.sh <publish-dir> <budget-MB>
set -euo pipefail
dir=${1:?usage: check-publish-size.sh <publish-dir> <budget-MB>}
budget=${2:?usage: check-publish-size.sh <publish-dir> <budget-MB>}

if [ ! -d "$dir" ]; then
  echo "::error::Publish folder '$dir' does not exist"
  exit 1
fi

# Plain assignments (not process substitution) so set -e aborts if find/stat fails.
sizes=$(find "$dir" -type f ! -name '*.pdb' -exec stat -c %s {} +)
totals=$(awk 'NF { s += $1; n++ } END { print n + 0, s + 0 }' <<<"$sizes")
read -r count bytes <<<"$totals"
if [ "$count" -eq 0 ]; then
  echo "::error::No files to measure in '$dir' (empty publish folder or wrong -o path)"
  exit 1
fi

mb=$(awk -v b="$bytes" 'BEGIN { printf "%.1f", b / 1048576 }')
echo "Install size: ${mb} MB (budget ${budget} MB, symbols excluded)"

# Compare exact bytes, not the rounded display value.
if awk -v b="$bytes" -v l="$budget" 'BEGIN { exit !(b > l * 1048576) }'; then
  echo "::error::Install size ${mb} MB exceeds the ${budget} MB budget"
  exit 1
fi
