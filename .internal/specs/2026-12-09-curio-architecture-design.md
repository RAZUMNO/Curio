# Curio — Architecture, Stack & Roadmap (design spec)

- **Date:** 2026-12-09 · **Status:** approved (brainstorm `ts-bx2`), stress-tested (`ts-ivh`)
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
| Target: Windows 11 (x64) | DPAPI, WebView2 and DirectML are available and used |
| AI development happens in **Linux cloud sessions** | Everything must build, run and be tested on Linux; Windows-only parts sit behind interfaces with Linux fallbacks or fakes |
| No Electron; fast, small footprint | Native UI toolkit, NativeAOT release builds, native media libraries |
| ~50k files expected, but use best-in-class techniques | Design and benchmark against **500k** synthetic files (10× headroom) |
| Limited token budget per session | Milestones sized for 1–3 sessions; stable, well-known APIs over novel ones |

## 3. Technology decisions

- **[D] Language/runtime:** C# on **.NET 10** (LTS).
- **[D] UI:** **Avalonia 12** (12.2 as of writing), MVVM via CommunityToolkit.Mvvm,
  compiled bindings only (required for NativeAOT). The thumbnail grid is our own
  `VirtualizingUniformGrid` panel, because core Avalonia has no virtualizing grid (ST-10).
  All UI strings live in `.resx` resources from M0: English first, and more languages
  can be added later without code changes (ST-11).
  *Rejected:* WinUI 3/WPF (cannot build on Linux); Rust + Slint/iced (smallest
  footprint, but the thumbnail grid, autocomplete, drag & drop, video surface and
  WebView login would all be hand-built, which costs more tokens per feature);
  Rust core + Avalonia over FFI (two toolchains plus an FFI layer).
- **[D] Database:** **SQLite** in WAL mode via `Microsoft.Data.Sqlite` (plus
  **Dapper.AOT** or hand-written ADO, decided in M1; plain Dapper is not AOT-safe). FTS5 for URL/note text; `sqlite-vec` for
  embeddings (M8). One writer connection fed by a write queue, many reader connections.
- **Images:** **libvips** via NetVips (fastest thumbnailing, shrink-on-load; JPEG,
  PNG, WebP, GIF, AVIF, HEIF, JXL, TIFF) for thumbnails, conversion and downsizing;
  formats the bundled libvips build cannot read (BMP, JPEG XL, possibly HEIC) are decoded
  through FFmpeg (M1 spec §7.5); SVG is rendered from memory for thumbnails and pHash
  (M1 spec §7.6);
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
- **[D] NativeAOT gate from M0 (ST-1):** every project sets `IsAotCompatible`, and
  trim/AOT analyzer warnings are errors. The Windows CI job does a real NativeAOT
  publish on every push. Only AOT-safe libraries are allowed (source-generated
  `System.Text.Json`, compiled bindings, no reflection scanning). Fall back to a
  self-contained ReadyToRun + trimmed build only with the user's approval.
- **Install-size budget (ST-5):** core app ≤ 120 MB unpacked, checked in CI
  (temporarily 130 since 2026-12-23, measured 121.3; M3 must bring it back to 120, ts-sla). One shared
  FFmpeg (M3 measures the options). The AI model, gallery-dl and possibly ONNX Runtime
  are optional downloads: the user consents, they come from pinned URLs, and they are
  checksum-verified.
- **Packaging and updates** (milestone MU; spec `2026-12-27-auto-update-design.md`, `ADR-0002`): one setup file made
  with Velopack (`vpk`), installed per user in `%LOCALAPPDATA%\CurioApp`. The code is public and versions are its
  GitHub releases. Curio downloads them itself and installs only what our ECDSA signature covers.
  `scripts/release.ps1` makes a release.
- **Licensing posture:** personal use first. Prefer permissive dependencies; LGPL
  (libvips, FFmpeg LGPL build) is acceptable when dynamically linked. Check every new
  native dependency's licence before adding it.

## 4. Solution layout

```
src/
  Curio.Core     domain types, interfaces, job scheduler, search-query parser (no IO deps)
  Curio.Data     SQLite schema + migrations, repositories, query → SQL compiler
  Curio.Media    type sniffing, SHA-256/MD5, perceptual hashes, libvips, FFmpeg
  Curio.Online   HTTP stack, cookie jars, download manager, site adapters, reverse-search engines
  Curio.AI       ONNX Runtime, embeddings, similarity index
  Curio.App      Avalonia UI (views, view-models, theme); the only project with Velopack
tools/
  Curio.Release  makes the signing keys and signs a release's list of versions; never shipped
tests/
  Curio.<X>.Tests (one per project), Curio.App.Tests (headless UI)
```

Dependency direction: `App → {Online, Media, AI, Data} → Core`. `Core` references
nothing else. Platform-specific services (DPAPI, WebView2, DirectML, "open with")
are interfaces in Core, with Windows implementations plus Linux dev/test fallbacks.

## 5. Library on disk (Hydrus-style hash store) [D]

```
<Library>/
  library.db        main SQLite DB (WAL)
  thumbs.db         thumbnail blobs (WebP): 256 px tier at import, 768 px tier lazily
                    (LRU, default 2 GB cap); disposable, regenerated on demand
  files/00…ff/<sha256>.<ext>    sharded by the first byte of SHA-256; the files root
                    is a setting (default <Library>/files), see "Locations" below
  files/.curio-library   which library the files folder belongs to: a small JSON file with
                    the library's random id (approved 2026-12-22, M1b)
  files/.staging/   in-flight imports (see write order, §7); always inside the files root
  .view/            temporary numbered hard links so external viewers step through files
                    in grid order (M3); same volume as the files root, never in a sync folder
  files/.trash/     soft-deleted files (inside the files root so the move is an atomic
                    rename); purged after a configurable N days (undo window)
  backups/          rolling library.db backups (daily + before each migration; keeps the
                    7 newest and 4 weekly ones, M2);
                    the folder is a setting (default <Library>/backups)
  library.lock      single-instance lock ("library already open")
  secrets.bin       site credentials, DPAPI-encrypted (CurrentUser scope)
```

Thumbnails are blobs in one SQLite file because opening 50k small files is slow on
NTFS, and Defender scans every file opened. Users never browse `files/` directly;
"custom folders" are virtual (§6) and **export** writes real folders. Every path in
the DB is relative to the library root, so the library can move between drives.
WebView2 profiles are **not** stored here (§10).

**Locations (approved 2026-12-10).** The DB stores no paths for stored files: a path
is derived from files root + hash + extension, so from M1 the files root is a setting
and moving it needs no DB rewrite. `.staging/` stays inside the files root so the final
rename is atomic (same volume). The backup folder is also a setting from M1 and may be
inside a cloud sync folder (Google Drive, Yandex Disk, MEGA…), because each backup is
one finished `VACUUM INTO` file. `library.db` and `thumbs.db` must stay on a local
disk: WAL does not work on network file systems, and sync clients upload a live DB and
its `-wal`/`-shm` files separately. From M1 the app warns when they are inside a
known sync folder or on a network drive (detection method decided in M1). Opening one
library from two PCs at once is not supported. A files root inside a cloud sync folder
(online-only files, reconciliation that does not hash them) is backlog item `ts-tm3`.

**Linked folders, versions and mirror (approved 2026-12-10, milestone M11, `ts-a9b`).**
- **Two kinds of files.** *Stored* files live in the hash store: immutable snapshots,
  identity = SHA-256. *Linked* files live in user-chosen **linked folders** and are
  indexed in place: identity = path inside the linked folder; the hash is recomputed
  when the file changes; tags, folders and URLs follow the file through saves and
  through renames detected inside the folder. Linked folders are for work in
  progress: multi-file projects (Blender with relative texture paths) and an app's
  "Open Recent" keep working unchanged. Duplicate detection covers linked files (by
  hash) but never moves or deletes them.
- **Edit a copy** copies a stored file into a linked folder (default `Working`) with
  its tags and URLs; from then on it is an ordinary linked file.
- **Save version to library** snapshots a linked file into the store, linked to its
  earlier versions (`version_of`).
- **Readable mirror:** user-chosen folders of read-only links with readable names
  (from `file_names` and export naming templates) for viewing in other apps. Hard
  links when on the same local volume as the files root; symbolic links otherwise,
  if Windows allows them; else unavailable, with an explanation. Never inside a
  cloud sync folder. Sync is one-way and only touches links it created. Files edited
  or added in the mirror are offered for import (never overwritten). When files are
  deleted in the mirror, the app **asks** whether to remove them from that
  Curio folder too. Deleting a stored file removes its mirror links first (a
  hard link would otherwise keep the data alive). The mirror is rebuildable, so it
  should be excluded from backups. Change checks read each file's own metadata, not
  the directory listing (NTFS listings can be stale for hard links). **No block
  cloning** (ReFS/Dev Drive only; linked folders already give safe editing on every
  drive; decided 2026-12-10).

## 6. Data model (logical; exact DDL in M1/M2 specs)

- `files` — id, **sha256** (unique among stored files; linked files, §5, are identified
  by path), storage (`store` | `linked`), linked_root_id?, rel_path?, disk_mtime
  (last-write time recorded at import and at each check, for cheap change detection),
  md5 (exact booru lookups), size, mime,
  width, height, duration_ms, frame_count, has_audio, phash (int64), pixel_hash?
  (images only, see below), pixel_hash_decoder (decoder id + version), status
  (`inbox` | `archived` | `trashed`), decode_state (`ok` | `unsupported` |
  `quarantined`), imported_at, modified_at. **Any file type can be stored**; types we
  cannot decode get a generic icon and "open externally".
- **Identity is content only (approved 2026-12-10).** SHA-256 is computed over the
  file's bytes; name, path, dates and source never affect it, so the same file saved
  under another name is recognized automatically. **Pixel hash:** SHA-256 over the
  decoded pixels plus width, height and frame count (all frames for animations; not
  for video). Two files with identical pixels but different bytes (metadata stripped,
  PNG re-saved) are treated as the **same file automatically**: the copy already in
  the library is kept, and the newcomer's SHA-256 goes into `known_hashes` (status
  `same_pixels`, pointing at the kept file) so either version is recognized instantly
  later. JPEG decoding is not bit-identical across decoder versions, so the decoder
  version is stored with each pixel hash and a background job recomputes them when
  it changes; lossless formats are unaffected.
- `file_names` — file_id, name (as it arrived, sanitized for display only), source
  (`import` | `download` | `site`), first_seen. **Every name a file arrived with is
  kept**: a re-download under a new name adds a row instead of losing it. Used by
  `name:` search and by export (and mirror) naming templates.
- `known_hashes` — hash, algo (`sha256` | `md5` | `pixel`), status (`in_library` |
  `replaced` | `same_pixels` | `deleted` | `ignored`), file_id?, replaced_by_file_id?, **phash**, do_not_reimport, first_seen,
  note. **Every hash ever seen stays here.** Importing a `replaced` hash reports "the
  original is already in the library" and links to it (the Discord → Gelbooru
  scenario). A file with new bytes but a pHash close to a known hash prompts *"looks
  like an image you already have"* (Skip / Import anyway / Compare) (ST-4).
- `urls`, `file_urls` — normalized URL, kind (`source` | `post` | `file` |
  `gallery`), file-to-URL role. A pasted URL that is already known is detected.
  Normalization rules are per site, e.g. strip Discord CDN `ex`/`is`/`hm` signature
  parameters and X size variants.
- `tag_groups` (called namespaces in earlier texts), `tags` (canonical form = NFKC → invariant
  lowercase → spaces to underscores, used for matching and uniqueness; display form kept
  separately) (ST-11) with their file counts, `tag_aliases` (synonyms, also used for
  pixiv ↔ booru mapping), `tag_parents` (parent/child), `file_tags` (file, tag, origin:
  `manual` | `site:<name>` | `ai`, added_at), `tag_rejections` (site or AI tags the user removed).
  Synonyms and parents **apply live when reading**; files keep only the tags they were given
  (user, 2026-12-21, M2 spec T1).
- `files.rating` (general, sensitive, questionable, explicit or none) is a property of the file,
  not a tag (user, 2026-12-21); `files.tag_count` counts the tags given to it.
- `folders` (a tree of manual collections, and a flat list of smart folders = saved queries),
  `folder_files` (manual membership, ordered); `export_items` (the planned names and outcomes
  of an export job).
- `relations` — duplicate decisions (`better` | `same` | `not_duplicate`), stored so
  they never resurface; `alternate_groups` + `alternate_members` (with an optional
  label such as "outfit: swimsuit"); parent/child; `version_of` (M11).
- `linked_roots` (path, scan state); `mirrors` (target folder, source folders, naming
  template, link kind); `mirror_links` (file, path, on-disk file id) (M11).
- `site_accounts` — site, auth kind (api_key | cookies | oauth | password); points
  into `secrets.bin` and never holds plaintext secrets.
- `jobs` — type, payload (JSON), state, attempts, last_error, timestamps; resumable.

## 7. Cross-cutting behaviour

- **Job scheduler (Core):** every long operation is a job with progress and
  cancellation. Bounded `Channel`s; per-domain concurrency: CPU work (hashing,
  thumbnails) = core count; network = 1–2 per host plus a per-site rate limit;
  DB writes go through the single writer. The UI thread only renders.
- **Write order, store ↔ DB (ST-3):** copy to `files/.staging/` → flush → commit the
  DB transaction → atomic rename into `files/xx/`. Deletion: mark trashed in the DB,
  then move the file. An old file is never removed until its replacement is verified
  and committed. A startup reconciliation job (incremental), plus an on-demand "check
  library" command, repairs or reports orphans, missing files and hash mismatches.
- **Windows file semantics, enforced on every OS (ST-2):** one `IFileStore` with retry
  and backoff on sharing violations (antivirus, previewers). Path and filename logic
  applies Windows rules (reserved names, trailing dots/spaces, long paths) even on Linux.
- **Untrusted-file limits (ST-8):** read dimensions from the header first; refuse a
  full decode above a configurable pixel limit (default 268 MP) and cap per-decode
  memory. **Poison-file quarantine:** a job records "decoding X" before native
  decoding; after a crash, X is marked `quarantined` on restart, so the app never
  crash-loops. Downloads are verified against the size and hash the server reported.
- **Search:** a query language with tags, `-exclusions`, `namespace:value`, OR groups
  `( a | b )`, and system predicates (`type:video`, `width:>1000`, `rating:s`,
  `inbox`, `url:`, `md5:`/`sha256:`). Parsed in Core, compiled to indexed SQL in Data.
- **Performance budget (measured, not assumed):** on a synthetic 500k-file library:
  3-tag query < 30 ms; autocomplete < 10 ms (prefix + FTS5 trigram, so Japanese
  substrings work); grid scroll at 60 fps with an LRU thumbnail memory cache (default
  128 MB); **cold start to first grid paint < 1.0 s**; **idle RAM < 150 MB** with the
  grid open (ST-6). Paging is **keyset (seek)** on the sort key, never `OFFSET`. SQL alone misses the query
  budget (measured 2026-12-21), so M2 adds an in-memory **tag index** of file sets behind the
  same `ISearchEngine` interface.
- **GPU:** Skia GPU rendering (Avalonia default), DirectML for AI, mpv hardware decode.

## 8. Key workflows

1. **Import** (drag & drop, folder, clipboard, URL): sniff type → SHA-256 + MD5 →
   check `known_hashes` (replaced → point to the original; existing → merge
   metadata, add the arrival name to `file_names` and the source URL) → pixel hash
   for images (identical pixels → same file, see §6) → move into store → thumbnail
   (libvips/FFmpeg) → pHash →
   [embedding if AI enabled]. Each stage is a resumable job. **Adding a folder recreates
   its subfolders as Curio folders** (can be turned off per import; folder names never
   become tags) (user, 2026-12-21, M2 spec T3).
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
   source URLs. A pasted post URL is resolved by the matching adapter. URLs that no
   native adapter recognizes go to the optional **gallery-dl fallback** (M4), and its
   metadata JSON is mapped to our tags and URLs (ST-7).
4. **Accounts:** API key, in-app WebView2 login (cookie capture) or `cookies.txt`
   import. All secrets are DPAPI-encrypted, never logged, and kept in per-domain jars.
   **Typed adapter failures** (`AuthExpired`, `RateLimited(retryAfter)`, `Challenge`,
   `SiteChanged`, `Unavailable`) are shown plainly, never as an empty result. A
   Cloudflare `Challenge` opens the site in WebView2 once, then reuses its
   `cf_clearance` cookie with the same User-Agent. A **site health** panel shows the
   last success, last error and remaining quota per site/engine (ST-7).
5. **Duplicates:** exact (SHA-256) → perceptual (pHash, Hamming distance, SIMD scan;
   multi-index hashing above ~1M files) → light AI (embeddings: crops, recolours,
   edits, alternate suggestions). Compare UI: side by side with synced zoom/pan,
   flicker/overlay diff, metadata comparison with the better values highlighted.
   Actions: keep left / keep right / keep both / alternates / not related. Tags,
   URLs and relations are merged into the kept file.
6. **Viewer:** zoom, pan, fit modes, animated formats, libmpv video, filmstrip,
   slideshow; "Open with…" uses the system default or a per-type external program.
7. **Export** a selection or a folder as ordinary files (M2): names from a pattern of tags and
   properties, planned once, then copied by a resumable job with a hash check and the Mark of the
   Web restored. It never overwrites, deletes only its own temporary files and never writes into
   the library. A target that is gone or full sets only that export aside (M2 spec §8).

## 9. UI/UX principles

- **Header and three panes** (new-look spec §6): the header has the library menu, the places
  (Inbox, All files, Tags, Trash; Downloads from M4) with counts, the search, Add files, and
  Jobs, Review, Check; left sidebar (Folders and Smart folders with cover pictures and
  counts); centre title row over a **uniform virtualized grid**
  (uniform cells keep arrow-key navigation predictable; Ctrl+wheel resizes); right
  **inspector** (preview, tags as chips grouped and coloured by namespace, add-tag box with
  autocomplete and counts, URLs, relations, file info).
- **Updates** (MU): a message beside the page title when a new version is ready, a section **Updates**, last in
  Settings, and one quiet line on the start page.
- **Keyboard-first:** arrows/Enter in the grid, `T` focuses tag entry, `A` archives, `F` adds
  to a folder, Shift+Del takes out of the open folder, Ctrl+E exports, Del =
  trash (undoable), Ctrl+Z for tag and folder edits, number keys in duplicate review; a **Ctrl+K command
  palette** comes in M10 (user, 2026-12-21).
- **Bulk = single:** selecting many files shows every tag with an "n of m"
  partial indicator; the same actions apply.
- **Never block:** jobs panel; messages and running work beside the page title; no modal spinners.
- **Visual language (must not look AI-generated)** (user, 2026-12-23): four themes to choose
  from, **Curio** (default), Silver Palace, Arknights: Endfield and Blue Archive, each with
  its own font, icons, controls and tile. They are described in
  `2026-12-23-new-look-design.md`, which wins over this section. For all of them: 4 px
  spacing grid, no glassmorphism or emoji, motion only where it means something (≤150 ms).
- Sources consulted: Tropy forum (uniform grid ↔ keyboard navigation), GNOME Photos
  grid design notes, Lightroom Library and Immich bulk-action patterns.

## 10. Security

- Credentials and cookies: DPAPI at rest. The development key-file store exists only
  in Debug/Linux builds; **release builds fail closed** (no DPAPI means no saved
  secrets, never plaintext). Never in logs, crash reports or the DB in plaintext.
- **One redaction layer** in the HTTP pipeline masks `api_key`, `user_id`, `password`,
  token query parameters and `Cookie`/`Authorization` headers in all logs and errors.
  Tests assert that no seeded secret reaches any log.
- **WebView2:** one profile per site under `%LOCALAPPDATA%\Curio\webview\<site>`
  (never inside the library), navigation locked to that site's domains and its login
  provider, plus "Sign out & wipe".
- One-time warning when adding a cookie-based account: it may violate the site's
  terms and risk a ban, so consider a secondary account. Conservative default rate limits.
- HTTPS only; cookies sent only to the domain they belong to.
- Downloaded files are untrusted input: never executed; decoders (libvips, FFmpeg,
  libmpv) pinned and updated via Dependabot.
- **Accepted residual risk (user decision, ST-9):** untrusted files are decoded
  in-process, so a decoder exploit could run code as the user. Mitigations: pinned and
  updated decoders, header-first limits, quarantine. A sandboxed out-of-process decoder
  (low-privilege AppContainer worker) is on the backlog and is revisited in M10.
- **Signed updates** (MU spec §9): the list of versions carries an ECDSA P-256 signature, and the app holds the public
  keys, an everyday one and a spare. Nothing unsigned is installed, and no setting changes the address or the keys.
  The repository is public, so nothing private is committed; the private keys are never in it.
- Optional downloads (AI model, gallery-dl, a theme's font) come only from pinned URLs, only on request, and are
  SHA-256 verified before use.
- Export/filename templates sanitized; no path traversal outside the target folder, and never
  into the library, its files folder or its backups, also through an alias (M2).
- Polite networking: identifiable User-Agent, per-site rate limits, honour
  `Retry-After`; respect each site's API terms.

## 11. Testing & CI

- TDD per task (red → green → refactor).
- Data: temporary SQLite files; migrations tested up from an empty DB.
- Online: recorded HTTP fixtures; **no live network in CI** (deterministic, no
  account bans). Optional manual "live smoke" command per adapter.
- UI: `Avalonia.Headless` view-model tests plus PNG render snapshots, so cloud
  sessions can check the visual result. Each theme brings its own open font, so
  snapshots look like the app on Windows.
- GitHub Actions: **Linux** job (build + all tests) and **Windows** job (build +
  **full test suite** including Windows-only tests + NativeAOT `win-x64` publish +
  install-size check, uploaded as an artifact).
- Each milestone ends with a short **Windows smoke checklist** (5–10 checks, about
  5 minutes) that the user runs on the CI artifact.
- Performance budgets (§7) become benchmark tests (BenchmarkDotNet) from M1/M2 on.

## 12. Roadmap (each has its own spec and plans)

| # | Milestone | Delivers | Depends on |
|---|---|---|---|
| M0 | Foundation | solution skeleton, CI (Linux + Windows, AOT publish gate, size check), conventions, `.resx` strings, Avalonia shell + theme, headless screenshot harness (bundled font), `VirtualizingUniformGrid` spike (500k items, 60 fps) | — |
| M1 | Library core | library folder (files-root and backup-folder settings, sync-folder warning), schema + migrations, import pipeline, hashing (SHA-256, MD5, pixel hash), arrival names, `known_hashes`, thumbnails (image + video), virtualized grid, basic search | M0 |
| M2 | Tags & organization | tag groups, live synonyms/parents, tag editor + autocomplete, rating, bulk tagging, query language, virtual + smart folders, inbox/archive, export, weekly backups | M1 |
| MD | New look | theme kit and four themes, new page layout, messages beside the title, counts and covers; MD-a: the Curio theme on every screen, MD-b: the three game themes. **M3 and every later milestone build their screens with the theme kit, in all four themes** | M2 |
| MU | Installer and updates | one-file installer (moved here from M10), the repository goes public and versions are its releases, signed updates that Curio finds and installs itself, a backup the first time a new version opens a library; spec `2026-12-27-auto-update-design.md`. **Built between MD-a and MD-b** (user, 2026-12-27) | MD-a |
| M3 | Viewer | in-app image viewer (animated), libmpv video, open in external program with grid-order navigation (`.view/` folder; list presets for IrfanView, mpv, VLC) | M1, MD |
| M4 | Network & accounts | HTTP stack + redaction, typed failures, download manager (download by URL), optional gallery-dl fallback, DPAPI secrets, cookies.txt, WebView2 login + Cloudflare flow, site health | M1 |
| M5 | Booru integration | Danbooru, Gelbooru, yande.re adapters; search/browse UI; download with tags + URLs; MD5 lookup | M2, M4 |
| M6 | Reverse image search | ImagePrep, IQDB, SauceNAO, ascii2d, apply tags, replace-with-original + hash history | M5 |
| M7 | Duplicates & alternates | pHash, candidate search, compare UI, remembered decisions, merge, alternate groups UI | M2, M3 |
| M8 | Light AI | ONNX/DirectML, model management, semantic duplicate/alternate suggestions, "find similar" | M7 |
| M9 | More sources | Pixiv (incl. native ugoira playback), X, others (native adapters vs gallery-dl decided there) | M5 |
| M10 | Release polish | portable zip (the installer comes with MU), code signing decision, settings, command palette (Ctrl+K), budget checks, accessibility pass, decision on a sandboxed decoder | M6, M8, M9, M11 |
| M11 | Linked folders, versions & mirror | linked folders (index in place, path identity, change watching), edit a copy, save version to library, version links, readable mirror (one-way, asks on deletions), project-file thumbnails as needed | M2, M3 |

Usable as a local tagger after **M2**; online features arrive one at a time after that.

**Ideas (not committed; bugs and follow-ups are in `docs/backlog.md`):** cloud sync folder as files location (`ts-tm3`,
after M1), local AI auto-tagger (WD tagger ONNX), artist/tag
subscriptions, browser extension, Hydrus-style user-defined parsers, sandboxed
out-of-process decoder (AppContainer), pixiv-tag translation helper, more UI
languages (e.g. Russian).

## 13. Decisions deferred to milestone specs

- M1: *resolved in `.internal/specs/2026-12-10-m1-library-core-design.md`*: hand-written
  ADO, exact DDL, 64-bit DCT pHash (Hamming ≤ 8), strict pixel hash; M1 also bundles a
  minimal custom LGPL ffmpeg/ffprobe for video thumbnails.
- M3: one shared FFmpeg: libmpv linked to shared FFmpeg DLLs, or libmpv-only frame
  grabs (measured against the size budget).
- M4: WebView package choice and licence check; secrets file format.
- M6: per-engine upload limits and default ImagePrep presets (verify against live docs).
- M8: embedding model choice (size vs quality) and download/licence terms.
- M9: X/Pixiv strategy (native adapter vs gallery-dl).

## Stress Test Results: architecture spec (`ts-ivh`)

### Resolved Decisions
- **ST-1 NativeAOT:** gated in CI from M0 (analyzers as errors, real Windows AOT
  publish on every push); AOT-safe libraries only; ReadyToRun fallback needs user approval.
- **ST-2 Windows vs Linux:** full test suite on Windows CI; Windows path rules
  enforced on every OS; retry on sharing violations; bundled font for snapshots;
  per-milestone Windows smoke checklist run by the user.
- **ST-3 Store/DB integrity:** fixed write order (staging → flush → commit → rename),
  reconciliation job, rolling `library.db` backups, single-instance lock, relative paths.
- **ST-4 Hash memory:** pHash on every known hash with a near-match prompt; per-site
  URL normalization; `do_not_reimport` for deliberately deleted files.
- **ST-5 Footprint:** ≤ 120 MB install budget checked in CI (130 until M3, ts-sla); one shared FFmpeg;
  optional components downloaded on consent and checksum-verified.
- **ST-6 Scale:** two thumbnail tiers (256 px eager, 768 px lazy, LRU 2 GB); keyset
  paging; budgets for cold start (< 1 s) and idle RAM (< 150 MB).
- **ST-7 Site fragility:** typed adapter failures; Cloudflare via a one-time WebView2
  pass; site health panel; gallery-dl fallback moved up to M4.
- **ST-8 Edge-case files:** store any type; header-first pixel and memory limits;
  poison-file quarantine; ugoira in M9; download integrity checks.
- **ST-9 Security:** release builds fail closed; tested log redaction; per-site
  WebView2 profiles outside the library, locked to the site's domains; ToS/ban
  warning; in-process decoding accepted as residual risk (sandbox on backlog, revisited M10).
- **ST-10 Thumbnail grid (reflexion):** our own `VirtualizingUniformGrid`, proven by an
  M0 spike (500k items, 60 fps).
- **ST-11 Localization and tags (reflexion):** canonical tag form (NFKC, lowercase,
  underscores) plus display form; trigram autocomplete; `.resx` strings from M0.

### Changes Made
- §3, §5, §6, §7, §8, §10, §11, §12, §13 updated inline (look for `ST-n` markers).
- 2026-12-10, user-approved review of §5: files-root and backup-folder settings plus a
  sync-folder warning (M1); cloud files location added to the backlog.
- 2026-12-10, user-approved: content-only identity stated explicitly, pixel hash with
  automatic same-file handling, and `file_names` for every arrival name (§6, §8, M1).
- 2026-12-10, user-approved: external viewers navigate in grid order (§5 `.view/`, M3).
- 2026-12-10, user-approved in the M1 brainstorm (`ts-o4j`): trash moved to
  `<files root>/.trash/`; `thumbs.db` also holds grid preview loops; idle-RAM budget is
  measured with grid playback off. Details: M1 spec §16.
- 2026-12-10, user-approved in the M1a plan stress-test (`ts-8et`): formats the bundled
  libvips cannot read are decoded through FFmpeg (M1 spec §7.5); SVG gets thumbnails and
  near-match checks from a render read from memory (M1 spec §7.6).
- 2026-12-10, user-approved: new milestone M11 (linked folders, edit a copy, save
  version, readable mirror that asks on deletions); `disk_mtime` recorded from M1.
- 2026-12-21, user-approved in the M2 brainstorm (`ts-793`, applied 2026-12-22): live tag rules,
  rating as a file property, folder import recreates folders, 4 weekly backups, command palette
  moved to M10, tag index required (§5–§9, §12). Details: M2 spec.
- 2026-12-23, as built in M2b (not a user decision): smart folders are a flat list, export
  workflow and its walls written down (§6, §8–§10). Details: M2 spec, "Build amendments (M2b)".
- 2026-12-23, user-approved (PR 21, `ts-8lt`): new milestone MD between M2 and M3 with four
  themes; visual language, panes, messages and snapshot font changed (§9, §11, §12). Details:
  new-look spec.
- 2026-12-27, written by Claude as built in MU (the design was approved by the user, PR 23): packaging and updates with
  Velopack, `tools/`, the Updates section and signed updates from a public repository (§3, §4, §9, §10). Details:
  auto-update spec, `ADR-0002`.

### Deferred / Parking Lot
- Sandboxed out-of-process decoder (backlog, decision in M10).
- Pixiv-tag translation helper; more UI languages (backlog).
- Exact pHash variant and threshold (M1); FFmpeg/mpv sharing (M3).

### Confidence Assessment
- Overall: **High** for architecture and data model; **Medium** for the online
  layer, which depends on third-party sites that change without notice.
- Areas of concern: the libmpv-in-Avalonia GL integration (no current reference
  implementation; prove early in M3); the X adapter long-term.
