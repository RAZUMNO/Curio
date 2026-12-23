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
whose NativeAOT media self-test printed the pinned hash. That run predates the bundled ffmpeg: its install size with libvips was 57.9 MB. With ffmpeg.exe and ffprobe.exe the
install measured 121.3 MB on Windows, without .pdb files (2026-12-23; budget 130 MB until M3, then 120: ts-sla).
libvips prints "error in tile" warnings to stderr for the HEIC sample; the step still exits 0.

## ffmpeg fallback (M1b Task 5, spec §7.5)

`FfmpegImageDecoder` decodes, with the bundled ffmpeg, a sniffed BMP, JPEG XL, HEIC or AVIF that libvips cannot open or
decode: an ffprobe header check, then one frame as raw RGBA (exactly width x height x 4 bytes, orientation applied), under
the decode memory gate.

The YUV to RGB conversion names its scaler with `flags=bicubic+accurate_rnd+bitexact`, so a frame and its pixel hash do
not depend on the CPU's SIMD paths (compared with `-cpuflags 0` by `FfmpegFallbackIntegrationTests`). The K-4 change to
`build.sh` changes `<cfg>`, so lossy ffmpeg pixel hashes made before are recomputed.

**Sizes and memory** (final review 2026-12-22). ffprobe decodes a frame to answer (a 17 KB JPEG XL of 16,000 x 16,000 took
it 0.9 GB and 10 s). So the size the file's own header claims is read first, in managed code (BMP header; JPEG XL size
header and orientation; the largest `ispe` of a HEIF, turned by `irot`): over the pixel limit, or with a frame over the gate's
budget, nothing runs and the file keeps that size. Otherwise ffprobe and ffmpeg run with `-threads 2 -max_pixels` of that size
(plus 128 a side for padding; a file holding a larger picture fails), the probe under a gate lease of 8 bytes a pixel of that
cap, and the decode under one that also counts ffmpeg's canvases (8 bytes a pixel; over the 1 GiB budget it runs alone).
Without a readable size the cap is 89 million pixels. Timeouts grow by a second for every 4 million pixels (probe 10 s,
decode 20 s before that). The video probe runs under the frame grab's cap (53.6 million pixels), so a video over it, which
never had a thumbnail, may now be unsupported. Only the codecs the sniffed format holds are decoded (BMP `bmp`; JPEG XL `jpegxl`, `jpegxl_anim`;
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
loads no other file: `<image href>` (relative, absolute path or `file:///`) and external entities are ignored or refused
(tested by `SvgRendererTests`). It does load `data:` URLs, from any place it takes a URL, and reads what they hold as
XML, CSS or a picture by their declared type or their first bytes; the pre-scan therefore allows only pictures in them
(see "References" below). One render, longest side 1,024 px,
transparency on white, feeds the pHash and every thumbnail; no pixel hash. Files over 64 MiB, ones the pre-scan refuses,
broken ones, ones whose memory estimate is over the decode gate's budget, and ones that do not render within 10 s
(abandoned, see below) are unsupported. The ffmpeg frames that video thumbnails decode are loaded with libvips' PNG
loader by name, never by sniffing, so no other bytes reach librsvg.

**Pre-scan** (user decision 2026-12-19, "Pre-scan, then draw in app"): before librsvg sees an SVG, a managed scan
(`SvgPreScan`) refuses the shapes measured to take librsvg far past its time or memory. It decodes the bytes to characters
once, with a strict decoder, and both of its passes read those same characters: a markup check (`SvgMarkupCheck`), then an
`XmlReader` pass that never processes a DTD and has no resolver, so no DTD or entity is read from disk or network. The two
passes therefore cannot see different markup. libxml2 decodes the accepted encodings to the same characters: valid UTF-8
and UTF-16 have one decoding, ISO-8859-1 maps each byte to its own code point, and US-ASCII without high bytes is ASCII.
A refused file is unsupported and no native code
parses it. The caps, each measured in its own memory-capped process on the 4-core development container (an empty render
takes 0.03 s and 45 MiB):

| Refused when | Cap | Measured near the cap |
|---|---|---|
| any internal DTD subset (a `[…]` part of the DOCTYPE, whatever it declares; a plain public or system DOCTYPE passes, also with a `[` inside its quoted identifiers), or malformed XML | — | with DTD processing, `XmlReader` took 66 s and 1.1 GB for a 549 KB content model and overflowed its stack on 32 KB of nested groups; now refused in 4 ms, before `XmlReader` starts |
| an encoding the scan cannot check: anything but UTF-8 (with or without a byte order mark), UTF-16 with a byte order mark, or declared US-ASCII or ISO-8859-1 | — | — |
| bytes the declared encoding cannot decode: invalid or overlong UTF-8, encoded surrogates, a lone UTF-16 surrogate or odd byte, any byte at or above 0x80 in US-ASCII (a gzipped SVG is refused here) | — | — |
| a whitespace run in text or between the parts of a tag | 65,536 characters | inside one tag `XmlReader` rescans the run on every buffer refill: 2 MB 1.3 s, 4 MB 5.4 s, 16 MB over 60 s |
| attributes (namespace declarations included) of one element | 1,024 | `XmlReader` holds them all at once: 2,000,000 attributes 774 MiB |
| characters between the `&` and the `;` of a character or entity reference, in text or an attribute value | 32 | `XmlReader` rescans leading zeros on every buffer refill: 4 MB 1.7 s, 16 MB 25 s inside one read |
| element nesting deeper than | 64 | 64 nested masks 0.68 s, 63 MiB |
| elements in the document | 200,000 | 200,000 `<rect>` 2.5 s, 466 MiB |
| elements drawn through `<use>` (uses of uses multiplied; cycles refused) | 100,000 | 100,000 uses 1.6 s, 232 MiB; a chain drawing 111,110 3.9 s |
| characters in one text run (character data between two element boundaries; comments do not split it) | 2,000 | 2,000 `x` 0.34 s; 4,000 2.0 s; 10,000 24 s |
| text characters in all | 100,000 | in 20-character runs 1.3 s, 59 MiB |
| sum of the runs' squared lengths | 4 × 2,000² | four full runs about 1.3 s |
| filter primitives | 32 | 32 named results kept for one merge 3.3 s, 186 MiB |
| filter work (each filtered element runs its filter again; primitives weighted by measured cost, feMorphology the most) | 48 units | 2.3 to 4.5 s for every primitive mix tried on a full canvas |
| the time the counts predict together | 5 s | a file at every cap at once took 22.6 s |
| the scan's own run time | 2 s | see below |

**References** (`SvgReferences`, final review 2026-12-22). A nested SVG in a `data:` URL skips every cap above (a 16 KB
file ran past the 10 s timeout and on), and an embedded picture is decoded at full size (a 30,000 x 30,000 PNG in a 3.5 MB
SVG: 9.5 GB; 16,000 x 16,000 in 1 MB: 2.8 GB). So the scan also refuses:

| Where librsvg takes a URL | Rule |
|---|---|
| `href`, `xlink:href` on any element (image, feImage, use, gradient, pattern, textPath, tref), and `path` (an alias on image and feImage) | a `data:` URL must be an allowed picture |
| `url(…)` in `style` elements and attributes and in `fill`, `stroke`, `filter`, `clip-path`, `mask`, `marker`, `marker-start`, `marker-mid`, `marker-end`; `@import` | every `data:` that starts a string or follows `(` must be an allowed picture (or, in CSS only, a font); CSS escapes are decoded, and CSS with both a backslash and such a `data:` is refused |
| the `<?xml-stylesheet?>` instruction | any `data:` or `&` in it is refused |
| XInclude elements (`include`, `fallback`) | refused |
| external entities and DTDs | not loaded; an internal subset is refused |

An allowed picture is a PNG, JPEG, GIF or WebP **by its first bytes** (the URL is read as librsvg reads it: spaces, tabs
and line breaks, the scheme's case, percent-encoding and base64 padding; a declared SVG or XML type is refused whatever the
bytes are; a `#`, no comma or bad base64 is refused). Its size is read from its own header (PNG `IHDR`; every JPEG frame
header; the GIF screen and first frame; every WebP canvas, frame and picture chunk); a size that cannot be read, or over the
library's pixel limit, is refused, as are more than 1,000 pictures. Each adds width x height x 12 bytes to the render's
gate estimate, so large ones make the SVG unsupported (over the 1 GiB budget, about 80 million pixels in all). The bundled
librsvg draws embedded PNG and JPEG; embedded GIF and WebP passed the scan and drew nothing in our tests. Fonts in CSS
(`@font-face`, which librsvg ignores) pass.

The scan itself runs in time linear in the file: each attribute and style value is read in one pass, an id is resolved
once (the elements that share an id form one entry whose weight, the heaviest of them, is computed once), and every
element, use and filter reference is visited a bounded number of times. Measured in its own process: crafted 2.7 to 4 MB
files (a million `url(` in a filter value or a style, 99,999 duplicate ids used or filtered 99,999 times) scan in 0.05 to
0.15 s, and 60 MB files (one token, comments, character references, 1,024 attributes on every element, whitespace runs just
under the cap) 0.2 to 1.2 s. `XmlReader` never parses a DTD, since its DTD parser runs inside one read. A file over 64 MiB
is refused unread. The scan runs inside the render slot and looks at its 2 s budget and the cancellation token every 1 MiB
decoded, every 64 Ki characters of the markup check, between nodes, and on every refill of `XmlReader`, which reads through
a reader that hands out at most 4 Ki characters per call. So whatever makes `XmlReader` slow while it consumes input, even
inside one read, it is stopped at the budget plus one refill; measured with the whitespace, attribute and reference caps
turned off, a 60 MB whitespace run in a tag or reference of leading zeros stops at 2.01 s. A scan past the budget refuses the
file (unsupported). What `XmlReader` does with a token once it holds all of it is bounded only by the caps above, which the
check applies to the decoded characters. Its memory is linear but not small: the decoded characters (up to 128 MiB for a
64 MiB file) are kept for both passes, and one 60 MB attribute value, name or CDATA section needs more than 384 MiB while it
is read (a scan that runs out of memory refuses the file).

The scan narrows the risk; it does not remove it. Shapes it does not follow (markers drawn at every vertex, patterns,
style-sheet cascades beyond "every element may be filtered", the fonts a run falls back to) can still make a render slow
or large, and the user accepted on 2026-12-19 that such a file can still crash the app.

**Time.** libvips cannot interrupt librsvg (its kill flag is read between tiles, and librsvg draws the whole 1,024 px
picture in one call), so a render past 10 s is abandoned, not stopped: the file is unsupported, and the render keeps
running on its own thread, with its gate lease, its quarantine marker and its render slot, until librsvg returns; a crash
it causes then quarantines the file on the next start. At most `max(2, cores / 2)` renders run at once, abandoned ones
included. The slot is taken before the file is read and before the gate lease, so an SVG waiting for one holds no budget;
one that finds no slot within 10 s is stored `unsupported` for now and the library's `reanalysis_due` setting asks the
background re-analysis (Task 6b) to try it again; a thumbnail request in that case gets nothing now and the next request
renders it.

**Memory.** Measured peak memory at 1,024 px: 100k `<rect>` (5.6 MB) 210 MB, 200k 466 MB, 500k empty `<g/>` (1.9 MB)
637 MB, one path of 1M segments (8.4 MB) 207 MB. The gate estimate is 80 MiB plus 2 KiB per element, 32 bytes per file
byte, 5 MiB per filter primitive, 8 KiB per character of the longest text run and 256 bytes per text character. Round 0
measured a single `<text>` of 100k characters at more than 100 s, and one of 5M characters ran a 16 GB machine out of
memory; the pre-scan refuses both.
