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
