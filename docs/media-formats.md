# Media format support (NetVips.Native 8.18.8)

Measured by `--self-test-formats tests/fixtures/formats` (header read plus a full decode via `Avg()`),
spec §7.5. Fixtures are regenerated with `scripts/make-format-fixtures.sh`.

| Format | Linux (test run and linux-x64 NativeAOT) | Windows NativeAOT |
|--------|------------------------------------------|-------------------|
| JPEG   | ok jpegload                              | ok jpegload      |
| PNG    | ok pngload                               | ok pngload      |
| GIF    | ok gifload                               | ok gifload      |
| WebP   | ok webpload                              | ok webpload      |
| TIFF   | ok tiffload                              | ok tiffload      |
| AVIF   | ok heifload                              | ok heifload      |
| HEIC   | unsupported (header reads; decode fails: "Support for this compression format has not been built in: HEVC (a suitable decoder plugin is libde265)") | unsupported (same HEVC plugin error; bad-seek lines first) |
| JPEG XL | unsupported (not a known file format: no jxlload in the bundle)  | unsupported (not a known file format)      |
| BMP    | unsupported (not a known file format: no reader in the bundle)    | unsupported (not a known file format)      |

The Windows column comes from the "NativeAOT format matrix" step of CI run 48634765180 (2026-12-10, commit b0315db),
whose NativeAOT media self-test printed the pinned hash. Install size with libvips bundled: 57.9 MB (budget 120 MB).
libvips prints "error in tile" warnings to stderr for the HEIC sample; the step still exits 0.
