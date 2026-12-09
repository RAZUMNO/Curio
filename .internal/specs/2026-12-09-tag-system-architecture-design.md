# Tag-System — Architecture, Stack & Roadmap (design spec)

- **Date:** 2026-12-09 · **Status:** approved (brainstorm `ts-bx2`)
- **Scope:** product-wide architecture, technology decisions and milestone roadmap.
  Each milestone (M0–M10) gets its **own** spec → plan → implementation cycle; this
  document is the frame they must fit into. Milestone specs may refine details here,
  but changing a decision marked **[D]** requires the user's approval.

## 1. Product summary

A fast, low-footprint Windows 11 desktop program to collect, tag, organize and
de-duplicate media (images first; also GIF/animated WebP/APNG and video). It can
search booru-style sites (Danbooru, Gelbooru, yande.re, …), Pixiv and X; find the
original of a file via IQDB/SauceNAO/ascii2d; download files by URL using site
logins or cookies; remember every hash it has ever seen so that a known non-original
is recognized at once; and relate files as duplicates or alternates.
Reference projects for workflow (not code): Hydrus Network, Hatate, Hydrus parser
presets, TagStudio.

## 2. Constraints

| Constraint | Consequence |
|---|---|
| Target: Windows 11 (x64) | DPAPI, WebView2, DirectML and Mica are available and used |
| AI development happens in **Linux cloud sessions** | Everything must build, run and be tested on Linux; Windows-only parts sit behind interfaces with Linux fallbacks or fakes |
| No Electron; fast, small footprint | Native UI toolkit, NativeAOT release builds, native media libraries |
| ~50k files expected, but use best-in-class techniques | Design and benchmark against **500k** synthetic files (10× headroom) |
| Limited token budget per session | Milestones sized for 1–3 sessions; stable, well-known APIs over novel ones |

## 3. Technology decisions

- **[D] Language/runtime:** C# on **.NET 10** (LTS).
- **[D] UI:** **Avalonia 12** (12.2 as of writing), MVVM via CommunityToolkit.Mvvm,
  compiled bindings only (required for NativeAOT).
  *Rejected:* WinUI 3/WPF (cannot build on Linux); Rust + Slint/iced (smallest
  footprint, but the thumbnail grid, autocomplete, drag & drop, video surface and
  WebView login would all be hand-built, which costs more tokens per feature);
  Rust core + Avalonia over FFI (two toolchains plus an FFI layer).
- **[D] Database:** **SQLite** in WAL mode via `Microsoft.Data.Sqlite` (plus Dapper
  or hand-written ADO, decided in M1). FTS5 for URL/note text; `sqlite-vec` for
  embeddings (M8). One writer connection fed by a write queue, many reader connections.
- **Images:** **libvips** via NetVips (fastest thumbnailing, shrink-on-load; JPEG,
  PNG, WebP, GIF, AVIF, HEIF, JXL, TIFF) for thumbnails, conversion and downsizing;
  SkiaSharp (Avalonia's renderer) for on-screen decoding.
- **Video:** **FFmpeg** for probing and frame/thumbnail extraction; **libmpv**
  (render API into an Avalonia OpenGL control, `hwdec=auto`) for playback.
  Reference implementation: HanumanInstitute.LibMpv.Avalonia.
- **AI:** **ONNX Runtime** — DirectML execution provider on Windows, CPU on Linux.
- **Web login:** `Avalonia.Controls.WebView` (WebView2 on Windows) to capture cookies.
  Confirm the 12.x package licence in M4 (11.4 announced MIT).
- **HTTP:** `HttpClient` through `IHttpClientFactory` with
  Microsoft.Extensions.Http.Resilience (retry and backoff), per-host rate limiters,
  per-site cookie containers, and HTML parsing with AngleSharp.
- **Testing:** xUnit, `Avalonia.Headless` (+ PNG render snapshots), recorded HTTP fixtures.
- **Licensing posture:** personal use first. Prefer permissive dependencies; LGPL
  (libvips, FFmpeg LGPL build) is acceptable when dynamically linked. Check every new
  native dependency's licence before adding it.

## 4. Solution layout

```
src/
  TagSystem.Core     domain types, interfaces, job scheduler, search-query parser (no IO deps)
  TagSystem.Data     SQLite schema + migrations, repositories, query → SQL compiler
  TagSystem.Media    type sniffing, SHA-256/MD5, perceptual hashes, libvips, FFmpeg
  TagSystem.Online   HTTP stack, cookie jars, download manager, site adapters, reverse-search engines
  TagSystem.AI       ONNX Runtime, embeddings, similarity index
  TagSystem.App      Avalonia UI (views, view-models, theme)
tests/
  TagSystem.<X>.Tests (one per project), TagSystem.App.Tests (headless UI)
```

Dependency direction: `App → {Online, Media, AI, Data} → Core`. `Core` references
nothing else. Platform-specific services (DPAPI, WebView2, DirectML, "open with")
are interfaces in Core, with Windows implementations plus Linux dev/test fallbacks.

## 5. Library on disk (Hydrus-style hash store) [D]

```
<Library>/
  library.db        main SQLite DB (WAL)
  thumbs.db         thumbnail blobs (WebP); disposable, regenerated on demand
  files/00…ff/<sha256>.<ext>    sharded by the first byte of SHA-256
  trash/            soft-deleted files; purged after a configurable N days (undo window)
  secrets.bin       site credentials, DPAPI-encrypted (CurrentUser scope)
```

Thumbnails are blobs in one SQLite file because opening 50k small files is slow on
NTFS, and Defender scans every file opened. Users never browse `files/` directly;
"custom folders" are virtual (§6) and **export** writes real folders.

## 6. Data model (logical; exact DDL in M1/M2 specs)

- `files` — id, **sha256 (unique identity)**, md5 (exact booru lookups), size, mime,
  width, height, duration_ms, frame_count, has_audio, phash (int64), status
  (`inbox` | `archived` | `trashed`), imported_at, modified_at.
- `known_hashes` — hash, algo, status (`in_library` | `replaced` | `deleted` |
  `ignored`), file_id?, replaced_by_file_id?, first_seen, note. **Every hash ever
  seen stays here.** Importing a `replaced` hash reports "the original is already in
  the library" and links to it (the Discord → Gelbooru scenario).
- `urls`, `file_urls` — normalized URL, kind (`source` | `post` | `file` |
  `gallery`), file-to-URL role. A pasted URL that is already known is detected.
- `namespaces`, `tags`, `tag_aliases` (synonyms), `tag_implications`
  (parent/child), `file_tags` (file, tag, origin: `manual` | `site:<name>` | `ai`,
  added_at), plus denormalized `tag_counts` for autocomplete.
- `folders` (tree: manual collection **or** smart folder = saved query),
  `folder_files` (manual membership, ordered).
- `relations` — duplicate decisions (`better` | `same` | `not_duplicate`), stored so
  they never resurface; `alternate_groups` + `alternate_members` (with an optional
  label such as "outfit: swimsuit"); parent/child.
- `site_accounts` — site, auth kind (api_key | cookies | oauth | password); points
  into `secrets.bin` and never holds plaintext secrets.
- `jobs` — type, payload (JSON), state, attempts, last_error, timestamps; resumable.

## 7. Cross-cutting behaviour

- **Job scheduler (Core):** every long operation is a job with progress and
  cancellation. Bounded `Channel`s; per-domain concurrency: CPU work (hashing,
  thumbnails) = core count; network = 1–2 per host plus a per-site rate limit;
  DB writes go through the single writer. The UI thread only renders.
- **Search:** a query language with tags, `-exclusions`, `namespace:value`, OR groups
  `( a | b )`, and system predicates (`type:video`, `width:>1000`, `rating:s`,
  `inbox`, `url:`, `md5:`/`sha256:`). Parsed in Core, compiled to indexed SQL in Data.
- **Performance budget (measured, not assumed):** on a synthetic 500k-file library:
  3-tag query < 30 ms; autocomplete < 10 ms; grid scroll at 60 fps with an LRU
  thumbnail memory cache (default 128 MB). If the SQL compiler misses the query
  budget, add an in-memory **Roaring-bitmap tag index** behind the same
  `ISearchEngine` interface.
- **GPU:** Skia GPU rendering (Avalonia default), DirectML for AI, mpv hardware decode.

## 8. Key workflows

1. **Import** (drag & drop, folder, clipboard, URL): sniff type → SHA-256 + MD5 →
   check `known_hashes` (replaced → point to the original; existing → merge
   metadata) → move into store → thumbnail (libvips/FFmpeg) → pHash →
   [embedding if AI enabled]. Each stage is a resumable job.
2. **Find tags for an image:** (a) **exact MD5 lookup** on Danbooru/Gelbooru first:
   instant and free; (b) otherwise reverse search (IQDB, SauceNAO, ascii2d) after
   **ImagePrep**: convert formats the engine rejects (WebP/AVIF/JXL → JPG/PNG;
   WebM/MP4 → frame) and downsize by max px, percent, or max bytes (per-engine
   defaults, user-overridable); (c) the results panel shows similarity, site and
   resolution/size versus the local file; (d) review a tag diff, then apply;
   (e) **Replace with original**: download → verify → import → move tags, URLs,
   folders and relations to the new file → mark the old hash `replaced_by` →
   old file to trash.
3. **Booru search & download:** multi-site search with site tag autocomplete, a
   results grid and preview, then download selected/all into Import with tags and
   source URLs. A pasted post URL is resolved by the matching adapter.
4. **Accounts:** API key, in-app WebView2 login (cookie capture) or `cookies.txt`
   import. All secrets are DPAPI-encrypted, never logged, and kept in per-domain jars.
5. **Duplicates:** exact (SHA-256) → perceptual (pHash, Hamming distance, SIMD scan;
   multi-index hashing above ~1M files) → light AI (embeddings: crops, recolours,
   edits, alternate suggestions). Compare UI: side by side with synced zoom/pan,
   flicker/overlay diff, metadata comparison with the better values highlighted.
   Actions: keep left / keep right / keep both / alternates / not related. Tags,
   URLs and relations are merged into the kept file.
6. **Viewer:** zoom, pan, fit modes, animated formats, libmpv video, filmstrip,
   slideshow; "Open with…" uses the system default or a per-type external program.

## 9. UI/UX principles

- **Three panes:** left sidebar (Inbox, All files, Folders, Smart folders,
  Downloads); centre search bar with tag chips over a **uniform virtualized grid**
  (uniform cells keep arrow-key navigation predictable; Ctrl+wheel resizes); right
  **inspector** (preview, tags grouped and coloured by namespace, add-tag box with
  autocomplete and counts, URLs, relations, file info).
- **Keyboard-first:** arrows/Enter in the grid, `T` focuses tag entry, **Ctrl+K
  command palette**, Del = trash (undoable), Ctrl+Z for tag edits, number keys in
  duplicate review.
- **Bulk = single:** selecting many files shows every tag with an "n of m"
  partial indicator; the same actions apply.
- **Never block:** jobs panel and status-bar activity indicator; toasts; no modal spinners.
- **Visual language (must not look AI-generated):** Windows 11 feel (Mica, Segoe UI
  Variable, system accent colour), one icon family (Fluent System Icons), neutral
  chrome so the content supplies colour, 4 px spacing grid, 1 px separators instead
  of cards and drop shadows; **no gradients, glassmorphism or emoji**; motion only
  where it means something (≤150 ms); muted booru namespace colours. Dark and light
  themes.
- Sources consulted: Tropy forum (uniform grid ↔ keyboard navigation), GNOME Photos
  grid design notes, Lightroom Library and Immich bulk-action patterns.

## 10. Security

- Credentials and cookies: DPAPI at rest; on Linux, a clearly marked development
  key file. Never in logs, crash reports or the DB in plaintext.
- HTTPS only; cookies sent only to the domain they belong to.
- Downloaded files are untrusted input: never executed; decoders (libvips, FFmpeg,
  libmpv) pinned and updated via Dependabot.
- Export/filename templates sanitized; no path traversal outside the target folder.
- Polite networking: identifiable User-Agent, per-site rate limits, honour
  `Retry-After`; respect each site's API terms.

## 11. Testing & CI

- TDD per bead (red → green → refactor).
- Data: temporary SQLite files; migrations tested up from an empty DB.
- Online: recorded HTTP fixtures; **no live network in CI** (deterministic, no
  account bans). Optional manual "live smoke" command per adapter.
- UI: `Avalonia.Headless` view-model tests plus PNG render snapshots, so cloud
  sessions can check the visual result.
- GitHub Actions: **Linux** job (build + all tests) and **Windows** job (build +
  tests + NativeAOT `win-x64` publish uploaded as an artifact).
- Performance budgets (§7) become benchmark tests (BenchmarkDotNet) from M1/M2 on.

## 12. Roadmap (each = one beads epic)

| # | Milestone | Delivers | Depends on |
|---|---|---|---|
| M0 | Foundation | solution skeleton, CI (Linux + Windows), conventions, Avalonia shell + theme, headless screenshot harness | — |
| M1 | Library core | library folder, schema + migrations, import pipeline, hashing, `known_hashes`, thumbnails (image + video), virtualized grid, basic search | M0 |
| M2 | Tags & organization | namespaces, aliases/implications, tag editor + autocomplete, bulk tagging, query language, virtual + smart folders, inbox/archive, export | M1 |
| M3 | Viewer | in-app image viewer (animated), libmpv video, open in external program | M1 |
| M4 | Network & accounts | HTTP stack, download manager (download by URL), DPAPI secrets, cookies.txt, WebView2 login | M1 |
| M5 | Booru integration | Danbooru, Gelbooru, yande.re adapters; search/browse UI; download with tags + URLs; MD5 lookup | M2, M4 |
| M6 | Reverse image search | ImagePrep, IQDB, SauceNAO, ascii2d, apply tags, replace-with-original + hash history | M5 |
| M7 | Duplicates & alternates | pHash, candidate search, compare UI, remembered decisions, merge, alternate groups UI | M2, M3 |
| M8 | Light AI | ONNX/DirectML, model management, semantic duplicate/alternate suggestions, "find similar" | M7 |
| M9 | More sources | Pixiv, X, others (native adapters vs gallery-dl fallback decided there) | M5 |
| M10 | Release polish | NativeAOT packaging (portable zip + installer), settings, budget checks, accessibility pass | M6, M8, M9 |

Usable as a local tagger after **M2**; online features arrive one at a time after that.

**Backlog (not committed):** local AI auto-tagger (WD tagger ONNX), artist/tag
subscriptions, browser extension, Hydrus-style user-defined parsers.

## 13. Decisions deferred to milestone specs

- M1: Dapper vs hand-written ADO; exact DDL; thumbnail size(s) and format settings.
- M4: WebView package choice and licence check; secrets file format.
- M6: per-engine upload limits and default ImagePrep presets (verify against live docs).
- M8: embedding model choice (size vs quality) and download/licence terms.
- M9: X/Pixiv strategy (native adapter vs gallery-dl).
