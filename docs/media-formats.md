# Media format support (NetVips.Native 8.18.8)

Measured by `--self-test-formats tests/fixtures/formats` (header read plus a full decode via `Avg()`),
spec §7.5. Fixtures are regenerated with `scripts/make-format-fixtures.sh`.

| Format | Linux (test run and linux-x64 NativeAOT) | Windows NativeAOT |
|--------|------------------------------------------|-------------------|
| JPEG   | ok jpegload                              | pending (CI)      |
| PNG    | ok pngload                               | pending (CI)      |
| GIF    | ok gifload                               | pending (CI)      |
| WebP   | ok webpload                              | pending (CI)      |
| TIFF   | ok tiffload                              | pending (CI)      |
| AVIF   | ok heifload                              | pending (CI)      |
| HEIC   | unsupported (header reads, decode fails: no HEVC decoder) | pending (CI) |
| JPEG XL | unsupported (no jxlload in the bundle)  | pending (CI)      |
| BMP    | unsupported (no reader in the bundle)    | pending (CI)      |

The Windows column is filled from the "NativeAOT format matrix" CI step log after the first green run.
