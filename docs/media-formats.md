# Media format support (NetVips.Native 8.18.8)

Measured by `--self-test-formats tests/fixtures/formats` (header read plus a full decode via `Avg()`),
spec §7.5. Fixtures are regenerated with `scripts/make-format-fixtures.sh`.

| Format | Linux (test run and linux-x64 NativeAOT) | Windows NativeAOT | ffmpeg fallback (bundled FFmpeg 9.1) |
|--------|------------------------------------------|-------------------|--------------------------------------|
| JPEG   | ok jpegload                              | ok jpegload      | not used |
| PNG    | ok pngload                               | ok pngload      | not used |
| GIF    | ok gifload                               | ok gifload      | not used |
| WebP   | ok webpload                              | ok webpload      | not used |
| TIFF   | ok tiffload                              | ok tiffload      | not used |
| AVIF   | ok heifload                              | ok heifload      | only when libvips fails: ok `ffmpeg/9.1+<cfg>/av1` (dav1d) |
| HEIC   | unsupported (header reads; decode fails: "Support for this compression format has not been built in: HEVC (a suitable decoder plugin is libde265)") | unsupported (same HEVC plugin error; bad-seek lines first) | ok `ffmpeg/9.1+<cfg>/hevc` (FFmpeg's own HEVC decoder; tile grids, crop and rotation applied; ICC profile from libvips' header read) |
| JPEG XL | unsupported (not a known file format: no jxlload in the bundle)  | unsupported (not a known file format)      | ok `ffmpeg/9.1+<cfg>/jpegxl` (libjxl) |
| BMP    | unsupported (not a known file format: no reader in the bundle)    | unsupported (not a known file format)      | ok `ffmpeg/9.1+<cfg>/bmp` (pixels hash like libvips' read of the same PNG) |

The Windows column comes from the "NativeAOT format matrix" step of CI run 48634765180 (2026-12-10, commit b0315db),
whose NativeAOT media self-test printed the pinned hash. Install size with libvips bundled: 57.9 MB (budget 120 MB).
libvips prints "error in tile" warnings to stderr for the HEIC sample; the step still exits 0.

## ffmpeg fallback (M1b Task 5, spec §7.5)

`FfmpegImageDecoder` decodes, with the bundled ffmpeg, a sniffed BMP, JPEG XL, HEIC or AVIF that libvips cannot open or
decode: an ffprobe header check, then one frame as raw RGBA (exactly width x height x 4 bytes, orientation applied), under
the decode memory gate. Only the codecs the sniffed format holds are decoded (BMP `bmp`; JPEG XL `jpegxl`, `jpegxl_anim`;
HEIC `hevc`; AVIF `av1`): a file whose probe names any other codec (a JPEG item in a HEIF, say) is unsupported. Its pixel
hash has the decoder id `ffmpeg/<version>+<cfg>/<codec_name>`, where `<cfg>` is the first 8 hex characters of the build
manifest's `ConfigHash` (it covers `scripts/ffmpeg/versions.sh` and `build.sh`, so every dependency pin), e.g.
`ffmpeg/9.1+65d3f1c0/hevc`; lossy codecs (`hevc`, `jpegxl`, `jpegxl_anim`, `av1`; also `libjxl`, `libdav1d`) are
recomputed when that version part changes, and `bmp` is lossless. When libvips read the header's ICC profile (HEIC), the
frame carries it, so the thumbnails are converted to sRGB as libvips' own reads are. There is no pixel hash when
ffprobe reports an ICC profile that libvips could not read from the header (a JPEG XL with an embedded profile), nor for
multi-frame files (frame 0 still gives the pHash and the `t256`). Without ffmpeg (missing or changed) these formats stay
unsupported. The fallback column was measured on Linux against a local build of the pinned configuration by
`FfmpegFallbackIntegrationTests` and `ImportPipelineTests.Formats_libvips_cannot_read_import_through_the_ffmpeg_fallback`;
CI runs the same tests against its bundled build on Linux and Windows.

## SVG (M1b Task 6, spec §7.6)

SVGs are rendered by libvips' `svgload_buffer` (librsvg 2.63.4 in NetVips.Native 8.18.8), from memory only: the user
approved unblocking the buffer and source loaders on 2026-12-13 knowing libvips rates librsvg untrusted, and the file-path
loader stays blocked (`VipsSetup.SvgRendering` is the one switch). Loaded from a buffer, librsvg has no base URI, so it
loads no other file: `<image href>` (relative, absolute path or `file:///`), XInclude and external entities are all
ignored or refused (tested by `SvgRendererTests`); only `data:` URIs are drawn. One render, longest side 1,024 px,
transparency on white, feeds the pHash and every thumbnail; no pixel hash. Files over 64 MiB, broken ones, ones whose
memory estimate is over the decode gate's budget, and ones that do not render within 10 s are unsupported.

libvips cannot interrupt librsvg (its kill flag is read between tiles, and librsvg draws the whole 1,024 px picture in one
call), so a render past 10 s is abandoned, not stopped: it keeps running on its own thread, with its gate lease and its
quarantine marker, until librsvg returns. At most `max(2, cores / 2)` renders run at once, abandoned ones included.
Measured peak memory at 1,024 px: 100k `<rect>` (5.6 MB) 210 MB, 300k (16.8 MB) 619 MB, 500k empty `<g/>` (1.9 MB)
637 MB, one path of 1M segments (8.4 MB) 207 MB; the gate estimate is 2 KiB per element plus 32 bytes per file byte
(five times that with entity declarations) plus 80 MiB. A single `<text>` of 100k characters took more than 100 s,
and 5M characters ran a 16 GB machine out of memory: such files are abandoned at 10 s, and a crash quarantines them.
