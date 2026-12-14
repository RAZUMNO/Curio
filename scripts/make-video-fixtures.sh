#!/usr/bin/env bash
# Regenerates tests/fixtures/video/ (M1b Task 2, spec §7.2). Run once; outputs are committed (each under 60 KB).
# The videos are encoded with the system ffmpeg (it needs libx264, libvpx-vp9 and aac, which the bundled minimal
# build lacks). The recorded ffprobe JSON (probe/*.json, for the fake-runner tests) comes from $FFPROBE, by default
# the bundled build in $TAGSYSTEM_FFMPEG_DIR when that is set, with the exact arguments VideoProbe passes.
set -euo pipefail
cd "$(dirname "$0")/.."

FFMPEG=${FFMPEG:-ffmpeg}
if [ -n "${TAGSYSTEM_FFMPEG_DIR:-}" ]; then
  FFPROBE=${FFPROBE:-$TAGSYSTEM_FFMPEG_DIR/ffprobe}
else
  FFPROBE=${FFPROBE:-ffprobe}
fi

out=tests/fixtures/video
mkdir -p "$out/probe"
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT

enc=(-hide_banner -loglevel error -y)
bitexact=(-fflags +bitexact -flags:v +bitexact -flags:a +bitexact -map_metadata -1)
x264=("${bitexact[@]}" -c:v libx264 -preset veryfast -crf 30 -pix_fmt yuv420p -g 10 -x264-params threads=1)

# H.264 64x48, 1 s at 10 fps, with a silent AAC track.
"$FFMPEG" "${enc[@]}" -f lavfi -i testsrc2=size=64x48:rate=10:duration=1 \
  -f lavfi -i anullsrc=channel_layout=mono:sample_rate=8000 -t 1 \
  "${x264[@]}" -c:a aac -b:a 8k -shortest -movflags +faststart "$out/tiny.mp4"

# VP9 64x48, 1 s, no audio.
"$FFMPEG" "${enc[@]}" -f lavfi -i testsrc2=size=64x48:rate=10:duration=1 \
  "${bitexact[@]}" -c:v libvpx-vp9 -b:v 0 -crf 50 -deadline good -cpu-used 8 -threads 1 -pix_fmt yuv420p "$out/tiny.webm"

# 0.4 s: under a second, so its automatic frame is the first one.
"$FFMPEG" "${enc[@]}" -f lavfi -i testsrc2=size=64x48:rate=10:duration=0.4 "${x264[@]}" -an "$out/short.mp4"

# Coded 64x48 with a 90-degree display matrix, so it is displayed 48x64.
"$FFMPEG" "${enc[@]}" -display_rotation 90 -i "$out/short.mp4" "${bitexact[@]}" -c copy "$out/rotated.mp4"

# Cover art before the video: stream 0 a 16x16 PNG cover (attached_pic), stream 1 short.mp4's 64x48 video. The mov
# muxer writes the cover (udta/meta/ilst/covr) after the tracks, so the udta box is moved up to follow mvhd; the demuxer
# then creates the cover stream first. Moving boxes inside moov keeps its size, so the chunk offsets stay valid.
"$FFMPEG" "${enc[@]}" -f lavfi -i color=c=red:size=16x16:duration=1 "${bitexact[@]}" -frames:v 1 "$work/cover.png"
"$FFMPEG" "${enc[@]}" -i "$work/cover.png" -i "$out/short.mp4" -map 0 -map 1:v "${bitexact[@]}" -c copy \
  -disposition:v:0 attached_pic -movflags +faststart "$work/cover-last.mp4"
python3 -I -c 'import struct, sys
def boxes(buf):
    at = 0
    while at < len(buf):
        size, kind = struct.unpack(">I4s", buf[at:at + 8])
        assert size >= 8, "64-bit or open-ended boxes are not expected here"
        yield kind, buf[at:at + size]
        at += size
rank = {b"mvhd": 0, b"udta": 1}
out = b""
for kind, box in boxes(open(sys.argv[1], "rb").read()):
    if kind == b"moov":
        box = box[:8] + b"".join(b for _, b in sorted(boxes(box[8:]), key=lambda k: rank.get(k[0], 2)))
    out += box
open(sys.argv[2], "wb").write(out)' "$work/cover-last.mp4" "$out/cover-first.mp4"

# A valid Matroska header (the first 300 bytes of a real file) followed by 16 KB of seeded random bytes.
"$FFMPEG" "${enc[@]}" -f lavfi -i testsrc2=size=64x48:rate=10:duration=1 "${x264[@]}" -an "$work/whole.mkv"
python3 -I -c 'import random, sys
random.seed(2)
head = open(sys.argv[1], "rb").read(300)
open(sys.argv[2], "wb").write(head + bytes(random.getrandbits(8) for _ in range(16384)))' "$work/whole.mkv" "$out/broken.mkv"

# Only recorded as probe JSON: an audio-only file, and an audio file whose only picture is cover art (attached_pic).
"$FFMPEG" "${enc[@]}" -f lavfi -i anullsrc=channel_layout=mono:sample_rate=8000 -t 1 "${bitexact[@]}" -c:a aac -b:a 8k "$work/audio-only.m4a"
"$FFMPEG" "${enc[@]}" -i "$work/audio-only.m4a" -i "$work/cover.png" -map 0 -map 1 "${bitexact[@]}" -c copy \
  -disposition:v:0 attached_pic "$work/cover-art.m4a"

probe() {
  "$FFPROBE" -v error -hide_banner -protocol_whitelist file,pipe -of json -show_format -show_streams "file:$1" \
    | sed "s#$(dirname "$1")/##" >"$out/probe/$2.json"
}
for name in tiny.mp4 tiny.webm short.mp4 rotated.mp4 cover-first.mp4; do probe "$PWD/$out/$name" "$name"; done
probe "$work/audio-only.m4a" audio-only.m4a
probe "$work/cover-art.m4a" cover-art.m4a

ls -la "$out" "$out/probe"
