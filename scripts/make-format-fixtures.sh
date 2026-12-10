#!/usr/bin/env bash
# Regenerates tests/fixtures/formats/sample.* (M1a Task 1, spec §7.5). Run once; outputs are committed.
set -euo pipefail
out=tests/fixtures/formats
mkdir -p "$out"
convert -size 16x16 gradient:red-blue "$out/sample.png"
convert "$out/sample.png" -quality 90 "$out/sample.jpg"
convert "$out/sample.png" "$out/sample.gif"
convert "$out/sample.png" -compress lzw "$out/sample.tif"
convert "$out/sample.png" BMP3:"$out/sample.bmp"
cwebp -quiet -q 90 "$out/sample.png" -o "$out/sample.webp"
heif-enc -q 90 "$out/sample.png" -o "$out/sample.heic"          # HEVC (x265)
heif-enc -A -q 90 "$out/sample.png" -o "$out/sample.avif"       # AV1
cjxl -q 90 "$out/sample.png" "$out/sample.jxl" >/dev/null 2>&1
ls -la "$out"
