#!/usr/bin/env bash
# Fail when a published Windows app lacks a licence notice, or ships a native library or program that THIRD-PARTY.md does
# not name (final review K-4). A NativeAOT publish holds our exe and third-party native files only.
# Usage: scripts/check-publish-notices.sh <publish-dir>
set -euo pipefail
dir=${1:?usage: check-publish-notices.sh <publish-dir>}

if [ ! -d "$dir" ]; then
  echo "::error::Publish folder '$dir' does not exist"
  exit 1
fi

failed=0
for notice in THIRD-PARTY.md libvips-THIRD-PARTY-NOTICES.md SkiaSharp-HarfBuzzSharp-THIRD-PARTY-NOTICES.txt \
              ANGLE-LICENSE.txt ffmpeg-LICENSES.txt ffmpeg-SOURCE.txt; do
  if [ ! -s "$dir/$notice" ]; then
    echo "::error::Missing or empty licence notice: $notice"
    failed=1
  fi
done

if [ -s "$dir/THIRD-PARTY.md" ]; then
  shopt -s nullglob nocaseglob
  for file in "$dir"/*.dll "$dir"/*.exe; do
    name=$(basename "$file")
    case "$name" in
      Curio.*) continue ;;
    esac
    if ! grep -qiF -- "\`$name\`" "$dir/THIRD-PARTY.md"; then
      echo "::error::'$name' is published but THIRD-PARTY.md does not name it"
      failed=1
    fi
  done
fi

[ "$failed" = 0 ] && echo "Licence notices: ok"
exit "$failed"
