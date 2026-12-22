# M1b See and Find Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use beads-superpowers:subagent-driven-development (recommended) or beads-superpowers:executing-plans to implement this plan task-by-task. Each Task is one bead under epic `ts-ahp` (ids in the table below). Steps within tasks use checkbox (`- [ ]`) syntax for human readability.

> **Build process (RAZUMNO, changed 2026-12-21 21:52 UTC; from Task 13 on; also in the project instructions):** easy tasks (UI layout, wording, tests, docs) are implemented on Sonnet at Medium effort with no per-task review; risky tasks (native code/interop, file deletion, security, concurrency) are implemented on Sonnet at Medium effort and get a quick single-pass Opus review at Low effort right after. Fix rounds have no level of their own any more; they count as implementation, so Sonnet at Medium effort. Opus reviews at Low effort in batches at the checkpoints after Tasks 16 and 26. The final whole-milestone review runs on Opus at High effort, at most two rounds. A task that fits neither list is classified when it starts, and the choice is stated when reporting it. (Tasks 9 to 11b used the earlier levels: risky tasks, fix rounds and reviews at High.)

**Goal:** Make the M1a library visible and usable: a minimal LGPL ffmpeg built in CI, video probing and frames, thumbnails in `thumbs.db`, the image decode fallback and SVG rendering, then the App screens (create/open library, import, search over system predicates and names, a virtualized grid of thumbnails, inspector, Jobs, Import review, Library check, settings), grid preview loops and "Make a thumbnail", with the M1 budgets measured and a Windows smoke checklist.

**Architecture:** Media gains an ffmpeg/ffprobe child-process runner, a thumbnail maker and two extra decoders (ffmpeg fallback, SVG from memory); Data gains `thumbs.db`, structured import results, the search compiler and id streaming; Core gains the search parser and a few interfaces. The App gets a composition root (`LibraryHost`) that owns one open library and enforces the start-up and shutdown order, and MVVM screens (CommunityToolkit.Mvvm, compiled bindings) on top of it. The UI thread only renders; all library work runs on worker threads and posts results back.

**Tech Stack:** .NET SDK 10.0.405 · Avalonia 12.2.1 (+ SkiaSharp via Avalonia.Skia) · CommunityToolkit.Mvvm 8.4.2 · Microsoft.Data.Sqlite 10.0.16 · NetVips 3.2.0 + NetVips.Native 8.18.8 · FFmpeg (pinned release ≥ 7.1, LGPL, built in CI) · System.Text.Json source generation · xunit.v3 3.2.2 + Avalonia.Headless.XUnit 12.2.1.

**Spec:** `.internal/specs/2026-12-10-m1-library-core-design.md` (§3, §5, §7, §9–§13, §15, Build amendments). Frame: `.internal/specs/2026-12-09-curio-architecture-design.md` (§3–§9). **Epic:** `ts-ahp`. Previous phase: `.internal/plans/2026-12-10-m1a-store-and-import.md` (merged in PR #7).

**User decisions for this phase (2026-12-13, thread "Build M1b thumbnails, grid and import UI"):**
1. SVG (`ts-ahp.3`): render from memory as planned, knowing libvips rates its SVG reader untrusted. Only `svgload_buffer`/`svgload_source` are unblocked; the file-path SVG reader stays blocked.
2. Near-match (`ts-ahp.12`): `ignored` pHashes join the near-match scan like `deleted` ones, so look-alikes of skipped files are held; exact skipped bytes still end `Skipped(ignored)`.
3. Import report (`ts-ahp.9`): give the exact reason for every kept original (no Recycle Bin on the drive, Recycle Bin turned off, too big for the Recycle Bin, size unknown, recycling failed, library copy in the Trash, library copy missing, file changed after copying, inside the library). `DeletedPermanently` is never shown as kept.

**Claude's calls in this plan (the user can overrule; list them in the PR body):**
- `=` with a unit means "rounds to" (`duration:30s` finds 29.5–30.5 s, `size:2mb` finds 1.5–2.5 MB); without a unit it is exact. A number with decimals sets its own precision (decision 2026-12-21): the unit's size divided by ten per decimal digit typed, never below 1, so `size:1.5mb` finds 1.5 MB ± 0.05 MB and `duration:1.25s` finds 1.25 s ± 5 ms.
- "All files" means Inbox + Archived (not the Trash); the Trash is its own view.
- The import options dialog opens before every import (drop, Add files/folder, Ctrl+V), with a live file count and the Recycle Bin notes.
- Trash: Del moves to the Trash with an Undo toast; in the Trash view Ctrl+R restores (Del does nothing there).
- Missing or changed bundled ffmpeg: the library still opens, video thumbnails and video loops are off, and a banner says to reinstall.
- A failed daily backup shows a dismissable banner; a failed `quick_check` stops the maintenance steps that write.
- Relocating an unreachable files root is refused while a files-root move is pending, and it never deletes or moves files.
- Added during the build (Task 2 review): files stored `unsupported` (M1a's BMP/JPEG XL/HEIC/SVG, or videos imported while ffmpeg was missing) are re-analysed in the background when the analyzer can read more (Task 6b).
- `0002_search.sql` may be amended in place by Task 25 (M1b is unreleased), as 0001 was in M1a.

**Plan format (2026-12-14):** usage limits cut the plan writers off twice, so most tasks are written in a lean format: files, interfaces, acceptance criteria, the named failing tests and the design, with full code only where the design is subtle. Task 11a carries full code. Implementers write the rest test-first against the real M1a APIs (read the files; where this plan and the code disagree, the code wins and the report says so).

**Task beads:** see the table in "Task list". Existing outline beads are claimed; the new beads were created at execution start (2026-12-14) and their ids are in this table; the beads are chained in table order. Put the bead id in each task's commit message.

**Windows CI checkpoints:** CI runs on every push to `claude/**`. Push the session branch after Tasks 1, 2, 5, 11, 16 and 26 (the ffmpeg build, video, the decode fallback, the App host, the grid, the smoke self-tests), and whenever a task changes Windows-only code. The PR into `main` needs the user's go-ahead.

**Before you start (gate):** run `bash scripts/dotnet-setup.sh`, then `dotnet --version` (must print 10.0.405) and `bash scripts/bd-setup.sh`. If the SDK cannot be downloaded, stop and ask the user (wrong cloud environment).

## Global Constraints

- SDK `10.0.405` (`global.json`), `net10.0`, `Nullable` enable, `TreatWarningsAsErrors` true. No `NoWarn`, no `#pragma` suppressions (CLAUDE.md).
- Every non-test project is `IsAotCompatible`. No reflection: source-generated JSON (`JsonSerializerContext`), `[LibraryImport]`/`[GeneratedComInterface]` for native interop, compiled bindings with `x:DataType` in every `.axaml` (`AvaloniaUseCompiledBindingsByDefault` is on), CommunityToolkit.Mvvm source generators (`[ObservableProperty]`, `[RelayCommand]`).
- Dependency direction: Core references no Curio project; Data and Media reference only Core; App references all; `ArchitectureTests` stay green. App-only services live in `src/Curio.App/Services/`.
- Data access is hand-written ADO.NET over `Microsoft.Data.Sqlite` (spec B8). Values are always bound as parameters, never concatenated into SQL (spec §11).
- Times are UTC Unix milliseconds (`long`); the UI formats them in local time. Hashes are raw bytes in SQLite; lowercase hex only for display and search input.
- Write order (spec §9.2): staging → flush → commit → atomic rename. Deletion: mark in DB, then move. Never a permanent delete of a user's original (ST-M1-3).
- Windows path rules apply on every OS (frame ST-2). All file access to the library goes through `IFileStore`.
- **ffmpeg/ffprobe** (spec §9.3): started by full path from the app folder (never `PATH`), SHA-256 checked against hashes embedded in the app at build time, arguments passed as an argument list (no shell), inputs prefixed `file:` with `-protocol_whitelist file,pipe`, `-nostdin`, process tree killed on timeout (probe 10 s, frame 20 s). Tests may point `FfmpegTools` at another folder; the app never does.
- **Untrusted files** (spec §9.3): every native decode (libvips, including decoding an ffmpeg frame) takes the `DecodeMemoryGate` weighted by its estimate and runs inside the quarantine marker (`IDecodeMarker`), never holding the marker while waiting on the gate. Exception (ts-ahp.31): the once-per-process SVG font warm-up renders the app's own constant SVG under a render slot and the gate but no marker (there is no library file to quarantine).
- **UI rules** (spec §10, frame §9): all user-visible text in `src/Curio.App/Resources/Strings.resx` (`LocalizationTests` flags literals); colours, sizes and spacing from `Themes/Tokens.axaml` (`ThemeTokenTests`); 4 px spacing grid; no gradients, shadows-as-cards or emoji; motion ≤ 150 ms and only where it means something; never block the UI thread (no `.Result`/`.Wait()` on the UI thread, no modal spinners); keyboard-first. Displayed arrival names go through `DisplayText.SanitizeName` (Task 17) and show the real extension separately.
- **Strings.resx key naming:** PascalCase with an area prefix: `Start…`, `Open…`, `Banner…`, `Toast…`, `Import…`, `Jobs…`, `Report…`, `Search…`, `Grid…`, `Inspector…`, `Review…`, `Check…`, `Settings…`, `Thumb…`, `Common…` (OK, Cancel, Close, Retry). Format strings use `{0}`-style placeholders and are formatted with `CultureInfo.CurrentCulture`.
- **Headless UI tests:** `[AvaloniaFact]`/`[AvaloniaTheory]`; snapshots via `Snapshots.Capture(topLevel, name)` into `artifacts/snapshots/*.png` (read them to check visual changes); see the `avalonia12-gotchas` beads memory (`bd recall avalonia12-gotchas`).
- No live network in tests. Test media is generated in the test (NetVips) except files under `tests/fixtures/`. Tests that need a real ffmpeg use `TestFfmpeg` (Task 1): they skip with a message when none is found, and fail instead of skipping when the `CI` environment variable is `true`.
- Bead IDs in every commit message; run `bash scripts/bd-save.sh` and `git add .beads/` before each commit (CLAUDE.md).
- Settings defaults (spec §15): thumbnail cache cap (`t768` + loops) 2 GB; in-memory thumbnail cache 128 MB; Play in grid "GIFs and videos" (Off when Windows animation effects are off); delete originals after import off, remembered per user; near-match ≤ 8; pixel limit 268 MP; trash purge 30 days; remember deleted files on; backups keep 7.

## Shared interfaces (the contract between tasks)

Every task uses these names and signatures exactly. A task that finds one unworkable stops and reports it (the controller updates this section and every task that uses it).

**Core (`src/Curio.Core`)**
- `Import/ImageAnalysis` (existing record) gains trailing optional members: `long? DurationMs = null, bool? HasAudio = null, EncodedThumb? Thumb = null` (Task 2 adds the first two, Task 3 the third). `Thumb` is the `t256` made from the analysis read.
- `Import/IMediaAnalyzer` (existing) gains `Task<ImageAnalysis> AnalyzeVideoAsync(string path, AnalysisLimits limits, CancellationToken ct)` (Task 2) and `Task<ImageAnalysis> AnalyzeVectorAsync(string path, AnalysisLimits limits, CancellationToken ct)` (Task 6). `AnalyzeImageAsync` keeps its signature.
- `Import/IVideoProbe.cs` (Task 2): `sealed record VideoInfo(long? DurationMs, int? Width, int? Height, bool HasAudio, int? FrameCount, string? VideoCodec)` (width/height as displayed, after the rotation in the display matrix); `interface IVideoProbe { Task<VideoInfo?> ProbeAsync(string path, CancellationToken ct); Task<byte[]?> GrabFramePngAsync(string path, long atMs, int maxSide, CancellationToken ct); }` (null = unreadable, timeout or crash). `static class VideoFrames { static long AutomaticFrameMs(long? durationMs) }` → 10% of the duration, 0 when unknown or under 1 s.
- `Thumbs/Thumbs.cs` (Task 3): `enum ThumbKind { T256, T768, Loop }`; `sealed record EncodedThumb(byte[] Data, int Width, int Height)` (WebP; animated for `Loop`); `static class ThumbSpec { const int SmallSide = 256; const int LargeSide = 768; const int WebpQuality = 80; const int GeneratorVersion = 1; static string SourceKey(Hash256 sha256, long? thumbTimeMs) }` → `"<sha256 hex>:<thumbTimeMs or -1>:<GeneratorVersion>"`; `interface IThumbnailMaker { Task<EncodedThumb?> MakeAsync(string path, FileType type, int maxSide, long? atMs, CancellationToken ct); }` (fit in `maxSide`², no upscaling, orientation applied, first frame or the chosen time/frame, null when the file cannot be rendered).
- `Jobs/ImportJobResult` (Task 7): `sealed record ImportJobResult(string Kind, string? Reason, long? FileId, string Original)` — `Kind` = `ImportOutcomeKind` name, `Original` = `OriginalAction` name; serialized with `JobJson` into `jobs.outcome`; `static ImportJobResult Parse(string? outcome)` also accepts the M1a plain kind name.
- `Import/ImportOutcome.cs` (Task 7): `OriginalAction` gains `KeptRecycleBinOff`, `KeptTooBigForRecycleBin`, `KeptRecycleSizeUnknown`, `KeptRecycleFailed` (existing `KeptNoRecycleBin` now means only "this drive has no Recycle Bin").
- `Files/IRecycleBin.cs` (Task 7): `RecycleResult` gains `RecycleBinOff`, `TooBigForRecycleBin`, `SizeUnknown` (`NoRecycleBin` = the volume has none); `enum RecycleVolumeState { Available, NoRecycleBin, TurnedOff, Unknown }`; `IRecycleBin.CanRecycleVolume(string)` is replaced by `RecycleVolumeState ProbeVolume(string path)`.
- `Import/ImportReport.cs` (Task 7): pure summary of one batch: `sealed record ImportReport(int Total, IReadOnlyDictionary<ImportOutcomeKind, int> ByKind, IReadOnlyDictionary<OriginalAction, int> Originals, IReadOnlyList<ImportReportLine> Problems, IReadOnlyList<long> InTrashFileIds)` with `static ImportReport Build(IEnumerable<(string SourcePath, ImportJobResult Result)> results)`; `sealed record ImportReportLine(string SourcePath, string Kind, string? Reason, string Original)` (every Failed, Skipped and HeldForReview item, and every item whose original was kept or deleted permanently).
- `Search/` (Task 9): AST `abstract record SearchNode`; `sealed record AndNode(IReadOnlyList<SearchNode> Terms)`, `OrNode(IReadOnlyList<SearchNode> Terms)`, `NotNode(SearchNode Term)`, `PredicateNode(Predicate Predicate)`; `abstract record Predicate` with `TypePredicate(TypeFilter Filter, string? Format)`, `ComparePredicate(CompareField Field, CompareOp Op, long Value, long Unit)` (base units px/bytes/ms; `Unit` = the typed unit's size, 1 for px/bytes/ms; `Eq` with `Unit > 1` means "rounds to") (`CompareField { Width, Height, SizeBytes, DurationMs }`), `StatusPredicate(FileStatusFilter Status)` (`Inbox, Archived, Trashed`), `ImportedPredicate(long FromMs, long ToMs)` (half-open UTC range), `HashPredicate(HashAlgoFilter Algo, byte[] Hash)` (`Md5, Sha256, Pixel`), `NamePredicate(string Text)`, `BareWordPredicate(string Word)` (matches nothing); `enum TypeFilter { Image, Video, Animation, Format }`; `enum CompareOp { Eq, Lt, Gt, Le, Ge }`; `sealed record SearchChip(int Start, int Length, string Text, string? ErrorCode)`; `sealed record ParseResult(SearchNode? Query, IReadOnlyList<SearchChip> Chips, bool HasBareWords)` (`Query` is null when any chip has an error); `static class SearchParser { static ParseResult Parse(string text, DateTimeOffset now, TimeZoneInfo zone) }`. Error codes are stable strings (`SearchErrors`: `unknown_predicate`, `bad_value`, `bad_operator`, `bad_hash`, `bad_date`, `unbalanced_group`, `unbalanced_quote`, `empty_group`, `too_complex`) that the App maps to `Strings.resx`.
- `Search/ISearchEngine.cs` (Task 10): `enum LibraryView { Inbox, All, Trash }`; `enum SortKey { Imported, Size, Resolution, Duration }`; `sealed record SortOrder(SortKey Key, bool Descending)` with `static SortOrder Default` = imported, newest first; `sealed record SearchRequest(SearchNode? Query, LibraryView View, SortOrder Sort)`; `sealed record DeletedHashNotice(HashAlgoFilter Algo, bool Skipped, long? AtMs)` (`Skipped` = the row is `ignored`; `AtMs` = `known_hashes.status_changed_at`, null for rows older than 0002); `interface ISearchEngine { IAsyncEnumerable<long[]> StreamIdsAsync(SearchRequest request, CancellationToken ct); Task<IReadOnlyList<DeletedHashNotice>> DeletedHashesAsync(SearchNode? query, CancellationToken ct); }` — the first chunk is small (`SearchEngine.FirstChunk` = 512 ids) so it paints at once, later chunks are `SearchEngine.Chunk` = 32,768 ids, in keyset order (`(sort_key, id)` seek, never `OFFSET`).
- `Text/DisplayText.cs` (Task 17): `static string SanitizeName(string name)` (strips C0/C1 controls and U+202A–U+202E, U+2066–U+2069, U+200E/U+200F), `static (string Stem, string Extension) SplitName(string sanitized)`.

**Data (`src/Curio.Data`)**
- `Thumbs/ThumbnailStore` (Task 4) over `thumbs.db` (own migrations, embedded under `src/Curio.Data/Migrations/Thumbs/`, resource prefix `Curio.Data.Migrations.Thumbs.`): `sealed record ThumbRow(long FileId, ThumbKind Kind, byte[] Data, int Width, int Height, string SourceKey)`; `ThumbRow? Get(long fileId, ThumbKind kind)`; `Task PutAsync(long fileId, ThumbKind kind, EncodedThumb thumb, string sourceKey)`; `Task DeleteFilesAsync(IReadOnlyCollection<long> fileIds)`; `void Touch(long fileId, ThumbKind kind)` (batched: flushed at most every 5 s and on dispose); `ThumbCacheSize Size()` = `sealed record ThumbCacheSize(long SmallBytes, long CachedBytes, long FileBytes)` (`t256` bytes, `t768`+`loop` bytes, `thumbs.db` + WAL on disk); `Task<int> EvictToCapAsync(long capBytes)` (oldest `last_access` first, only `t768` and `loop`); `Task ClearAsync()`; built by `static Task<ThumbnailStore> OpenAsync(string path, IClock clock, IFileStore files)`; also `Task DeleteAsync(long fileId, IReadOnlyCollection<ThumbKind> kinds)` and `long CachedBytes` (Task 4; a `thumb_totals` table kept by triggers holds the byte totals). `FilesRepository.GetThumbSource` returns a `ThumbSource` record (Task 4). `ThumbnailService.GetAsync` reads synchronously before rendering: call it off the UI thread. `LibrarySession.Thumbs` (new property) owns it; a `thumbs.db` that fails to open or migrate is deleted and recreated (it is disposable); disposed before `Db`.
- `Thumbs/ThumbnailService` (Task 4): `ThumbnailService(LibrarySession session, IThumbnailMaker maker)`; `Task<EncodedThumb?> GetAsync(long fileId, ThumbKind kind, CancellationToken ct)` (stored row when its source key is current, else regenerated from the stored file, stored, cap enforced; concurrent requests for one key share one render; null for trashed-and-gone, unsupported or quarantined files); `Task<EncodedThumb?> RenderStagedAsync(string stagedPath, FileType type, int maxSide, CancellationToken ct)` (Import review peek; memory only); `Task InvalidateAsync(long fileId)` (after "Make a thumbnail"); job type `ThumbnailService.RebuildJobType = "thumbs_rebuild"` with `JobHandler AsRebuildHandler()`.
- `LibrarySettings` (Core record) gains `long ThumbCacheCapBytes { get; init; } = 2L << 30;` (Task 4).
- `Repositories/JobStore` (Task 7): `Task<long> NextBatchIdAsync()`; `Task<IReadOnlyList<JobRecord>> ListBatchAsync(long batchId)`; `Task<IReadOnlyList<long>> ListOpenBatchIdsAsync()` (batches with jobs not yet dismissed).
- `Search/SearchEngine : ISearchEngine` (Task 10) and `Search/SqlCompiler` (internal); migration `Migrations/Library/0002_search.sql` (sort indexes, `known_hashes.status_changed_at`).
- `Thumbs/PreviewLoopJob` (Task 22): `const string JobType = "preview_loop"`, `static JobHandler Handler(ThumbnailService thumbs)`, `static string Payload(long fileId)`; `ImportPipeline.OnImported` (`Action<long, FileType>?`, set by the host; called after commit and rename, outside locks) enqueues it.
- `Queries/FileQueries` (Tasks 16–17): `static Task<IReadOnlyList<TileInfo>> GetTilesAsync(SqliteDatabase db, IReadOnlyList<long> ids, CancellationToken ct)` with `sealed record TileInfo(long Id, string Mime, string Ext, int? Width, int? Height, long? DurationMs, int? FrameCount, DecodeState State, string Status)`; `static Task<FileDetails?> GetDetailsAsync(SqliteDatabase db, long id, CancellationToken ct)` (Task 17 defines `FileDetails`).

**Media (`src/Curio.Media`)**
- `Video/FfmpegTools` (Task 1): `enum FfmpegStatus { Ready, Missing, Tampered }`; `sealed record FfmpegManifest(string Version, string FfmpegSha256, string FfprobeSha256, string ConfigHash)` (source-generated JSON); `sealed class FfmpegTools { static FfmpegTools Locate(string folder, FfmpegManifest? expected); FfmpegStatus Status; string FfmpegPath; string FfprobePath; string? Version; }` (`expected` null = test mode: no hash check, version read from `ffmpeg -version`); `static FfmpegManifest? FfmpegManifest.Embedded` reads the manifest the build embedded into `Curio.Media` (null in a build without one).
- `Video/ProcessRunner` (Task 1): `sealed record ProcessResult(int ExitCode, byte[] Stdout, string StderrTail, bool TimedOut)`; `interface IProcessRunner { Task<ProcessResult> RunAsync(string exe, IReadOnlyList<string> args, TimeSpan timeout, long maxStdoutBytes, CancellationToken ct); }`; `sealed class ProcessRunner : IProcessRunner` (kills the process tree on timeout, cancellation or an over-long stdout).
- `Video/VideoProbe : IVideoProbe` (Task 2): `VideoProbe(FfmpegTools tools, IProcessRunner runner)`.
- `Imaging/ThumbnailEncoder` (Task 3): `static EncodedThumb Encode(NetVips.Image image)` (sRGB 8-bit, alpha kept, metadata stripped, WebP q80); `Imaging/ThumbnailMaker : IThumbnailMaker` (Task 3): `ThumbnailMaker(DecodeMemoryGate gate, IDecodeMarker marker, IVideoProbe? video, FfmpegImageDecoder? fallback, Func<long>? pixelLimit = null)` (Task 3 typed `fallback` as `object?` until Task 5 changes it; `pixelLimit` null = 268 MP; a further trailing `Func<long>? animationWorkCap = null`; Task 11b passes both from the library settings). The read-plan helpers (`ImageReadPlan`, `DecodePeakBytes`, `ShrinkRead`, `DecodeFrameAsync`) live in the internal static class `Imaging/ImageReads` (Task 3). Animation frame timing everywhere (Tasks 3, 22, 23, 24) uses `Core/Thumbs/AnimationTiming.EffectiveDelayMs(int rawMs)` (raw ≤ 10 ms → 100 ms).
- `Imaging/FfmpegImageDecoder` (Task 5): `FfmpegImageDecoder(FfmpegTools tools, IProcessRunner runner)`; `Task<DecodedFrame?> DecodeAsync(string path, long pixelLimit, CancellationToken ct)` with `sealed record DecodedFrame(int Width, int Height, byte[] Rgba, bool OpaqueAlpha, string DecoderId, bool ProfileKnown)`. Built in Task 5 (additive): `DecodedFrame` also has `byte[]? IccProfile`, `bool MultiFrame` and `ComputePixelHash()`; `ProbeAsync(string path, string sniffedExt, CancellationToken ct)` → `FfmpegImageInfo?`; `DecodeAsync(path, info, pixelLimit, headerIcc, ct)`; `DecodePeakBytes`; `FallbackExts`; `ExpectedCodecs` (bmp→bmp, jxl→jpegxl/jpegxl_anim, heic→hevc, avif→av1; anything else Unsupported). Decoder ids are `ffmpeg/<FfmpegTools.DecoderVersion>/<codec>`; `FfmpegTools.DecoderVersion` = `<version>+<first 8 hex of the manifest ConfigHash>` (plain version without a manifest). `sealed record DecoderVersions(string Libvips, string? Ffmpeg)` lives in `Core/Import/DecoderIds.cs`; `PixelHashRecompute.RunAsync(DecoderVersions current, CancellationToken ct)`. Task 11b passes `new DecoderVersions(VipsSetup.LibvipsVersion, tools.Status == Ready ? tools.DecoderVersion : null)` and gives one `FfmpegImageDecoder` to both `MediaAnalyzer` and `ThumbnailMaker`.
- `Imaging/SvgRenderer` (Task 6): `static NetVips.Image? Render(byte[] svg, int longestSide, TimeSpan timeout)` (from memory only; transparency on white). As built, `Render` is **internal** (tests only); production code uses the guarded path inside `MediaAnalyzer.AnalyzeVectorAsync` / `ThumbnailMaker` (render slot, then bytes, then `SvgPreScan`, then gate lease and marker). User decision 2026-12-19: pre-scan, then draw in-process (no helper process): `SvgMarkupCheck` + `SvgPreScan` refuse internal DTD subsets, unchecked encodings, huge text runs, deep nesting, too many elements/uses/filters, long references, and scans over 2 s; a render past 10 s is abandoned, not stopped (accepted residual risk). `ImageAnalysis` gains a trailing `bool Busy` (no free SVG render slot): the import stores the file `unsupported` and sets setting `SettingsRepository.ReanalysisDueKey` (`reanalysis_due`) to 1. `VipsSetup.SvgRendering` is the single on/off switch. ts-ahp.31: every guarded SVG render first awaits a once-per-process font warm-up (`SvgFontWarmUp`, one tiny text render, 2 min cap, holding nothing while waiting) before its 10 s clock starts; Windows measured 8.2 s on a cold CI runner. `MediaAnalyzer.WarmUpSvgFontsAsync(CancellationToken)` lets Task 11b start it in the background at library open.
- `MediaAnalyzer` (existing) constructor becomes `MediaAnalyzer(DecodeMemoryGate gate, IDecodeMarker marker, IVideoProbe? video = null, FfmpegImageDecoder? fallback = null)`.
- `Previews/PreviewLoopMaker` (Task 22): `PreviewLoopMaker(DecodeMemoryGate gate, IDecodeMarker marker, FfmpegTools? tools, IProcessRunner runner)`; `Task<EncodedThumb?> MakeAsync(string path, FileType type, int? frameCount, long? durationMs, CancellationToken ct)`.

**App (`src/Curio.App`)**
- `Services/AppSettings.cs` (Task 11): `sealed record AppSettings { string? LastLibraryPath; bool DeleteOriginals; PlayInGrid? PlayInGrid; }` (null `PlayInGrid` = follow Windows animation effects); `enum PlayInGrid { Off, GifsOnly, GifsAndVideos }`; `sealed class AppSettingsStore(string path) { AppSettings Load(); void Save(AppSettings s); static string DefaultPath(); }` (`%LOCALAPPDATA%\Curio\settings.json`; `$XDG_DATA_HOME` or `~/.local/share/Curio/settings.json` elsewhere; atomic write; a corrupt file loads defaults).
- `Services/LibraryHost.cs` (Task 11): `sealed class LibraryHost : IAsyncDisposable` exposing `LibrarySession Session`, `JobScheduler Scheduler`, `JobStore Jobs`, `ImportPipeline Pipeline`, `ImportReviewActions Review`, `TrashService Trash`, `LibraryCheck Check`, `MoveFilesRoot Move`, `ThumbnailService Thumbs`, `ISearchEngine Search`, `MediaServices Media`, `IRecycleBin RecycleBin`, `ISyncFolderDetector SyncDetector`, `MaintenanceRunner Maintenance`; `event Action<HostNotice>? Notice` (raised on a worker thread); `event Action? SettingsChanged` (Task 20, after a settings save); `Task<bool> RecheckFilesRootAsync()` (Task 21); `static Task<LibraryHost> OpenAsync(HostOpenRequest request, PlatformServices platform, IProgress<OpenStage> progress, CancellationToken ct)`; `enum OpenStage { Locking, Migrating, Repairing, Ready }`; `sealed class LibraryOpenException(OpenFailure failure, string? detail)`, `enum OpenFailure { Locked, TooNew, NotALibrary, AlreadyExists, Unreadable }`; `abstract record HostNotice` with `SyncFolderNotice(SyncFolderHit Hit, SyncTarget Target)` (`enum SyncTarget { Database, FilesRoot }`), `IntegrityNotice(string Detail)`, `MovePendingNotice(string Target, string Error)`, `FilesRootUnavailableNotice(string FilesRoot)` (Task 21), `PauseNotice(string JobType, string? Reason)`, `BackupFailedNotice(string Detail)`, `FfmpegNotice(FfmpegStatus Status)`; `IReadOnlyList<HostNotice> StartupNotices` (found while opening); `sealed record HostOpenRequest(string Root, bool Create)`; `static Task<string> RestoreNewestBackupAsync(string root, PlatformServices platform)`; `static class PlatformFactory { static PlatformServices CreateDefault(); static MediaServices CreateMedia(LibrarySession session, PlatformServices platform, out FfmpegStatus ffmpeg); }`; `sealed record MediaServices(MediaAnalyzer Analyzer, IThumbnailMaker Thumbnails, IVideoProbe? Video, FfmpegTools? Ffmpeg, PreviewLoopMaker? Loops)`; `sealed record PlatformServices(IClock Clock, IFileStore Files, IRecycleBin RecycleBin, ISyncFolderDetector SyncDetector, IFreeSpace FreeSpace, string AppFolder)`.
- `Services/MaintenanceRunner.cs` (Task 11): the delayed low-priority start-up work (`quick_check` first, then the daily backup + `Rotate(7)`, start-up check slices, trash purge, pixel-hash recompute, re-analysis of `unsupported` files (Task 6b), thumbnail cache eviction, near-match index idle drop), sequential, starting `MaintenanceRunner.StartDelay` (5 s) after the first grid paint, yielding between slices while imports run or a search streams. `bool IsBusy`, `event Action? BusyChanged`.
- `Services/IUiServices.cs` (Task 12): `interface IDialogService { Task<bool> ConfirmAsync(string title, string message, string confirmText); Task<IReadOnlyList<string>> PickFilesAsync(); Task<string?> PickFolderAsync(string title); }`; `interface IToastService { void Show(ToastMessage toast); }` with `sealed record ToastMessage(string Text, IReadOnlyList<ToastAction> Actions)`, `sealed record ToastAction(string Label, Func<Task> Run)`; `BannerViewModel`s live in `ShellViewModel.Banners` (`ObservableCollection<BannerViewModel>`, each with `Text`, `Actions`, `Dismissable`).
- `Services/IUiDispatcher.cs` (Task 12): `interface IUiDispatcher { void Post(Action action); }`, `AvaloniaUiDispatcher` (posts to `Dispatcher.UIThread`); tests use `tests/Curio.App.Tests/ImmediateUiDispatcher.cs` (runs inline). `sealed record UiContext(IUiDispatcher Dispatcher, IDialogService Dialogs, IToastService Toasts, AppSettingsStore AppSettings)`. Every library view-model takes `(LibraryHost host, UiContext ui, …)` and posts UI-bound state changes through `ui.Dispatcher`; long work runs with `Task.Run` (or the scheduler) and never on the UI thread.
- `Views/LibraryPage.axaml` (Task 12) has named slots that later tasks fill with their own `UserControl` (bound with `DataContext="{Binding <Child>}"`): `SidebarCommands` (a `StackPanel` above the navigation list; Task 13 adds "Add files…" / "Add folder…"), `SearchSlot` (15), `GridSlot` (15/16), `InspectorSlot` (17), `JobsSlot` (14), `ReviewSlot` (18), `CheckSlot` (19). Until filled, a slot is an empty `ContentControl`. `LibraryPageViewModel` creates its children in its constructor; each task adds its child there. The tile context menu is defined by Task 16 (Trash / Restore); Task 24 adds "Make a thumbnail…". The sidebar header has a "Library" menu button (Task 12) with Close library, Open another library…, and Settings… (disabled until Task 20).
- `ViewModels/ShellViewModel` (Task 12) replaces `MainWindowViewModel`: `object? CurrentPage` = `StartPageViewModel` | `OpeningPageViewModel` | `LibraryPageViewModel`. `LibraryPageViewModel` (Task 12) holds `NavItem` views (Inbox, All files, Trash; Folders, Smart folders, Downloads stay disabled placeholders), `SearchBarViewModel Search` (Task 15), `GridViewModel Grid` (Tasks 15–16), `RightPaneViewModel RightPane` with `enum RightPaneTab { Info, Jobs, Review, Check }` and `InspectorViewModel Inspector` (17), `JobsViewModel Jobs` (14), `ImportReviewViewModel Review` (18), `LibraryCheckViewModel CheckPanel` (19), and the status bar (`StatusText`, `ActivityText`). Settings open in a separate `SettingsWindow` (Task 20); "Make a thumbnail…" in `MakeThumbnailWindow` (Task 24).

## File Structure

```
.github/workflows/ci.yml                       + ffmpeg job (cached), artifacts into test and publish jobs (Task 1), self-tests (Task 26)
scripts/ffmpeg/versions.sh, build.sh, LICENSES/  pinned sources + SHA-256, cross build (win64) and native build (linux64) (Task 1)
scripts/make-video-fixtures.sh                 regenerates tests/fixtures/video/ (Task 2)
tests/fixtures/video/                          tiny videos + recorded ffprobe JSON (Task 2)
src/Curio.Core/
  Import/IVideoProbe.cs (2), ImportReport.cs (7); ImageAnalysis/IMediaAnalyzer/ImportOutcome changes (2, 3, 6, 7)
  Thumbs/Thumbs.cs (3)
  Jobs/ImportJobResult.cs (7); JobScheduler store-error pause (7)
  Files/IRecycleBin.cs changes (7)
  Search/SearchAst.cs, SearchParser.cs (9), ISearchEngine.cs (10)
  Text/DisplayText.cs (17)
src/Curio.Data/
  Migrations/Thumbs/0001_thumbs.sql, Thumbs/ThumbnailStore.cs, Thumbs/ThumbnailService.cs (4)
  Migrations/Library/0002_search.sql (10), Migrations/Library/0003_quarantine.sql (11a)
  Library/LibrarySession.cs (thumbs.db 4; start-up hooks 11a; degraded open 21), Library/LibraryRestore.cs (11a)
  Search/SqlCompiler.cs, SearchEngine.cs (10)
  Queries/FileQueries.cs (16, 17)
  Maintenance/QuarantineStore.cs (11), RelocateFilesRoot.cs (21), PreviewLoopJob.cs (22)
  Import/ImportPipeline.cs (2, 3, 4, 7), NearMatchIndex + KnownHashesRepository (8)
src/Curio.Media/
  Video/FfmpegTools.cs, FfmpegManifest.cs, ProcessRunner.cs (1), FfprobeJson.cs, VideoProbe.cs (2)
  Imaging/ThumbnailEncoder.cs, ThumbnailMaker.cs (3), FfmpegImageDecoder.cs (5), SvgRenderer.cs (6); MediaAnalyzer, VipsSetup changes
  Previews/PreviewLoopMaker.cs (22)
  Platform/RecycleBin.* (7), AnimationSettings.Windows.cs (23)
src/Curio.App/
  Services/AppSettings.cs, AppSettingsStore.cs, LibraryHost.cs, MaintenanceRunner.cs (11), IUiServices.cs, DialogService.cs, ToastService.cs (12),
           ImportSources.cs, FolderWalker.cs (13), TileLoader.cs, ThumbnailMemoryCache.cs (16), PreviewPlayer.cs (23)
  ViewModels/ShellViewModel.cs, StartPageViewModel.cs, OpeningPageViewModel.cs, LibraryPageViewModel.cs, BannerViewModel.cs (12),
             ImportOptionsViewModel.cs (13), JobsViewModel.cs, ImportReportText.cs (14), SearchBarViewModel.cs, GridViewModel.cs,
             ResultList.cs, FileTile.cs (15, 16), InspectorViewModel.cs (17), ImportReviewViewModel.cs (18),
             LibraryCheckViewModel.cs (19), SettingsViewModel.cs (20), MakeThumbnailViewModel.cs (24)
  Views/ MainWindow (12), StartPage, OpeningPage, LibraryPage (12), ImportOptionsDialog (13), JobsPanel (14), InspectorPanel (17),
         ImportReviewPanel (18), LibraryCheckPanel (19), SettingsWindow (20), MakeThumbnailWindow (24)
  Program.cs                                   + --self-test-media runs the analyzer, --self-test-video (Task 26)
docs/benchmarks/m1-library.md                   M1b section (Task 25)
docs/windows-smoke/M1.md                        Windows smoke checklist (Task 26)
docs/media-formats.md                           ffmpeg fallback column (Task 5)
```

## Task list

| # | Task | Bead | Depends on |
|---|---|---|---|
| 1 | ffmpeg minimal LGPL build in CI, `FfmpegTools`, `ProcessRunner` | `ts-o51` | — |
| 2 | Video probe, frame grab, video analysis in the pipeline | `ts-0it` | 1 |
| 3 | Thumbnail encoder and maker; `t256` from the analysis read | `ts-ahp.21` | 2 |
| 4 | `thumbs.db`, `ThumbnailService`, cache cap, rebuild | `ts-mkv` | 3 |
| 5 | Image decode fallback via ffmpeg (BMP, HEIC, JPEG XL) | `ts-ahp.2` | 4 |
| 6 | SVG rendered from memory | `ts-ahp.3` | 4 |
| 6b | Re-analyse `unsupported` files when the analyzer can read more | `ts-ahp.28` | 2, 5, 6 |
| 7a | Structured import job results, batch reports, exact reasons for kept originals | `ts-ahp.9` | — |
| 7b | Scheduler store-write failures pause the job type (`store_error`) | `ts-ahp.7` | 7a |
| 8 | Ignored pHashes join the near-match scan | `ts-ahp.12` | — |
| 9 | Search parser | `ts-zzc` | — |
| 10 | SQL compiler, keyset id streaming, sort indexes | `ts-ahp.22` | 9 |
| 11a | Host support in Core and Data: quarantine store, backup restore, start-up hooks | `ts-ls3` | 4, 10 |
| 11b | App host: app settings, `LibraryHost`, start-up and shutdown order, maintenance | `ts-ls3` | 11a, 7b |
| 12 | App shell: start and opening pages, library page layout, banners, toasts, dialogs | `ts-ahp.23` | 11 |
| 13 | Import sources: drag and drop, Add files/folder, Ctrl+V, import options | `ts-ces` | 12 |
| 14 | Jobs panel, batch reports, summary toast, pause banners | `ts-ahp.24` | 13 |
| 15 | Search bar, result streaming, views, grid reset (closes `ts-ahp.1`) | `ts-qkr` | 12 |
| 16 | Tiles: visible-range loading, thumbnail memory cache, badges, Del/restore | `ts-ahp.25` | 15 |
| 17 | Inspector | `ts-5ij` | 16 |
| 18 | Import review panel and the in-Trash prompt | `ts-ahp.13` | 14, 16 |
| 19 | Library check panel | `ts-ahp.26` | 12 |
| 20 | Settings window | `ts-kbd` | 12 |
| 21 | Files root unavailable: degraded open, relocate, forget an old root | `ts-ahp.15`, `ts-ahp.19` | 20 |
| 22 | Preview loops | `ts-c3b` | 4 |
| 23 | Grid playback | `ts-zug` | 16, 22 |
| 24 | Make a thumbnail | `ts-i4m` | 16 |
| 25 | M1 benchmarks | `ts-ahp.27` | 16, 23 |
| 26 | NativeAOT self-tests on the real paths, Windows smoke checklist M1 | `ts-s9p`, `ts-ahp.18` | all |

Tasks run in table order (the order also satisfies the dependencies). `ts-ahp.1` closes with Task 15.

---

### Task 1: ffmpeg minimal LGPL build in CI, `FfmpegTools`, `ProcessRunner` (`ts-o51`)

**Files:**
- Create: `scripts/ffmpeg/versions.sh`, `scripts/ffmpeg/build.sh`, `scripts/ffmpeg/LICENSES/` (licence texts of FFmpeg LGPL-2.1, dav1d, libjxl, highway, brotli, zlib, copied from the pinned tarballs by `build.sh`, not committed)
- Modify: `.github/workflows/ci.yml` (new `ffmpeg` job; `build-test` needs it), `src/Curio.Media/Curio.Media.csproj` (embed the manifest), `src/Curio.App/Curio.App.csproj` (copy the exes and notices to publish)
- Create: `src/Curio.Media/Video/FfmpegManifest.cs`, `FfmpegTools.cs`, `ProcessRunner.cs`
- Test: `tests/Curio.Media.Tests/Video/ProcessRunnerTests.cs`, `FfmpegToolsTests.cs`, `tests/Shared/TestFfmpeg.cs` (linked into Media.Tests and Data.Tests with `<Compile Include="..\Shared\TestFfmpeg.cs" />`)

**Interfaces:**
- Consumes: nothing from M1b.
- Produces (shared interfaces): `FfmpegStatus`, `FfmpegManifest` (+ `FfmpegJson` source-generated context, `static FfmpegManifest? Embedded`), `FfmpegTools.Locate(string folder, FfmpegManifest? expected)` with `Status`, `FfmpegPath`, `FfprobePath`, `Version`; `ProcessResult`, `IProcessRunner`, `ProcessRunner`; test helper `TestFfmpeg.Tools` (`FfmpegTools?`), `TestFfmpeg.Require()` (returns tools or skips/fails), `TestFfmpeg.VersionAtLeast(int major, int minor)`.

**Acceptance Criteria:**
- `scripts/ffmpeg/build.sh win64 <out>` and `build.sh linux64 <out>` build FFmpeg (pinned release ≥ 7.1) and ffprobe from tarballs verified by SHA-256 in `versions.sh`, LGPL only (no `--enable-gpl`/`--enable-nonfree`), with dav1d, libjxl and zlib, protocols `file` and `pipe` only, encoders `png`/`rawvideo`, muxers `image2pipe`/`rawvideo`, no network and no autodetect; the win64 exes import no DLL outside Windows' own (checked with `objdump -p` in the script).
- The output folder holds `ffmpeg(.exe)`, `ffprobe(.exe)`, `ffmpeg-manifest.json`, `ffmpeg-LICENSES.txt`, `ffmpeg-SOURCE.txt` (tarball URLs + SHA-256, the configure line, the container digest, how to rebuild).
- CI builds both targets in a container pinned by digest, caches the result by `hashFiles('scripts/ffmpeg/**')`, uploads `ffmpeg-win64`/`ffmpeg-linux64`; the test jobs get `CURIO_FFMPEG_DIR`; the Windows publish folder contains the exes and notices and still passes the 120 MB size check.
- `FfmpegTools.Locate` never looks at `PATH`: with a manifest it answers Missing (an exe absent), Tampered (a SHA-256 differs) or Ready; without one (tests) Ready when both exist, version from `ffmpeg -version`.
- `ProcessRunner` passes arguments as a list (no shell), kills the whole process tree on timeout, on cancellation and when stdout exceeds its cap, keeps the last 4 KB of stderr, and returns (does not throw) for a non-zero exit.

**As built (final review):** The win64 `ffmpeg-LICENSES.txt` also carries the mingw-w64 runtime and winpthreads notice. The publish ships `THIRD-PARTY.md` and the packages' licence notices, checked by `scripts/check-publish-notices.sh` (a CI step).

**Design:**
- `versions.sh` exports `FFMPEG_VERSION`, `FFMPEG_URL`, `FFMPEG_SHA256` and the same for `DAV1D`, `LIBJXL`, `HIGHWAY`, `BROTLI`, `ZLIB`, plus `BUILD_IMAGE=ubuntu:24.04@sha256:<digest>`. Look up real current versions and **fetch the real SHA-256 values** (`curl -fsSL <url> | sha256sum`) and the image digest (`docker buildx imagetools inspect ubuntu:24.04` or the registry API); never invent them. libjxl's release tarball has no submodules: pin highway and brotli tarballs and point libjxl's CMake at them (`-DJPEGXL_FORCE_SYSTEM_HWY=ON -DJPEGXL_FORCE_SYSTEM_BROTLI=ON` after building them into the prefix, `-DJPEGXL_ENABLE_TOOLS=OFF -DBUILD_TESTING=OFF -DJPEGXL_ENABLE_SKCMS=ON` (bundled), `-DBUILD_SHARED_LIBS=OFF`).
- `build.sh` runs inside `$BUILD_IMAGE` (the CI step does `docker run --rm -v "$PWD:/src" -w /src "$BUILD_IMAGE" bash scripts/ffmpeg/build.sh win64 /src/artifacts/ffmpeg/win64`); it installs `build-essential nasm meson ninja-build cmake pkg-config mingw-w64` with apt inside the container, downloads each tarball, checks `sha256sum -c`, builds zlib, dav1d (meson cross file for mingw), brotli, highway, libjxl (cmake toolchain file for mingw) into a prefix, then FFmpeg:

```bash
common=(--disable-everything --disable-autodetect --disable-network --disable-doc --disable-debug --disable-ffplay
  --enable-ffmpeg --enable-ffprobe --enable-static --disable-shared --enable-pic
  --enable-decoders --enable-demuxers --enable-parsers --enable-bsfs
  --enable-protocol=file,pipe --enable-encoder=png,rawvideo --enable-muxer=image2pipe,rawvideo
  --enable-filter=scale,format,fps,select,trim,setpts,transpose,hflip,vflip,crop,pad,xstack,null,copy
  --enable-zlib --enable-libdav1d --enable-libjxl
  --pkg-config-flags=--static --extra-cflags="-I$PREFIX/include" --extra-ldflags="-L$PREFIX/lib")
[[ $target == win64 ]] && common+=(--target-os=mingw32 --arch=x86_64 --cross-prefix=x86_64-w64-mingw32- --extra-ldflags=-static)
```

  Check the pinned FFmpeg's `fftools/` source (e.g. `ffmpeg_demux.c`/`ffmpeg_filter.c` stream-group handling) for the filters its CLI inserts for HEIF tile grids and autorotation, and add any missing one to the list; record the check in `ffmpeg-SOURCE.txt`. Verify LGPL: `./configure` output says `License: LGPL version 2.1 or later`. Write `ConfigHash` = `sha256sum scripts/ffmpeg/versions.sh scripts/ffmpeg/build.sh | sha256sum`.
- CI: the `ffmpeg` job (ubuntu-latest, `permissions: contents: read`, no secrets) restores the cache, builds when missing, uploads both folders. `build-test` gets `needs: ffmpeg`, downloads its OS's folder to `artifacts/ffmpeg/` and sets `CURIO_FFMPEG_DIR` (bash: `echo "CURIO_FFMPEG_DIR=$PWD/artifacts/ffmpeg" >> $GITHUB_ENV`). `dotnet build` then embeds the manifest (Media csproj: `<EmbeddedResource Include="$(MSBuildThisFileDirectory)../../artifacts/ffmpeg/ffmpeg-manifest.json" LogicalName="ffmpeg-manifest.json" Condition="Exists(...)" />`), and the App csproj copies `ffmpeg.exe`, `ffprobe.exe`, `ffmpeg-LICENSES.txt`, `ffmpeg-SOURCE.txt` with `CopyToPublishDirectory="PreserveNewest"` when they exist (Windows only).
- `FfmpegTools` file names: `ffmpeg.exe`/`ffprobe.exe` on Windows, `ffmpeg`/`ffprobe` elsewhere. Hashing streams the file (`SHA256.HashDataAsync`) — `Locate` is synchronous but documented as "call on a worker thread" (25 MB ≈ 20 ms).
- `ProcessRunner.RunAsync`: `ProcessStartInfo { FileName = exe, UseShellExecute = false, RedirectStandardOutput/Error = true, RedirectStandardInput = true, CreateNoWindow = true }` + `ArgumentList`; close stdin at once; read stdout into a `MemoryStream` with a cap (over it → kill), stderr through a 4 KB ring; `using var timer = CancellationTokenSource.CreateLinkedTokenSource(ct); timer.CancelAfter(timeout)`; on cancel: `process.Kill(entireProcessTree: true)` then `WaitForExitAsync(CancellationToken.None)`; rethrow `OperationCanceledException` only when `ct` itself was cancelled, else return `TimedOut = true`.

- [ ] **Step 1: Write the failing tests** — `ProcessRunnerTests`: `Captures_stdout_and_exit_code` (run `dotnet --version`: exit 0, stdout starts with a digit), `Kills_on_timeout` (Linux: `/bin/sh -c "sleep 30 & sleep 30"`; Windows: `powershell -NoProfile -Command "Start-Sleep 30"`; timeout 500 ms → `TimedOut`, returns in < 5 s, and on Linux the child `sleep` is gone: check `/proc` for a `sleep 30` whose parent was the shell), `Stops_at_the_stdout_cap` (`dotnet --info` with a 16-byte cap → killed, `Stdout.Length <= 16`), `Cancellation_throws_and_kills`, `Nonzero_exit_is_returned` (`dotnet nosuchcommand`). `FfmpegToolsTests`: fake exe files in a temp dir — `Missing_when_an_exe_is_absent`, `Tampered_when_a_hash_differs`, `Ready_when_hashes_match` (manifest built from the files' real hashes), `Never_uses_PATH` (folder empty, PATH has a fake `ffmpeg` → Missing), `Manifest_round_trips_json`. Integration: `Ffprobe_runs_from_the_located_folder` (`TestFfmpeg.Require()`; `ffprobe -version` exit 0).
- [ ] **Step 2: Run** `dotnet test tests/Curio.Media.Tests --filter "FullyQualifiedName~Video"` → FAIL (types missing).
- [ ] **Step 3: Implement** `FfmpegManifest`, `FfmpegTools`, `ProcessRunner`, `TestFfmpeg` (env `CURIO_FFMPEG_DIR`, else the folder of `ffmpeg` on `PATH` — tests only — else `Assert.Skip("no ffmpeg: set CURIO_FFMPEG_DIR")`, but `Assert.Fail` when env `CI` is `true`).
- [ ] **Step 4: Run** Step 2's command → PASS (locally the integration test uses `/usr/bin` ffmpeg 6.1).
- [ ] **Step 5: Write the build scripts and CI**, then check them: `bash -n scripts/ffmpeg/*.sh`; run `bash scripts/ffmpeg/build.sh linux64 /tmp/ffm` locally in Docker if available, otherwise natively with the same steps, at least once (record the time and sizes in the report). Push the branch (checkpoint) and watch the `ffmpeg` job; fix until green on both targets and the Windows size check passes. Record the win64 exe sizes and the cold/cached CI times in the task report.
- [ ] **Step 6: Full suite** `dotnet build` (0 warnings) and `dotnet test --filter "Category!=Performance"` → PASS.
- [ ] **Step 7: Commit** — `bash scripts/bd-save.sh && git add scripts/ffmpeg .github/workflows/ci.yml src/Curio.Media src/Curio.App/Curio.App.csproj tests/Shared tests/Curio.Media.Tests .beads/ && git commit -m "feat(ts-o51): minimal LGPL ffmpeg built in CI, FfmpegTools and ProcessRunner (ts-o51)"`

---

### Task 2: Video probe, frame grab, video analysis in the pipeline (`ts-0it`)

**Files:**
- Create: `src/Curio.Core/Import/IVideoProbe.cs` (`VideoInfo`, `IVideoProbe`, `VideoFrames`)
- Create: `src/Curio.Media/Video/FfprobeJson.cs`, `VideoProbe.cs`
- Modify: `src/Curio.Core/Import/IMediaAnalyzer.cs` (`ImageAnalysis` + `DurationMs`, `HasAudio`; `AnalyzeVideoAsync`), `src/Curio.Media/Imaging/MediaAnalyzer.cs` (constructor + `AnalyzeVideoAsync`), `src/Curio.Data/Import/ImportPipeline.cs` (`AnalyseAsync` dispatch on `MediaKind`, `NewFileFrom` maps duration/audio)
- Create: `scripts/make-video-fixtures.sh`, `tests/fixtures/video/tiny.mp4`, `tiny.webm`, `short.mp4`, `rotated.mp4`, `broken.mkv`, `tests/fixtures/video/probe/*.json`
- Test: `tests/Curio.Media.Tests/Video/VideoProbeTests.cs`, `VideoProbeIntegrationTests.cs`, `tests/Curio.Media.Tests/MediaAnalyzerTests.cs` (video cases), `tests/Curio.Data.Tests/ImportPipelineTests.cs` (video import), `tests/Shared/FakeProcessRunner.cs`

**Interfaces:**
- Consumes: Task 1 `FfmpegTools`, `IProcessRunner`, `TestFfmpeg`; M1a `MediaAnalyzer`, `DecodeMemoryGate.EnterAsync`, `IDecodeMarker.Enter`, `PHashReader`, `ImportPipeline.AnalyseAsync`/`NewFileFrom`, `FileType`/`MediaKind`, the pipeline's `ResourceGates.Cpu`.
- Produces: `VideoInfo`, `IVideoProbe`, `VideoFrames.AutomaticFrameMs`, `VideoProbe(FfmpegTools tools, IProcessRunner runner)` with `ProbeTimeout = 10 s`, `FrameTimeout = 20 s`; `IMediaAnalyzer.AnalyzeVideoAsync`; `ImageAnalysis.DurationMs/HasAudio`; `MediaAnalyzer(DecodeMemoryGate gate, IDecodeMarker marker, IVideoProbe? video = null, FfmpegImageDecoder? fallback = null)` (the `fallback` parameter is added by Task 5; add only `video` now); `FakeProcessRunner` (records calls, returns queued results).

**Acceptance Criteria:**
- `ProbeAsync` runs `ffprobe` by full path with `-protocol_whitelist file,pipe` and the input `file:<full path>`, parses duration, displayed width/height (swapped for a ±90° display matrix), `nb_frames`, audio presence and codec, and returns null for a file without a video stream, an unreadable file, a non-zero exit or a timeout (10 s, process tree killed).
- `GrabFramePngAsync` runs `ffmpeg -nostdin` with the same input rules, seeks to the time, emits one PNG of at most `maxSide` px on stdout, retries once at 0 when a seek returns nothing, and returns null on failure or timeout (20 s).
- `VideoFrames.AutomaticFrameMs` = 10% of the duration; 0 for unknown durations and clips under 1 s.
- Importing a video fills `duration_ms`, `has_audio`, `width`, `height`, `frame_count` (when ffprobe knows it) and the pHash from the automatic frame; there is no pixel hash; a video ffprobe cannot read, or whose frame times out, is stored with `decode_state = unsupported`.
- The PNG frame is decoded by libvips under the decode memory gate and inside the quarantine marker.

**Design:**
- Probe args: `["-v","error","-hide_banner","-protocol_whitelist","file,pipe","-of","json","-show_format","-show_streams","file:" + fullPath]`, stdout cap 4 MB. `FfprobeJson`: `record FfprobeOutput(List<FfprobeStream>? Streams, FfprobeFormat? Format)`; `FfprobeStream(string? CodecType, string? CodecName, int? Width, int? Height, string? NbFrames, string? Duration, Dictionary<string,string>? Tags, List<FfprobeSideData>? SideDataList, FfprobeDisposition? Disposition)`; `FfprobeSideData(string? SideDataType, int? Rotation)`; snake_case names via `[JsonPropertyName]`; `[JsonSerializable(typeof(FfprobeOutput))] partial class FfprobeJsonContext`. Ignore streams whose `disposition.attached_pic == 1`. Rotation: side data `Display Matrix` `rotation` or tag `rotate`; |rotation| == 90 or 270 → swap width/height. Duration: stream duration, else format duration (seconds, invariant culture) → ms.
- Frame args: `["-v","error","-nostdin","-hide_banner","-protocol_whitelist","file,pipe","-ss", seconds(atMs),"-i","file:"+fullPath,"-map","0:v:0","-frames:v","1","-vf",$"scale=w='min({maxSide},iw)':h='min({maxSide},ih)':force_original_aspect_ratio=decrease","-f","image2pipe","-c:v","png","-"]`, stdout cap 64 MB; empty stdout and `atMs > 0` → retry with `-ss 0`.
- `AnalyzeVideoAsync`: probe (no marker: out of process); null → `Unsupported` analysis; frame at `AutomaticFrameMs(duration)` with maxSide 1024; null → `Unsupported` with the probe's dimensions/duration kept; else read the PNG header (`Image.NewFromBuffer` header only) for its size, take the gate for `width * 4 * 1280 + width * height * 4` bytes, then inside `marker.Enter(path)` compute the pHash from the buffer (factor `PHashReader`'s grey/flatten steps into `PHashReader.FromImage(Image image)` used by both paths; Task 3 replaces it with the one-read version). Return `ImageAnalysis(w, h, frameCount, null, null, phash, lowDetail, Ok, DurationMs: d, HasAudio: a)`.
- Pipeline: `AnalyseAsync` dispatches `MediaKind.Video` → `AnalyzeVideoAsync` under the same CPU gate; `NewFileFrom` passes `a.DurationMs` and `a.HasAudio`; the library-check adopt path uses the same `AnalyseAsync`.
- Fixtures (`scripts/make-video-fixtures.sh`, system ffmpeg; commit outputs, each < 60 KB): `tiny.mp4` (H.264 64×48, 1 s, 10 fps, silent AAC track), `tiny.webm` (VP9 64×48, 1 s, no audio), `short.mp4` (0.4 s), `rotated.mp4` (`-display_rotation 90` or `-metadata:s:v rotate=90`, so displayed 48×64), `broken.mkv` (a valid header followed by random bytes); `probe/<name>.json` = recorded ffprobe output for the fake-runner tests.

- [ ] **Step 1: Write the failing tests** — `VideoProbeTests` (fake runner): `Probe_args_use_full_path_whitelist_and_file_prefix`, `Probe_parses_recorded_json` (theory over each recorded JSON: duration, size, rotation swap, audio, frames), `Probe_returns_null_on_timeout_or_nonzero_exit`, `Probe_returns_null_without_a_video_stream` (audio-only JSON, attached-pic-only JSON), `Frame_args_seek_and_scale`, `Frame_retries_at_zero_when_seek_returns_nothing`, `Automatic_frame_is_ten_percent_or_zero`. `VideoProbeIntegrationTests` (`TestFfmpeg.Require()`): every fixture probes as expected; `rotated.mp4`'s frame PNG is portrait; `broken.mkv` → null or a null frame. `MediaAnalyzerTests`: `Video_analysis_fills_duration_audio_and_phash` (fake probe returning a generated PNG), `Video_without_frame_is_unsupported`. `ImportPipelineTests`: `Importing_a_video_records_duration_audio_and_phash_without_pixel_hash` (fixture `tiny.mp4` with a fake probe), `Unreadable_video_is_stored_unsupported`.
- [ ] **Step 2: Run** `dotnet test tests/Curio.Media.Tests --filter "FullyQualifiedName~Video"` and `dotnet test tests/Curio.Data.Tests --filter "FullyQualifiedName~video"` → FAIL (types missing).
- [ ] **Step 3: Implement** Core types, `FfprobeJson`, `VideoProbe`, `MediaAnalyzer.AnalyzeVideoAsync` (+ `PHashReader.FromImage`), the pipeline dispatch, the fixtures script and fixtures.
- [ ] **Step 4: Run** Step 2's commands → PASS; full suite → PASS (existing pHash golden values unchanged: `FromImage` is a pure refactor for images).
- [ ] **Step 5: Commit** — `bash scripts/bd-save.sh && git add src/Curio.Core/Import src/Curio.Media src/Curio.Data/Import/ImportPipeline.cs scripts/make-video-fixtures.sh tests/fixtures/video tests/Shared tests/Curio.Media.Tests tests/Curio.Data.Tests .beads/ && git commit -m "feat(ts-0it): video probe, frame grab and video analysis in imports (ts-0it)"`

---

### Task 3: Thumbnail encoder and maker; `t256` from the analysis read (`ts-ahp.21`)

**Files:**
- Create: `src/Curio.Core/Thumbs/Thumbs.cs`, `src/Curio.Media/Imaging/ThumbnailEncoder.cs`, `ThumbnailMaker.cs`
- Modify: `src/Curio.Core/Import/IMediaAnalyzer.cs` (`ImageAnalysis.Thumb`), `src/Curio.Media/Imaging/MediaAnalyzer.cs` (one shrink read for pHash + `t256`; video `t256`), `PHashReader.cs` (`FromThumbnail`)
- Test: `tests/Curio.Media.Tests/ThumbnailEncoderTests.cs`, `ThumbnailMakerTests.cs`, `MediaAnalyzerTests.cs`, `PHashTests.cs` (re-pinned values if they move)

**Interfaces:**
- Consumes: Task 2 `IVideoProbe`, `VideoFrames`, `MediaAnalyzer` (video path); M1a `ImageProbe.Read`, `ImageReads.DecodePeakBytes` (was `MediaAnalyzer.DecodePeakBytes`), `ShrinksOnLoadBounded`, `DecodeMemoryGate`, `VipsSetup.LoaderMatches`.
- Produces: `ThumbKind`, `EncodedThumb`, `ThumbSpec` (`SmallSide`, `LargeSide`, `WebpQuality`, `GeneratorVersion`, `SourceKey(Hash256, long?)`), `IThumbnailMaker`; `ThumbnailEncoder.Encode(Image)`; `ThumbnailMaker(DecodeMemoryGate gate, IDecodeMarker marker, IVideoProbe? video, FfmpegImageDecoder? fallback)` (Task 5 adds `fallback`; add the parameter now with a null default and ignore it); `PHashReader.FromThumbnail(Image thumb)`; `ImageAnalysis.Thumb`. `ImageReads.ImageReadPlan` (internal static, shared with `ThumbnailMaker`): `static (bool Read, long PeakBytes) Plan(ImageHeader h, long pixelLimit, long budgetBytes)`.

**Acceptance Criteria:**
- `ThumbnailEncoder.Encode` produces WebP (quality 80) in 8-bit sRGB with alpha kept and no metadata; a Display-P3 source is converted to sRGB.
- Image analysis makes the pHash and the `t256` from one shrink-on-load read (`Image.Thumbnail(path, 256)`), fit in 256×256, no upscaling, EXIF orientation applied, first frame of an animation; videos get their `t256` from the automatic frame.
- Every existing pHash, near-match and low-detail test still passes; golden pHash values that move are re-pinned and the report lists the Hamming distance of each fixture between the old and the new read (expected ≤ 2).
- No `t256` when the analysis does no read (over the pixel limit and not bounded shrink-on-load, over the gate budget, float/signed samples).
- `ThumbnailMaker.MakeAsync` renders an image at any `maxSide` (256 or 768) under the gate and the marker with the same refusal rules as the analysis; an animation's `atMs` selects the frame whose cumulative delay covers it; a video renders the frame at `atMs ?? AutomaticFrameMs`.

**Design:**
- `ThumbSpec.SourceKey(sha, thumbTimeMs) => $"{sha.ToHex()}:{thumbTimeMs ?? -1}:{GeneratorVersion}"`.
- One read, in `MediaAnalyzer.AnalyzeImageAsync` (replacing `PHashReader.Compute(path)` inside the lease and the marker): keep the sample-format check (`Image.NewFromFile(path, access: Sequential)` header → `Format` uchar/ushort), then `using var thumb = Image.Thumbnail(path, ThumbSpec.SmallSide, height: ThumbSpec.SmallSide, size: Enums.Size.Down, noRotate: false, failOn: Enums.FailOn.Error)`; `phash = PHashReader.FromThumbnail(thumb)` (force-resize to 32×32 with `thumb.ThumbnailImage(32, height: 32, size: Enums.Size.Force)` then the existing flatten → grey → 8-bit steps); `t256 = ThumbnailEncoder.Encode(thumb)`. Measure drift before re-pinning: a throwaway test computes old (`PHashReader.Compute(path)`) vs new on `PHashImages` and the format fixtures and prints the distances; paste them in the report; delete the throwaway.
- `ThumbnailEncoder.Encode(Image img)`: `ICC import` when the image has an `icc-profile-data` field (`img.IccTransform("srgb", embedded: true, intent: Perceptual)`), else `img.Colourspace(Srgb)` when the interpretation is not sRGB/B_W; cast ushort to uchar (`Linear([255.0/65535],[0])` + `Cast(Uchar)`); grey → sRGB; `WebpsaveBuffer(q: 80, keep: Enums.ForeignKeep.None)` (check the NetVips 3.2 parameter name: `keep` vs `strip`); returns `new EncodedThumb(bytes, img.Width, img.Height)`.
- `ThumbnailMaker`: images reuse `ImageReadPlan.Plan` (refactor `MediaAnalyzer`'s `readPHash`/`peak` logic into it; no copy); the read is `Image.Thumbnail(path, maxSide, height: maxSide, size: Down, option_string "[page=N]"` for an animation frame — find N from `ImageProbe`'s frame delays: first frame whose cumulative delay end > `atMs`). Video → `video.GrabFramePngAsync(path, atMs ?? AutomaticFrameMs(probe.DurationMs), maxSide)` → `Image.ThumbnailBuffer(png, maxSide)` under the gate/marker → encode. `MediaKind.Vector` and the ffmpeg fallback return null until Tasks 5–6.

- [ ] **Step 1: Write the failing tests** — `ThumbnailEncoderTests`: `Encodes_webp_with_alpha`, `Converts_display_p3_to_srgb` (P3 red → sRGB pixel values differ from the raw values; use `TestImages.DisplayP3ProfileBytes`), `Sixteen_bit_becomes_eight_bit`. `MediaAnalyzerTests`: `Image_analysis_returns_t256_fit_in_256`, `Rotated_jpeg_t256_is_portrait`, `Animation_t256_is_first_frame`, `Small_image_is_not_upscaled`, `No_t256_over_the_pixel_limit`, `Video_analysis_returns_t256` (fake probe). `ThumbnailMakerTests`: `Makes_768_from_a_large_image`, `Animation_atMs_selects_frame` (3-frame GIF with distinct colours and delays 100/200/300 ms: atMs 150 → frame 1), `Video_uses_automatic_frame_when_atMs_is_null` (fake probe records the time), `Refuses_over_the_pixel_limit`, `Holds_the_marker_while_decoding` (recording marker).
- [ ] **Step 2: Run** `dotnet test tests/Curio.Media.Tests --filter "FullyQualifiedName~Thumbnail|FullyQualifiedName~MediaAnalyzer"` → FAIL.
- [ ] **Step 3: Implement**, measure the pHash drift, re-pin moved golden values in `PHashTests`/`MediaAnalyzerTests` with a comment naming this task.
- [ ] **Step 4: Run** Step 2's command → PASS; full suite → PASS (Data near-match tests included).
- [ ] **Step 5: Commit** — `bash scripts/bd-save.sh && git add .beads/ src tests && git commit -m "feat(ts-ahp.21): thumbnail encoder and maker, t256 from the analysis read (ts-ahp.21)"`

---

### Task 4: `thumbs.db`, `ThumbnailService`, cache cap, rebuild (`ts-mkv`)

**Files:**
- Create: `src/Curio.Data/Migrations/Thumbs/0001_thumbs.sql`, `src/Curio.Data/Thumbs/ThumbnailStore.cs`, `ThumbnailService.cs`
- Modify: `src/Curio.Data/Curio.Data.csproj` (embed the thumbs migrations), `src/Curio.Data/Library/LibrarySession.cs` (open `thumbs.db`, `Thumbs` property, dispose order), `src/Curio.Core/Library/LibrarySettings.cs` (`ThumbCacheCapBytes`), `src/Curio.Data/Library/SettingsRepository.cs` (load/save/normalize it), `src/Curio.Data/Import/ImportPipeline.cs` (write `t256` after commit + rename; adopt path), `src/Curio.Data/Maintenance/TrashService.cs` (purge deletes rows)
- Test: `tests/Curio.Data.Tests/ThumbnailStoreTests.cs`, `ThumbnailServiceTests.cs`, `LibrarySessionTests.cs`, `ImportPipelineTests.cs`, `TrashServiceTests.cs`, `RepositoriesTests.cs` (settings)

**Interfaces:**
- Consumes: Task 3 `ThumbKind`, `EncodedThumb`, `ThumbSpec`, `IThumbnailMaker`; M1a `SqliteDatabase`, `Migrator.Migrate(conn, asm, prefix, hook)`, `LibraryLayout.StoredPath/TrashPath`, `FilesRepository.GetById`, `JobHandler`, `JobJson`.
- Produces: `ThumbRow`, `ThumbCacheSize`, `ThumbnailStore` (members per the shared interfaces), `LibrarySession.Thumbs`, `ThumbnailService(LibrarySession session, IThumbnailMaker maker)` with `GetAsync`, `RenderStagedAsync`, `InvalidateAsync`, `RebuildJobType = "thumbs_rebuild"`, `AsRebuildHandler()`; `ThumbRebuildPayload(long AfterId)` in `JobJson`; `LibrarySettings.ThumbCacheCapBytes`.

**Acceptance Criteria:**
- `thumbs.db` is created and migrated with the library (`thumbs` table as spec §4, STRICT, plus `ix_thumbs_lru(kind, last_access)`); a `thumbs.db` that fails to open or migrate is deleted with its WAL/SHM and recreated, and opening the library still succeeds.
- `GetAsync` returns the stored thumbnail when its source key matches, else renders it from the stored (or trashed) file, stores it and returns it; concurrent requests for one (file, kind) render once; a file whose bytes are gone, or whose `decode_state` is not `ok`, returns null without rendering.
- A changed `thumb_time_ms` (`InvalidateAsync` or a new key) makes `t256`/`t768` stale; the loop's key ignores `thumb_time_ms`.
- After a `t768`/`loop` put, rows are evicted oldest `last_access` first until `t768`+`loop` bytes fit `ThumbCacheCapBytes`; `t256` is never evicted. Access times are written in batches (no more than one write per 5 s per store, and on dispose).
- An `Imported` file has its `t256` in `thumbs.db` right after the import (when the analysis made one); a purge deletes the purged files' rows.
- The `thumbs_rebuild` job clears `thumbs.db`, regenerates `t256` for every live and trashed file in id order with progress, and resumes after a restart from the last id it finished.
- `ThumbCacheCapBytes` loads, saves and falls back to 2 GB outside 256 MB … 64 GB.

**Design:**
- Migration resource prefix `Curio.Data.Migrations.Thumbs.`; `LibrarySession.OpenCoreAsync` opens `new SqliteDatabase(layout.ThumbsDb)` after `library.db`'s migrations and runs its migrations; on `SqliteException`/`DatabaseTooNewException` → dispose, delete `thumbs.db`, `-wal`, `-shm`, retry once (trace). Thumbs DB is never backed up. `DisposeAsync`: `await Thumbs.DisposeAsync()` (flush touches) before `Db`.
- `ThumbnailStore`: `Get` via a reader (`SELECT data,width,height,source_key FROM thumbs WHERE file_id=$f AND kind=$k`); writes through the thumbs DB's writer queue; `Touch` adds to a `ConcurrentDictionary<(long,ThumbKind), long>`, a `Timer` flushes every 5 s in one transaction; cached total kept in a field (`SUM(length(data)) WHERE kind IN ('t768','loop')` at open, adjusted on put/delete/evict); `Size()` adds the file sizes of `thumbs.db`(+`-wal`).
- `ThumbnailService.GetAsync`: read `FileRow` (+ `thumb_time_ms` and `decode_state`: add `FilesRepository.GetThumbSource(c, tx, id)` returning `(Hash256 Sha, string Ext, string Status, string DecodeState, long? ThumbTimeMs, string Mime)`); key = `ThumbSpec.SourceKey(sha, kind == Loop ? null : thumbTimeMs)`; row matches → `Touch`, return; else path = status `trashed` ? `TrashPath` : `StoredPath`; missing → null; `FileType` from mime/ext (sniff kind from mime prefix: `image/svg+xml` → Vector, `video/` → Video, else Image); render through a `ConcurrentDictionary<(long,ThumbKind), Lazy<Task<EncodedThumb?>>>` (removed when done); `T256` → `SmallSide`, `T768` → `LargeSide`, `Loop` → Task 22's maker (until then null).
- Pipeline: after the `Imported` rename and in the adopt path, `if (analysis.Thumb is { } t) await _s.Thumbs.PutAsync(id, ThumbKind.T256, t, ThumbSpec.SourceKey(sha, null))` inside a try/catch that traces (best effort; never changes the outcome).
- Rebuild job: payload `{"AfterId":n}`; loop `SELECT id FROM files WHERE id > $after ORDER BY id LIMIT 200`, `GetAsync(id, T256)` each (after `ClearAsync` on the first run only, `AfterId == 0`), update the payload via a progress-reporting store write every slice (add `IJobStore.UpdatePayloadAsync(long id, string payload)` if missing, or keep the last id in a `settings` key `thumbs_rebuild_after` — choose the settings key: no `IJobStore` change), report progress `done / total`.

- [ ] **Step 1: Write the failing tests** — `ThumbnailStoreTests`: `Creates_schema`, `Put_get_round_trip`, `Touch_is_batched` (count writes via a counting hook or `total_changes()`), `Evicts_oldest_t768_and_loop_never_t256`, `Size_reports_kinds_and_file`, `Clear_empties`. `LibrarySessionTests`: `Corrupt_thumbs_db_is_recreated` (write garbage to `thumbs.db` before open). `ThumbnailServiceTests` (real `ThumbnailMaker` on generated images, plus a counting fake maker): `Returns_stored_when_key_matches`, `Regenerates_when_missing_or_stale`, `Concurrent_requests_render_once`, `Trashed_file_renders_from_trash`, `Missing_file_returns_null`, `Unsupported_file_returns_null`, `Invalidate_changes_key_for_t256_and_t768_not_loop`, `Rebuild_regenerates_and_resumes`. `ImportPipelineTests`: `Import_writes_t256`. `TrashServiceTests`: `Purge_deletes_thumbnails`. Settings: `Thumb_cache_cap_defaults_and_bounds`.
- [ ] **Step 2: Run** `dotnet test tests/Curio.Data.Tests --filter "FullyQualifiedName~Thumb|FullyQualifiedName~Corrupt_thumbs|FullyQualifiedName~Import_writes_t256|FullyQualifiedName~Purge_deletes_thumbnails"` → FAIL.
- [ ] **Step 3: Implement** the migration, store, session wiring, settings, service, rebuild job, pipeline and purge hooks.
- [ ] **Step 4: Run** Step 2's command → PASS; full suite → PASS.
- [ ] **Step 5: Commit** — `bash scripts/bd-save.sh && git add .beads/ src tests && git commit -m "feat(ts-mkv): thumbs.db, ThumbnailService, cache cap and rebuild (ts-mkv)"`

---

### Task 5: Image decode fallback via ffmpeg (`ts-ahp.2`)

**Files:**
- Create: `src/Curio.Media/Imaging/FfmpegImageDecoder.cs`
- Modify: `src/Curio.Media/Imaging/MediaAnalyzer.cs` (fallback), `ThumbnailMaker.cs` (fallback), `src/Curio.Core/Import/DecoderIds.cs` (ffmpeg decoders), `src/Curio.Data/Maintenance/PixelHashRecompute.cs` (ffmpeg version), `docs/media-formats.md`
- Test: `tests/Curio.Media.Tests/FfmpegImageDecoderTests.cs`, `FfmpegFallbackIntegrationTests.cs`, `tests/Curio.Core.Tests/DecoderIdsTests.cs`, `tests/Curio.Data.Tests/PixelHashRecomputeTests.cs`, `ImportPipelineTests.cs`

**Interfaces:**
- Consumes: Tasks 1–3 (`FfmpegTools`, `IProcessRunner`, `ThumbnailEncoder`, `PHashReader.FromThumbnail`), M1a `PixelHasher` (the pixel-hash builder: read it), `ImageProbe`, `SrgbProfile`, `PixelHashRecompute.RunAsync`.
- Produces: `FfmpegImageDecoder(FfmpegTools tools, IProcessRunner runner)`, `DecodedFrame(int Width, int Height, byte[] Rgba, bool OpaqueAlpha, string DecoderId, bool ProfileKnown, byte[]? IccProfile)` (one extra member beyond the contract: the profile bytes when known), `FfmpegImageDecoder.FallbackExts` = `{ "bmp", "jxl", "heic", "avif" }`; `PixelHashRecompute.RunAsync(DecoderVersions current, CancellationToken ct)` with `sealed record DecoderVersions(string Libvips, string? Ffmpeg)`.

**Acceptance Criteria:**
- A sniffed image whose libvips header probe fails (or whose loader is not built in) and whose ext is in `FallbackExts` is decoded with ffmpeg: one RGBA frame, orientation applied, after an ffprobe header check; over the pixel limit it is not decoded (no hashes), and the decode takes the gate for at least `w × h × 4` bytes plus libvips' share.
- Its pixel hash uses decoder id `ffmpeg/<version>/<codec_name>`, alpha dropped when fully opaque, and the ICC profile libvips read from the header when it could (HEIC), none for BMP; when ffprobe reports an ICC profile that cannot be read, there is **no pixel hash** (`ProfileKnown = false`); multi-frame files get frame 0 for pHash/`t256` and no pixel hash.
- `sample.bmp` and `sample.jxl` import with pixel hash, pHash and `t256`; `sample.heic` too with ffmpeg ≥ 7.1 (skipped with a message below that; never skipped in CI).
- `DecoderIds.IsLossyLoader` treats `hevc`, `libjxl`, `jpegxl`, `av1`, `libdav1d` as lossy and `bmp` as lossless; a change of the ffmpeg version recomputes `ffmpeg/…` pixel hashes of lossy decoders, as M1a does for libvips.
- `ThumbnailMaker` renders these files through the same fallback; `docs/media-formats.md` gains a "fallback" column.

**As built (final review):** The claimed size is read from the file's own header first (`Imaging/FallbackHeader.cs`: BMP, JPEG XL, the first `meta` box of HEIF/AVIF); over the pixel limit or decode budget no child process runs. ffprobe and ffmpeg get `-threads 2 -max_pixels`, the decode's gate lease counts ffmpeg's own memory, and timeouts grow with the size. The RGB conversion is named in the filter graph, so it is the same on every CPU. The video probe decodes no frame (`-skip_frame all`, cap 2^27 pixels): a video over the frame-grab cap is stored without a thumbnail.

**Design:**
- Header: ffprobe `["-v","error","-hide_banner","-protocol_whitelist","file,pipe","-of","json","-show_streams","-show_frames","-read_intervals","%+#1","file:"+path]` → width/height (after rotation), `codec_name`, frame count (`nb_frames` or >1 frames reported), side data of type `ICC profile` (present → profile unknown unless libvips' header gives the bytes). Decode: `["-v","error","-nostdin","-hide_banner","-protocol_whitelist","file,pipe","-i","file:"+path,"-map","0:v:0","-frames:v","1","-f","rawvideo","-pix_fmt","rgba","-"]`, stdout cap `w*h*4 + 1`, timeout 20 s; exact length check (`w*h*4`), else Unsupported.
- `OpaqueAlpha` = every 4th byte is 255 (vectorized scan). Pixel hash: feed `PixelHasher` (read its builder API) with 8-bit, 3 colour bands (drop alpha when opaque) or RGB+alpha, ICC = `IccProfile` (standard sRGB → zeros, as `SrgbProfile` decides).
- `MediaAnalyzer`: when `ImageProbe.Read` throws or the loader does not match and `fallback is not null && FallbackExts.Contains(sniffedExt)` → `fallback.DecodeAsync` under the gate (estimate `w*h*4*2 + w*4*1280`) and the marker → `Image.NewFromMemory(rgba, w, h, 4, Uchar)` → `ThumbnailImage(256)` → pHash + `t256`. For HEIC, libvips' header read (it works without HEVC) supplies the ICC bytes: `ImageProbe` already reads them? (check; else read `icc-profile-data` from `Image.NewFromFile(path)` header only).
- `PixelHashRecompute`: today it compares `libvips/<version>`; extend to compare the engine of each stored decoder id with `DecoderVersions` (`libvips` → `Libvips`, `ffmpeg` → `Ffmpeg`; null ffmpeg = skip those rows). Callers (tests; Task 11b's maintenance) pass both.

- [ ] **Step 1: Write the failing tests** — `FfmpegImageDecoderTests` (fake runner): `Args_are_safe`, `Parses_rawvideo_frame`, `Refuses_over_pixel_limit_without_decoding`, `Unknown_icc_means_profile_unknown`, `Wrong_length_output_is_unsupported`, `Multi_frame_has_no_pixel_hash`. `DecoderIdsTests`: lossy/lossless for ffmpeg names. `FfmpegFallbackIntegrationTests` (`TestFfmpeg.Require()`): `Bmp_imports_with_hashes_and_t256`, `Jxl_imports_with_hashes_and_t256`, `Heic_imports_with_hashes_and_t256` (skips with a message when `!TestFfmpeg.VersionAtLeast(7,1)` and `CI` is not `true`). `PixelHashRecomputeTests`: `Ffmpeg_version_change_recomputes_ffmpeg_hashes`.
- [ ] **Step 2: Run** `dotnet test tests/Curio.Media.Tests --filter "FullyQualifiedName~Ffmpeg"` and the Core/Data filters → FAIL.
- [ ] **Step 3: Implement**; update `docs/media-formats.md`.
- [ ] **Step 4: Run** → PASS; full suite → PASS. Push the branch (checkpoint): CI's pinned ffmpeg runs the HEIC test on both OSes.
- [ ] **Step 5: Commit** — `bash scripts/bd-save.sh && git add .beads/ src tests && git commit -m "feat(ts-ahp.2): decode BMP, JPEG XL and HEIC through ffmpeg (ts-ahp.2)"`

---

### Task 6: SVG rendered from memory (`ts-ahp.3`)

**Files:**
- Create: `src/Curio.Media/Imaging/SvgRenderer.cs`
- Modify: `src/Curio.Media/Imaging/VipsSetup.cs` (allow the SVG buffer/source loaders), `MediaAnalyzer.cs` (`AnalyzeVectorAsync`), `ThumbnailMaker.cs` (vector), `src/Curio.Core/Import/IMediaAnalyzer.cs`, `src/Curio.Data/Import/ImportPipeline.cs` (dispatch `MediaKind.Vector`)
- Test: `tests/Curio.Media.Tests/SvgRendererTests.cs`, `LoaderAllowlistTests.cs`, `MediaAnalyzerTests.cs`, `tests/Curio.Data.Tests/ImportPipelineTests.cs`

**Interfaces:**
- Consumes: Task 3 `ThumbnailEncoder`, `PHashReader.FromThumbnail`; M1a `VipsSetup`, `DecodeMemoryGate`, `IDecodeMarker`, `FileTypeSniffer` (SVG → `MediaKind.Vector`).
- Produces: `SvgRenderer.Render(byte[] svg, int longestSide, TimeSpan timeout) : Image?`, `SvgRenderer.MaxBytes = 64 MiB`, `SvgRenderer.Timeout = 10 s`; `IMediaAnalyzer.AnalyzeVectorAsync`.

**Acceptance Criteria:**
- `VipsSetup` unblocks only libvips' SVG buffer and source loaders; loading an SVG from a file path is still refused (the user approved this on 2026-12-13 knowing libvips rates the reader untrusted).
- An SVG renders from memory at longest side 1,024 px, transparency flattened onto white, under the decode gate and the quarantine marker, and feeds the pHash (low-detail rule applies) and `t256`; `pixel_hash` stays null.
- An SVG whose `<image href>` names a PNG beside it, or an absolute `file:///` path, renders without that image.
- A render that exceeds 10 s is stopped and the file is `unsupported`; a file over 64 MiB is `unsupported` without rendering; a 100k-element SVG never takes more than the gate allows.
- `ThumbnailMaker` renders `t768` for SVGs the same way.

**As built (final review):** `Imaging/SvgReferences.cs`, part of the pre-scan: `data:` URLs may hold only PNG, JPEG, GIF, WebP (their pixels counted against the limit and the gate) or a font in CSS; XInclude is refused.

**Design:**
- Loader class names in NetVips.Native 8.18.8: confirm with `NetVips.NetVips.TypeFind("VipsOperation", "svgload_buffer")` / `Type.Name` in a throwaway test (expected `VipsForeignLoadSvgBuffer`, `VipsForeignLoadSvgSource`, `VipsForeignLoadSvgFile`); add the two to `AllowedLoaders` with a comment citing the user decision; keep `BlockUntrusted` and the parent block. Test that `Image.NewFromFile("x.svg")` throws and `Image.SvgloadBuffer(bytes)` works.
- `Render`: `using var probe = Image.SvgloadBuffer(svg)` (header only) → intrinsic size (0 → treat as 1024); `scale = 1024.0 / max(w, h)`; `var img = Image.SvgloadBuffer(svg, scale: scale, unlimited: false)`; evaluation watchdog: `img.SetProgress(true)` and an `EvalEventHandler`/`OnProgress` that calls `img.SetKill(true)` when `Stopwatch.Elapsed > timeout` (verify these members in NetVips 3.2's XML docs; if they are missing, run the render on a worker and abandon it after the timeout, noting the residual risk in the report); `img.Flatten(background: [255,255,255])`; any `VipsException` → null.
- `AnalyzeVectorAsync`: size check, read bytes (`File.ReadAllBytes` after the size check), gate estimate `1024*1024*4*4 + 64 MiB`, marker key = path, render → `thumb = rendered.ThumbnailImage(256)` → pHash + `t256`; returns `ImageAnalysis(w, h, 1, null, null, phash, lowDetail, Ok, Thumb: t256)` where `w`/`h` are the SVG's intrinsic size when it has one (else null), not the render size.

- [ ] **Step 1: Write the failing tests** — `LoaderAllowlistTests`: `Svg_file_loader_stays_blocked`, `Svg_buffer_loader_is_allowed`. `SvgRendererTests`: `Renders_longest_side_1024_on_white`, `External_image_is_not_loaded` (compare renders with and without `beside.png` present; also check the PNG's red is absent), `Absolute_file_uri_is_not_loaded`, `Slow_render_is_killed` (a 100k-element SVG with heavy filters and a 50 ms timeout → null in < 5 s), `Over_size_cap_is_unsupported`. `MediaAnalyzerTests`: `Vector_analysis_has_phash_and_t256_without_pixel_hash`, `Vector_holds_marker_and_gate`. `ImportPipelineTests`: `Svg_imports_with_phash_and_t256`.
- [ ] **Step 2: Run** `dotnet test tests/Curio.Media.Tests --filter "FullyQualifiedName~Svg"` → FAIL.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run** → PASS; full suite → PASS.
- [ ] **Step 5: Commit** — `bash scripts/bd-save.sh && git add .beads/ src tests && git commit -m "feat(ts-ahp.3): render SVG from memory for pHash and thumbnails (ts-ahp.3)"`

---

### Task 6b: Re-analyse `unsupported` files when the analyzer can read more (`ts-ahp.28`)

Added 2026-12-14 from Task 2's review: files stored `decode_state = unsupported` because the analyzer could not read them at the time (M1a stored BMP, JPEG XL, HEIC and SVG that way, spec §7.5 "Until M1b…"; a video imported while the bundled ffmpeg was missing or changed is stored that way too) must get their analysis once the analyzer can read them, or they never get thumbnails, a pHash or a duration.

**Files:**
- Create: `src/Curio.Data/Maintenance/Reanalysis.cs`
- Modify: `src/Curio.Media/Imaging/MediaAnalyzer.cs` (`string Capability { get; }`), `src/Curio.Core/Import/IMediaAnalyzer.cs` (the property), `src/Curio.Data/Repositories/FilesRepository.cs` (an update of the analysis columns for one row, if none exists)
- Test: `tests/Curio.Data.Tests/ReanalysisTests.cs`, `tests/Curio.Media.Tests/MediaAnalyzerTests.cs` (capability)

**Interfaces:**
- Consumes: Tasks 2, 3, 5, 6 (`MediaAnalyzer` with video probe, fallback decoder and SVG; `ImageAnalysis.Thumb`); Task 4 `LibrarySession.Thumbs.PutAsync`, `ThumbSpec.SourceKey`; M1a `KnownHashesRepository.UpsertUnlessHeld`, `Upsert`, `NearMatchIndex` (invalidate or add the new pHash), `LibraryLayout.StoredPath`, `TrashPlacement` paths, `SettingsRepository`, `MaintenanceGate` (shared mode, as trash does).
- Produces: `string IMediaAnalyzer.Capability` = `"<ThumbSpec.GeneratorVersion>|libvips/<version>|ffmpeg/<version or none>|svg/<on|off>"`; `sealed class Reanalysis(LibrarySession session, IMediaAnalyzer analyzer, NearMatchIndex nearMatch)` with `Task<int> RunAsync(Func<CancellationToken, Task> betweenFiles, CancellationToken ct)` (returns the number of files that became readable); settings key `Reanalysis.CapabilityKey = "analysis_capability"`. The `svg/` part also names the SVG pre-scan rules version (a constant on `SvgPreScan`, bumped whenever a refusal rule or cap changes), so files the scan refused are retried when the rules change. As built (Task 6b): `Capability` = `<GeneratorVersion>|libvips/<v>|ffmpeg/<FfmpegTools.DecoderVersion or none>|video/<on|off>|fallback/<on|off>|svg/<on|off>/<SvgPreScan.RulesVersion>`, computed lazily; the ffmpeg build comes from the tools the given `VideoProbe` / `FfmpegImageDecoder` run (no extra constructor parameter). `reanalysis_due` counts as due whatever its value (a pass rewrites it to `pass` and deletes only that); the Busy bit travels on `NewFile.FromAnalysis(...)` (the one way to build a `NewFile` from an analysis) and `CommitNew` writes the flag in the row's own transaction (import, adoption, and Import anyway for held unsupported SVGs). The stored mime-to-type mapping is `FileType.FromStored` (Core). Task 11b's `MaintenanceRunner` runs it after the pixel-hash recompute (a writing step).

**Acceptance Criteria:**
- When the stored capability differs from `analyzer.Capability` (or is absent), or setting `reanalysis_due` is 1 (set by Task 6 when no SVG render slot was free), `RunAsync` analyses every `unsupported` file (never `quarantined` ones) in id order, from its stored or `.trash` path, through the same analyzer calls the import uses (so the gate, the marker and the pixel limit apply).
- A file that now reads gets its columns (`width`, `height`, `duration_ms`, `frame_count`, `has_audio`, `phash`, `pixel_hash`, `pixel_hash_decoder`), `decode_state = 'ok'`, its pixel-hash row (`UpsertUnlessHeld`: an existing holder keeps it; identical pixels are not merged after the fact) and the pHash on its SHA-256 row, its `t256` in `thumbs.db`, and its pHash in the near-match index; it is never held in Import review. A file that still does not read stays `unsupported` with nothing changed. A file whose stored copy is missing is skipped (the library check reports it).
- A crash or a decoder crash during re-analysis is handled like any decode (quarantine marker → the next start quarantines that file and the pass moves on).
- The capability is stored, and `reanalysis_due` cleared, only after a full pass; a cancelled pass is redone next time; a pass with the same capability does nothing.
- `betweenFiles` is awaited between files (the maintenance runner yields to imports and searches there).

**Design:**
- Query: `SELECT id, sha256, ext, mime, status FROM files WHERE decode_state = 'unsupported' AND id > $last ORDER BY id LIMIT 100`, paging by id. Map the file's `FileType` from `mime`/`ext` (the same mapping the sniffer uses; read `FileTypeSniffer`), choose `AnalyzeImageAsync`/`AnalyzeVideoAsync`/`AnalyzeVectorAsync` by kind, with the library's `AnalysisLimits`.
- Write each file's result in one writer transaction (columns + known_hashes) then `Thumbs.PutAsync`; check the row is still `unsupported` inside the transaction (a concurrent trash/purge wins).
- `Capability`: `MediaAnalyzer` builds it from `ThumbSpec.GeneratorVersion`, `NetVips.Version` (as PixelHashRecompute does), the ffmpeg version of a Ready `FfmpegTools` (else `none`), and whether SVG rendering is enabled.

- [ ] **Step 1: Write the failing tests** — `ReanalysisTests` (temp library; insert `unsupported` rows for a stored PNG, a stored BMP, a trashed PNG, a quarantined PNG, a missing file and a garbage file; a fake or real analyzer whose capability you set): `Analyses_unsupported_files_when_capability_changes`, `Same_capability_does_nothing`, `Still_unreadable_stays_unsupported`, `Quarantined_files_are_skipped`, `Missing_file_is_skipped`, `Writes_pixel_row_unless_held_and_phash`, `Writes_t256`, `Adds_phash_to_near_match_index`, `Never_holds_in_import_review`, `Cancelled_pass_is_redone`, `Concurrent_trash_wins`, `Awaits_between_files`. `MediaAnalyzerTests`: `Capability_names_engines_and_versions` (with and without ffmpeg).
- [ ] **Step 2: Run** `dotnet test --filter "FullyQualifiedName~Reanalysis|FullyQualifiedName~MediaAnalyzerTests"` → FAIL.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run** Step 2's command → PASS; full suite without Performance → PASS.
- [ ] **Step 5: Commit** — `git add src tests && git commit -m "feat(ts-ahp.28): re-analyse unsupported files when the analyzer can read more (ts-ahp.28)"`

---

### Task 7a: Structured import job results, batch reports and exact reasons for kept originals (`ts-ahp.9`)

Task 7 is split along its two beads: 7a (`ts-ahp.9`, outcomes, reports, Recycle Bin reasons, batch ids) and 7b (`ts-ahp.7`, the scheduler's `store_error` pause). They touch different files and are reviewed separately.

**Files:**
- Create: `src/Curio.Core/Import/ImportReasons.cs`
- Create: `src/Curio.Core/Import/ImportReport.cs`
- Create: `src/Curio.Core/Jobs/ImportJobResult.cs`
- Modify: `src/Curio.Core/Jobs/JobJson.cs` (`ImportJobResult` joins the context)
- Modify: `src/Curio.Core/Import/ImportOutcome.cs` (`OriginalAction` values, `StoredMovePendingPrefix` from `ImportReasons`)
- Modify: `src/Curio.Core/Files/IRecycleBin.cs` (`RecycleResult` values, `RecycleVolumeState`, `ProbeVolume`)
- Modify: `src/Curio.Core/Jobs/IJobStore.cs` (`DeleteBatchAsync` deletes every finished job of the batch)
- Modify: `src/Curio.Media/Platform/RecycleBin.Settings.cs`, `src/Curio.Media/Platform/RecycleBin.Windows.cs`, `src/Curio.Media/Platform/RecycleBin.Unsupported.cs`
- Modify: `src/Curio.Data/Import/ImportPipeline.cs` (job result JSON, failure reasons, `OriginalFor`)
- Modify: `src/Curio.Data/Repositories/JobStore.cs` (batch ids, batch listing, dismissal)
- Test: `tests/Curio.Core.Tests/ImportReasonsTests.cs` (new), `tests/Curio.Core.Tests/ImportJobResultTests.cs` (new), `tests/Curio.Core.Tests/ImportReportTests.cs` (new), `tests/Curio.Core.Tests/JobSchedulerTests.cs` (`MemoryJobStore.DeleteBatchAsync`), `tests/Curio.Media.Tests/RecycleBinTests.cs`, `tests/Curio.Media.Tests/RecycleBinSettingsTests.cs`, `tests/Curio.Data.Tests/PipelineFixture.cs` (`FakeRecycleBin`), `tests/Curio.Data.Tests/ImportPipelineTests.cs`, `tests/Curio.Data.Tests/JobStoreTests.cs`

**Interfaces:**
- Consumes (real M1a code): `ImportOutcome(Kind, FileId, Reason, Original)` and `ImportOutcome.StoredMovePendingPrefix`; `ImportPipeline.AsJobHandler()`, `ImportPipeline.ImportAsync`, `RecycleOriginal` (step 10) and its reason constants (`InTrash`, `AlreadyHeld`, private `PreviouslyDeleted`); `SourceChangedException` (`Curio.Core.Import`); `JobJson` (source-generated, default options: PascalCase names, nulls written); `JobRecord`, `JobState`, `IJobStore`; `JobStore(SqliteDatabase db, IClock clock)` and `db.Writer.RunAsync`, `db.OpenReader()`, `SqlHelpers.Cmd/P/GetStringOrNull/GetInt64OrNull`; `settings(key TEXT PRIMARY KEY, value TEXT NOT NULL)`; `WindowsRecycleBin` (`FullPathIfVolumeAnswers`, `SettingsVerdict`, `ReadSettings`, `ReadPolicies`, `VolumeMountPoint`, `Outcome`), `RecycleBinSettings.Judge`, `RecycleBinSettingsVerdict`; test helpers `PipelineFixture` (`Bin`, `Src`, `Import`, `Count`), `FakeRecycleBin`, `TempDir`, `FakeClock`, `LibrarySession.CreateAsync`, `TrashService(session, nearMatch).TrashAsync(id)`, `CapturingTraceListener` (Data.Tests).
- Produces:
  - `public static class ImportReasons` (Core, `Curio.Core.Import`): `const string DetailSeparator = ": "`; reason codes `NearMatch = "near_match"`, `PreviouslyDeleted = "previously_deleted"`, `InTrash = "in_trash"`, `AlreadyHeld = "already_held"`, `Ignored = "ignored"`, `OriginalRemoved = "original_removed"`, `Cancelled = "cancelled"`, `SourceMissing = "source_missing"`, `SourceChanged = "source_changed"`, `AccessDenied = "access_denied"`, `IoError = "io_error"`, `CommitConflict = "commit_conflict"`, `StoredMovePending = "stored_move_pending"`, `Error = "error"`, `NoOutcome = "no_outcome"`; `static IReadOnlyList<string> All`; `static string WithDetail(string code, string? detail)`; `static string? Code(string? reason)`; `static string? Detail(string? reason)`; `static string ForFailure(Exception e, string sourcePath, Func<bool>? sourceGone = null)` (as built).
  - `public sealed record ImportJobResult(string Kind, string? Reason, long? FileId, string Original)` (`Curio.Core.Jobs`) with `static ImportJobResult From(ImportOutcome outcome)`, `string ToJson()`, `static ImportJobResult Parse(string? outcome)`, `static ImportJobResult? FromJob(JobRecord job)`; `JobJson.Default.ImportJobResult`.
  - `public sealed record ImportReport(int Total, IReadOnlyDictionary<ImportOutcomeKind, int> ByKind, IReadOnlyDictionary<OriginalAction, int> Originals, IReadOnlyList<ImportReportLine> Problems, IReadOnlyList<long> InTrashFileIds)` with `static ImportReport Build(IEnumerable<(string SourcePath, ImportJobResult Result)> results)` and `static ImportReport FromJobs(IEnumerable<JobRecord> jobs)`; `public sealed record ImportReportLine(string SourcePath, string Kind, string? Reason, string Original)` (`Curio.Core.Import`).
  - `OriginalAction` gains `KeptRecycleBinOff`, `KeptTooBigForRecycleBin`, `KeptRecycleSizeUnknown`, `KeptRecycleFailed` (after `KeptNoRecycleBin`, which now means only "this drive has no Recycle Bin"); `ImportOutcome.StoredMovePendingPrefix` stays `"stored_move_pending: "`.
  - `RecycleResult` gains `RecycleBinOff`, `TooBigForRecycleBin`, `SizeUnknown` (appended); `public enum RecycleVolumeState { Available, NoRecycleBin, TurnedOff, Unknown }`; `IRecycleBin.CanRecycleVolume(string)` is replaced by `RecycleVolumeState ProbeVolume(string path)`.
  - `internal static OriginalAction ImportPipeline.OriginalFor(RecycleResult result)`.
  - `JobStore`: `internal const string LastBatchIdKey = "jobs_last_batch_id"`; `Task<long> NextBatchIdAsync()`; `Task<IReadOnlyList<JobRecord>> ListBatchAsync(long batchId)`; `Task<IReadOnlyList<long>> ListOpenBatchIdsAsync()`; `DeleteBatchAsync(batchId)` now deletes the batch's Done, Failed and Cancelled jobs (spec §4: "failed ones stay until then").
  - Media (internal): `RecycleBinSettings.JudgeVolume(object? nukeOnDelete, RecycleBinPolicies policies = default, bool settingsUnreadable = false) : RecycleVolumeState`, `RecycleBinSettings.KeptFor(RecycleBinSettingsVerdict verdict) : RecycleResult?`, `RecycleBinSettings.RefusedResult(RecycleVolumeState now) : RecycleResult`; `WindowsRecycleBin.ProbeVolume(string path)`.

**Acceptance Criteria:**
- An import job's `jobs.outcome` is the JSON of `ImportJobResult` (`{"Kind":…,"Reason":…,"FileId":…,"Original":…}`), and `StateChanged` reports the same text for the Done job.
- `ImportJobResult.Parse` reads that JSON, reads an M1a outcome (a plain `ImportOutcomeKind` name) as that kind with no reason, and reads anything else (null, blank, unknown kind, bad JSON) as Failed with reason `no_outcome`; an unknown original action reads as `None`.
- An `in_trash` hold's result carries the trashed file's id in `FileId` and `KeptLibraryCopyInTrash` as its original action.
- A resumed job whose original is gone ends Skipped with reason `original_removed`.
- A failed import's reason is a stable code: `source_missing`, `source_changed`, `access_denied: <message>`, `io_error: <message>`, `commit_conflict: <message>`, `stored_move_pending: <message>` or `error: <message>`; the trace line names the source path and the reason, also for a commit conflict that no stored row resolves.
- Every `RecycleResult` maps to its own `OriginalAction` (`NoRecycleBin` → `KeptNoRecycleBin`, `RecycleBinOff` → `KeptRecycleBinOff`, `TooBigForRecycleBin` → `KeptTooBigForRecycleBin`, `SizeUnknown` → `KeptRecycleSizeUnknown`, `Failed` and a throwing bin → `KeptRecycleFailed`); `DeletedPermanently` is never reported as kept.
- On Windows a bin turned off answers `RecycleBinOff` and `ProbeVolume` = `TurnedOff`; a file larger than the bin answers `TooBigForRecycleBin` with `ProbeVolume` = `Available`; a UNC path answers `NoRecycleBin` with `ProbeVolume` = `NoRecycleBin`; a delete the progress sink cancels answers `RecycleBinOff` when the volume's settings now say the bin is off, else `NoRecycleBin`. Elsewhere `ProbeVolume` is `NoRecycleBin`.
- `ImportReport.Build` counts every kind and every original action other than `None`, lists every Failed, Skipped and HeldForReview item and every item whose original was not recycled (input order), and lists the file ids of `in_trash` holds once each.
- `NextBatchIdAsync` returns increasing ids that are never reused, also across concurrent calls, after reopening the library and after every job was deleted, and starts above any `batch_id` already in `jobs`.
- `ListBatchAsync` returns a batch's jobs by id; `ListOpenBatchIdsAsync` returns the ids of batches that still have jobs, ascending; after `DeleteBatchAsync` only the batch's queued and running jobs remain.

**Design:**
- `ImportReasons.ForFailure(e, sourcePath, sourceGone)`: `FileNotFoundException` → `source_missing`; `DirectoryNotFoundException` → `source_missing` only when `sourceGone()` says the source is gone at that moment (the pipeline passes `() => !Files.Exists(req.SourcePath)`), else `io_error: <message>` (a missing folder after step 0 is usually the library side: `.staging` removed, files root unplugged); `SourceChangedException` → `source_changed`; `UnauthorizedAccessException` → `access_denied: <message>`; other `IOException` → `io_error: <message>`; anything else → `error: <message>`. `WithDetail(code, detail)` joins with `": "`; `Code`/`Detail` split at the first `": "`. The pipeline's existing internal constants (`InTrash`, `AlreadyHeld`, …) become aliases of `ImportReasons` members so every reason code lives in one place (`ImportReasons.All` is what Task 14's text test enumerates).
- `ImportJobResult.From(outcome)` = `new(outcome.Kind.ToString(), outcome.Reason, outcome.FileId, outcome.Original.ToString())`; `ToJson()` uses `JobJson.Default.ImportJobResult`; `Parse` per the acceptance criteria (try JSON when the text starts with `{`, else `Enum.TryParse<ImportOutcomeKind>(ignoreCase: false)`); `FromJob(job)` = `job.State` Done → `Parse(job.Outcome)`, Failed → `new("Failed", WithDetail(Error, job.LastError), null, "None")`, Cancelled → `new("Skipped", Cancelled, null, "None")`, else null.
- `AsJobHandler` returns `ImportJobResult.From(o).ToJson()`; the `original_removed` early exit returns `new ImportJobResult("Skipped", ImportReasons.OriginalRemoved, null, "None").ToJson()`. The catch-all in `ImportAsync` sets `Reason: ImportReasons.ForFailure(e, req.SourcePath, sourceGone)` and traces `"Import of '{path}' failed ({reason}): {e}"`; the unique-index conflict that no row resolves returns `Failed` with `WithDetail(CommitConflict, e.Message)` and traces it.
- `RecycleOriginal`: `r` → `OriginalFor(r)`: `Recycled` → `Recycled`, `DeletedPermanently` → `DeletedPermanently` (traced as error, as now), `NoRecycleBin` → `KeptNoRecycleBin`, `RecycleBinOff` → `KeptRecycleBinOff`, `TooBigForRecycleBin` → `KeptTooBigForRecycleBin`, `SizeUnknown` → `KeptRecycleSizeUnknown`, `Failed` → `KeptRecycleFailed`; a throwing bin → `KeptRecycleFailed`.
- Windows bin: today every pre-check refusal answers `NoRecycleBin`. Split by cause: `SettingsVerdict` returns the verdict kind (off by policy/NukeOnDelete → `RecycleBinOff`; too big → `TooBigForRecycleBin`; size unknown → `SizeUnknown`) through `RecycleBinSettings.KeptFor(verdict)`; `SHQueryRecycleBinW` failing / no mount point / UNC → `NoRecycleBin`; the sink-cancelled delete → `RefusedResult(ProbeVolume(path))` (`TurnedOff` → `RecycleBinOff`, else `NoRecycleBin`). `ProbeVolume`: no answer from `SHQueryRecycleBinW` → `NoRecycleBin`; `JudgeVolume(NukeOnDelete, policies)` → `TurnedOff`/`Available`; unreadable settings → `Unknown`. The volume answer cache keeps working as today. `UnsupportedRecycleBin.ProbeVolume` → `NoRecycleBin`.
- `JobStore.NextBatchIdAsync`: in the writer, `last = max(settings[jobs_last_batch_id] ?? 0, (SELECT max(batch_id) FROM jobs) ?? 0) + 1`, store it, return it (the writer serializes concurrent calls). `ListBatchAsync`: `SELECT … FROM jobs WHERE batch_id = $b ORDER BY id`. `ListOpenBatchIdsAsync`: `SELECT DISTINCT batch_id FROM jobs WHERE batch_id IS NOT NULL ORDER BY batch_id`. `DeleteBatchAsync`: `DELETE FROM jobs WHERE batch_id = $b AND state IN ('done','failed','cancelled')` (update `IJobStore`'s doc comment and the Core test store).
- `ImportReport.Build`: counts `ByKind` for every result (parse `Kind` with `Enum.TryParse`; unknown → Failed), `Originals` for every `Original` other than `None`, `Problems` = every Failed/Skipped/HeldForReview result plus every result whose original is a `Kept…` value or `DeletedPermanently`, in input order; `InTrashFileIds` = distinct `FileId`s of results with `Reason` code `in_trash` (or original `KeptLibraryCopyInTrash` with a HeldForReview kind). `FromJobs` uses `FromJob` and the payload's `SourcePath`.

- [ ] **Step 1: Write the failing tests** — `ImportReasonsTests` (`ForFailure` per exception type; `Code`/`Detail` split; `All` contains every constant), `ImportJobResultTests` (JSON round trip; M1a plain kind; null/blank/unknown/bad JSON → Failed `no_outcome`; unknown original → None; `FromJob` per state), `ImportReportTests` (every kind and original counted; problems list and order; in-trash ids once each; `DeletedPermanently` never in a Kept count). `RecycleBinSettingsTests`: `KeptFor` per verdict, `JudgeVolume`, `RefusedResult`. `RecycleBinTests` (Windows-only, as the existing ones are guarded): bin turned off → `RecycleBinOff` + `ProbeVolume == TurnedOff`; file larger than the bin (explicit tiny `MaxCapacity` in a test volume key, as the M1a tests do) → `TooBigForRecycleBin`; UNC → `NoRecycleBin`. `ImportPipelineTests`: `Job_outcome_is_import_job_result_json`, `In_trash_hold_result_has_trashed_file_id`, `Resumed_job_without_original_is_skipped_original_removed`, `Failure_reason_codes` (missing source → `source_missing`, changed source → `source_changed`, faulty store → `io_error: …`), `Each_recycle_result_maps_to_its_original_action` (theory over `FakeRecycleBin` results), `Throwing_bin_keeps_original_as_recycle_failed`, `Commit_conflict_without_row_is_traced`. `JobStoreTests`: `Batch_ids_increase_and_survive_reopen_and_deletion`, `Concurrent_batch_ids_are_unique`, `List_batch_and_open_batches`, `Delete_batch_keeps_unfinished_jobs`.
- [ ] **Step 2: Run** `dotnet test tests/Curio.Core.Tests --filter "FullyQualifiedName~ImportReasons|FullyQualifiedName~ImportJobResult|FullyQualifiedName~ImportReport"`, `dotnet test tests/Curio.Media.Tests --filter "FullyQualifiedName~RecycleBin"`, `dotnet test tests/Curio.Data.Tests --filter "FullyQualifiedName~ImportPipelineTests|FullyQualifiedName~JobStoreTests"` → FAIL (compile errors).
- [ ] **Step 3: Implement** Core (`ImportReasons`, `ImportJobResult`, `ImportReport`, enum values, `IRecycleBin` changes), Media (settings verdict split, `ProbeVolume`, unsupported bin), Data (`AsJobHandler`, failure reasons, `OriginalFor`, `JobStore` batch methods), and fix every `CanRecycleVolume` caller and test.
- [ ] **Step 4: Run** Step 2's commands → PASS; full suite → PASS. Push the branch so Windows CI runs the Recycle Bin tests.
- [ ] **Step 5: Commit** — `bash scripts/bd-save.sh && git add src/Curio.Core src/Curio.Media/Platform src/Curio.Data/Import/ImportPipeline.cs src/Curio.Data/Repositories/JobStore.cs tests .beads/ && git commit -m "feat(ts-ahp.9): structured import results, batch reports and exact reasons for kept originals (ts-ahp.9)"`

---

### Task 7b: Scheduler store-write failures pause the job type (`ts-ahp.7`)

**Files:**
- Modify: `src/Curio.Core/Jobs/JobScheduler.cs`
- Create: `src/Curio.Core/Jobs/JobScheduler.StoreErrors.cs` (as built: partial file holding the pending final writes, `PauseForStoreError` and the replay)
- Test: `tests/Curio.Core.Tests/JobSchedulerTests.cs`

**Interfaces:**
- Consumes: M1a `JobScheduler` (`Pause`, `Resume`, `PauseChanged`, the Running/final/pause store writes), `IJobStore`.
- Produces: `JobScheduler.StoreErrorReason = "store_error"`; `PauseChanged(type, "store_error")` when a store write fails.

**Acceptance Criteria:**
- When the store write that marks a job Running fails, the job is not run and not reported Failed: it goes back to the front of its type's queue in memory, the type pauses with reason `store_error`, and `Resume(type)` retries it.
- When the final write after a successful run fails, the job's outcome is kept in memory, the type pauses with `store_error`, and `Resume(type)` retries the final write (not the handler); `StateChanged` reports the job Done only once that write succeeds.
- When the write on the pause path (`PauseQueueException` → back to Queued) fails, the type still pauses, with reason `store_error`, and the job stays queued in memory.
- A store that recovers after `Resume` runs every queued job exactly once; nothing in memory claims a state the store does not hold.

**Design:** read `JobScheduler` fully first. Wrap each of the three `_store.SetStateAsync` calls; on failure (any exception except `OperationCanceledException` during shutdown) call a private `PauseForStoreError(type, job, pendingFinal: (state, outcome, error)?)`: under the lock, push the job back (or remember the pending final write in a `Dictionary<long, PendingFinal>`), set `_paused[type] = StoreErrorReason`, then raise `PauseChanged` outside the lock and trace the exception. `Resume(type)` first replays pending final writes for that type (on a worker; a new failure pauses again), then lets queued jobs run. Keep the lock discipline in the class comment (never held across an await, store call, handler or event).

- [ ] **Step 1: Write the failing tests** with a `FlakyJobStore` (wraps `MemoryJobStore`, fails the N-th `SetStateAsync` for a given state): `Running_write_failure_pauses_and_requeues`, `Final_write_failure_keeps_outcome_and_pauses`, `Pause_path_write_failure_still_pauses`, `Resume_after_recovery_runs_each_job_once`, `Store_error_raises_pause_changed`.
- [ ] **Step 2: Run** `dotnet test tests/Curio.Core.Tests --filter "FullyQualifiedName~JobSchedulerTests"` → FAIL.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run** → PASS; full suite → PASS.
- [ ] **Step 5: Commit** — `bash scripts/bd-save.sh && git add .beads/ src tests && git commit -m "fix(ts-ahp.7): pause a job type on scheduler store-write failures (ts-ahp.7)"`

---

### Task 8: Ignored pHashes join the near-match scan (`ts-ahp.12`)

**Files:**
- Modify: `src/Curio.Data/Repositories/KnownHashesRepository.cs` (`LoadPHashes`), and wherever the index entry of a skipped hold is dropped (`src/Curio.Data/Import/ImportReviewActions.cs`, `NearMatchIndex.cs`; read them)
- Test: `tests/Curio.Data.Tests/NearMatchIndexTests.cs`, `ImportReviewActionsTests.cs`

**Interfaces:**
- Consumes: M1a `KnownHashesRepository.LoadPHashes`, `NearMatchIndex.IfLoaded`, `HammingIndex.Add/Remove/Promote/Demote`, `ImportReviewActions.SkipAsync`/`EndHoldAsync`, `ImportPipeline.JoinNearIndexAsync` ("remembered" entries).
- Produces: no new API (user decision 2: `ignored` pHashes are hash-only entries like `deleted`).

**Acceptance Criteria:**
- `LoadPHashes` returns `ignored` rows that carry a pHash, as hash-only entries (no file id), like `deleted` ones.
- After Skip on a held item, its pHash stays in the loaded index as a hash-only entry under its SHA-256, without a restart.
- A later import of a near copy (Hamming ≤ threshold) is held `near_match` with `match_hash` = the ignored SHA-256, in the same session and after reopening the library.
- Re-importing the exact skipped bytes still ends `Skipped(ignored)` and is never held against its own entry.
- Skip of a `previously_deleted` hold (deleted + do-not-reimport → ignored) keeps that pHash in the scan.

**Design:** in `LoadPHashes` change the status filter from `('in_library','deleted')` to `('in_library','deleted','ignored')` (hash-only for the latter two; read the current SQL). In `EndHoldAsync(ignore: true)`, after the commit, make the index hold a hash-only entry for the SHA-256 (`IfLoaded(i => { i.Remove(sha); i.Add(phash, new PHashRef(null, sha)); })`) instead of removing it; `ignore: false` (Discard) keeps today's behaviour. The pipeline's "remembered" logic already replaces a hash-only entry for the same SHA-256 and the known-SHA step resolves exact bytes before the near-match step — keep both, and test them. As built: the index update lives in `ImportReviewActions.MirrorIndex` (every caller gets it): a `deleted`/`ignored` row with a pHash keeps a hash-only entry under its own pHash, matching a reload; Discard of a plain newcomer still removes the entry.

- [ ] **Step 1: Write the failing tests** — `Load_includes_ignored_phashes`, `Skip_keeps_hash_only_entry`, `Near_copy_of_skipped_file_is_held` (same session; reopen), `Exact_skipped_bytes_are_skipped_not_held`, `Skip_of_previously_deleted_keeps_phash`.
- [ ] **Step 2: Run** `dotnet test tests/Curio.Data.Tests --filter "FullyQualifiedName~NearMatchIndexTests|FullyQualifiedName~ImportReviewActionsTests"` → FAIL.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run** → PASS; full suite → PASS.
- [ ] **Step 5: Commit** — `bash scripts/bd-save.sh && git add .beads/ src tests && git commit -m "feat(ts-ahp.12): skipped files' pHashes stay in the near-match scan (ts-ahp.12)"`

---

### Task 9: Search parser (`ts-zzc`)

**Files:**
- Create: `src/Curio.Core/Search/SearchAst.cs` (nodes, predicates, enums, `SearchChip`, `ParseResult`), `src/Curio.Core/Search/SearchParser.cs`, `src/Curio.Core/Search/SearchErrors.cs` (the error-code constants)
- Test: `tests/Curio.Core.Tests/SearchParserTests.cs`

**Interfaces:**
- Consumes: nothing from M1b. M1a `Curio.Core.Hashing` (hex parsing helpers if present; otherwise `Convert.FromHexString`).
- Produces (shared interfaces, Core `Search/`): `SearchNode`, `AndNode`, `OrNode`, `NotNode`, `PredicateNode`, `Predicate`, `TypePredicate(TypeFilter Filter, string? Format)`, `ComparePredicate(CompareField Field, CompareOp Op, long Value, long Unit)`, `StatusPredicate(FileStatusFilter Status)`, `ImportedPredicate(long FromMs, long ToMs)`, `HashPredicate(HashAlgoFilter Algo, byte[] Hash)`, `NamePredicate(string Text)`, `BareWordPredicate(string Word)`, `TypeFilter`, `CompareField`, `CompareOp`, `FileStatusFilter`, `HashAlgoFilter`, `SearchChip(int Start, int Length, string Text, string? ErrorCode)`, `ParseResult(SearchNode? Query, IReadOnlyList<SearchChip> Chips, bool HasBareWords)`, `static ParseResult SearchParser.Parse(string text, DateTimeOffset now, TimeZoneInfo zone)`; `static class SearchErrors` with the codes `unknown_predicate`, `bad_value`, `bad_operator`, `bad_hash`, `bad_date`, `unbalanced_group`, `unbalanced_quote`, `empty_group`, `too_complex`. `HashPredicate` overrides equality to compare the bytes (records compare arrays by reference).

**Acceptance Criteria:**
- The grammar of spec §11 parses exactly: terms separated by whitespace are ANDed; `-term` negates a predicate or a group; `( a | b )` is OR, each alternative a space-separated AND of terms; groups nest (depth ≤ 16); parentheses and `|` may touch their neighbours (`(a|b)`), except inside quotes.
- Predicate names and keyword values are case-insensitive; `name:` text keeps its case. `name:text` or `name:"text with spaces"` (inside quotes `\"` is a quote and `\\` a backslash); an unterminated quote is `unbalanced_quote`; an empty name is `bad_value`.
- `width:`/`height:` take pixels; `size:` takes `b`, `kb`, `mb`, `gb` (1024-based; a bare number is bytes; decimals allowed: `1.5mb`); `duration:` takes `ms`, `s`, `m`, `h` (bare = seconds). Operators `=` (default), `<`, `>`, `<=`, `>=` follow the colon (`width:>1000`, `size:<=2mb`). Values are stored in base units (px, bytes, ms) with the unit's size in `Unit` (1 for px, bytes, ms).
- `imported:YYYY-MM-DD` is that local day in `zone` as a half-open UTC range (DST days are 23 or 25 hours long); `>day` = from the next day's start, `>=day` = from that day's start, `<day` = before that day's start, `<=day` = before the next day's start. `imported:7d` / `2w` / `3m` (calendar months) / `1y` = within the last span (from `now` minus the span to the end of time); `>7d` and `>=7d` = older than that, `<7d`/`<=7d` = within. Open ends use `long.MinValue` / `long.MaxValue`.
- `type:image` (still images, SVG included), `type:video`, `type:animation`, `type:<format>` for any `[a-z0-9]{1,16}` extension, with aliases `jpeg`→`jpg`, `tif`→`tiff`.
- `md5:` needs 32 hex digits, `sha256:` and `pixel:` 64 (any case), else `bad_hash`. `inbox`, `archived`, `trashed` are bare keywords (case-insensitive).
- Each top-level term is one chip (an OR group is one chip) with its start and length in the input; an invalid term carries the first error code found inside it, and then `Query` is null. A bare word (`cat`) is a valid chip, sets `HasBareWords`, and compiles to "matches nothing". Unknown `foo:bar` is `unknown_predicate`. Empty or whitespace-only text gives `Query = AndNode([])` and no chips.
- Input over 4,096 characters, more than 256 terms, or nesting deeper than 16 gives one `too_complex` chip spanning the input, with no exception; parsing 4,096 characters of any text takes under 50 ms.

**Design:**
- Two stages. A lexer yields tokens `Word(start, length, text)`, `LParen`, `RParen`, `Bar`, `Minus` (only at the start of a term, followed by a word or `(`), keeping quoted runs inside a word (`name:"a b"` is one word token; the lexer unescapes and records `WasQuoted`). A recursive-descent parser over the tokens: `query := term*`; `term := '-'? (group | word)`; `group := '(' alt ('|' alt)* ')'`; `alt := term+`. An `alt` of one term is that term; of several, an `AndNode`. A group of one alternative is that alternative (so `( a b )` = `a b`). `()` and `( a | )` are `empty_group`.
- Predicate words split at the first `:`; the name is matched case-insensitively against `type`, `width`, `height`, `size`, `duration`, `imported`, `md5`, `sha256`, `pixel`, `name`. A word without `:` is one of the three status keywords or a bare word. A word whose name part is empty (`:x`) is a bare word.
- Operator prefix: try `<=`, `>=`, `<`, `>`, `=` in that order; an operator on `type`, `name` or a hash is `bad_operator`.
- Numbers: `^\d+(\.\d+)?` then the unit (case-insensitive); value = `Math.Round(number × unit)` in `checked` arithmetic (overflow → `bad_value`). `=` with a unit larger than 1 is kept as `Op = Eq` with `Unit` set; Task 10 compiles it as "rounds to this value in that unit" (`[v − u/2, v + u/2)`), so `duration:30s` finds a 30.4 s clip. When the number has decimals, `Unit` is the typed unit's size × 10^−(decimal digits), rounded and never below 1 (`size:1.5mb` → 104,858 bytes, so it finds 1.5 MB ± 0.05 MB and not 1.9 MB; `duration:1.25s` → 10 ms; `duration:1.5ms` → 1, exact); integers keep the unit's size.
- Dates: `DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture)`; the day's start is `TimeZoneInfo.ConvertTimeToUtc(day.ToDateTime(TimeOnly.MinValue), zone)`; a start that falls in a DST gap moves to the first valid local time after it (`zone.IsInvalidTime` → add the gap). Months and years use `TimeZoneInfo.ConvertTime(now, zone).AddMonths(-n)` then back to UTC.
- Chip text is the raw input slice (not the unescaped value). The App colours chips by `ErrorCode`; the error texts live in the App (`Search…` keys).

- [ ] **Step 1: Write the failing tests** — `SearchParserTests` (table-driven `[Theory]` with `MemberData`): `Parses_valid_queries` (≥ 40 rows: every predicate, every unit, every operator, keywords in mixed case, `-term`, `-( a | b )`, nested groups, touching parens, quoted names with `\"`, `( a b )` collapsing, `type:JPEG` → `jpg`), `Reports_each_error_code` (one row per code, asserting the chip span and that `Query` is null), `Chips_cover_top_level_terms` (spans for `type:video ( a | b ) -inbox`), `Bare_word_is_valid_and_flagged`, `Empty_text_matches_everything`, `Imported_day_is_a_local_range` (custom zone made with `TimeZoneInfo.CreateCustomTimeZone` with a DST rule so the test runs the same on Windows and Linux: a normal day = 24 h, the spring-forward day = 23 h, the fall-back day = 25 h), `Imported_relative_spans` (fixed `now`: `7d`, `2w`, `3m` across a month end, `1y`, `>7d`), `Size_and_duration_units` (`1.5mb` = 1,572,864 with `Unit` 104,858; `90` s = 90,000 ms; `250ms`), `Overflow_is_bad_value` (`size:99999999999gb`), `Hash_lengths` (31/32/33 hex for md5; uppercase accepted), `Too_complex_input` (5,000 chars; 300 terms; 20-deep nesting; each returns one `too_complex` chip), `Parses_long_input_quickly` (4,096 random printable characters from a fixed seed, under 50 ms after one warm-up call), `Hash_predicates_compare_by_bytes`.
- [ ] **Step 2: Run** `dotnet test tests/Curio.Core.Tests --filter "FullyQualifiedName~SearchParser"` → FAIL (types missing).
- [ ] **Step 3: Implement** `SearchAst.cs`, `SearchErrors.cs`, `SearchParser.cs` per the design.
- [ ] **Step 4: Run** Step 2's command → PASS; `dotnet test tests/Curio.Core.Tests` → PASS.
- [ ] **Step 5: Commit** — `bash scripts/bd-save.sh && git add .beads/ src/Curio.Core/Search tests/Curio.Core.Tests/SearchParserTests.cs && git commit -m "feat(ts-zzc): search parser for system predicates and names (ts-zzc)"`

---

### Task 10: SQL compiler, keyset id streaming, sort indexes (`ts-ahp.22`)

**Files:**
- Create: `src/Curio.Core/Search/ISearchEngine.cs`, `src/Curio.Data/Search/SqlCompiler.cs` (internal), `src/Curio.Data/Search/SearchEngine.cs`, `src/Curio.Data/Migrations/Library/0002_search.sql`
- Modify: `src/Curio.Data/Repositories/KnownHashesRepository.cs` (`status_changed_at` in the upserts), `src/Curio.Data/Maintenance/TrashService.cs` (the two `UPDATE known_hashes SET status='deleted'` statements set it), any other `known_hashes` status write found by `grep -rn "known_hashes" src/Curio.Data --include=*.cs`
- Test: `tests/Curio.Data.Tests/SearchSeed.cs` (helper), `SqlCompilerTests.cs`, `SearchEngineTests.cs`, `RepositoriesTests.cs` and `TrashServiceTests.cs` (status_changed_at), `MigratorTests.cs` (0002 applies to an M1a library)

**Interfaces:**
- Consumes: Task 9 AST and `SearchParser`; M1a `SqliteDatabase.OpenReader()`, `SqlHelpers` (`Cmd`, `P`), `KnownHashesRepository`, `LibrarySession.Db`.
- Produces (shared interfaces): Core `LibraryView { Inbox, All, Trash }`, `SortKey { Imported, Size, Resolution, Duration }`, `SortOrder(SortKey Key, bool Descending)` with `static SortOrder Default` (imported, newest first), `SearchRequest(SearchNode? Query, LibraryView View, SortOrder Sort)`, `DeletedHashNotice(HashAlgoFilter Algo, bool Skipped, long? AtMs)`, `ISearchEngine { IAsyncEnumerable<long[]> StreamIdsAsync(SearchRequest, CancellationToken); Task<IReadOnlyList<DeletedHashNotice>> DeletedHashesAsync(SearchNode?, CancellationToken); }`; Data `SearchEngine(SqliteDatabase db) : ISearchEngine` with `const int FirstChunk = 512`, `const int Chunk = 32_768`; internal `SqlCompiler.Compile(SearchNode? query, LibraryView view) → (string Where, IReadOnlyList<SqliteParameter> Parameters)` and `SqlCompiler.SortExpression(SortKey key) → string`.

**Acceptance Criteria:**
- Every value from the query is bound as a parameter (`$p0`, `$p1`, …); the SQL text never contains user text. `name:"'; DROP TABLE files; --"` and names with `%`, `_`, `\`, `"` and `*` match literally and change nothing.
- Views: Inbox = `status = 'inbox'`, All = `status <> 'trashed'`, Trash = `status = 'trashed'`; status predicates AND with the view (Inbox + `archived` = nothing).
- `type:image` = `mime LIKE 'image/%' AND coalesce(frame_count, 1) <= 1` (SVG included), `type:animation` = image mime with `frame_count > 1`, `type:video` = `mime LIKE 'video/%'`, `type:<format>` = `ext = ?`.
- `width`/`height`/`size`/`duration` compare `width`, `height`, `size`, `duration_ms`; `Eq` with `Unit > 1` matches `[v − Unit/2, v + Unit/2)`; null columns never match a comparison.
- `imported:` compiles to `imported_at >= ? AND imported_at < ?`, leaving out an open end.
- Hash predicates (ST-M1-9) match the file whose own column equals the hash (`sha256`, `md5`, `pixel_hash`; every file with those pixels) or the file `known_hashes` names: `in_library` and `same_pixels` → `file_id`, `replaced` → `replaced_by_file_id`. A `deleted` or `ignored` row matches nothing; `DeletedHashesAsync` returns one notice per hash predicate whose row is `deleted` (`Skipped = false`) or `ignored` (`Skipped = true`) and that names no live file, with `AtMs` = `status_changed_at` (null for rows written before 0002).
- `name:` with 3 or more characters uses the FTS5 trigram index (`file_names_fts MATCH ?` with the text as one quoted FTS string, `"` doubled); shorter text uses `file_names.name LIKE ? ESCAPE '\'` with `%`, `_` and `\` escaped. Both match any arrival name of the file, case-insensitively.
- A bare word compiles to `0`; `NotNode` to `NOT (…)`; an empty `AndNode` to `1`.
- Migration `0002_search.sql` adds `known_hashes.status_changed_at INTEGER` and the sort indexes; every write that changes a `known_hashes` status sets it to the clock's now (insert, upsert with a new status, trash purge, Import review skip); an upsert that keeps the status keeps the old time.
- For each view and each sort key in both directions, with no query, `EXPLAIN QUERY PLAN` of the first-chunk and seek statements shows an index scan and no `USE TEMP B-TREE FOR ORDER BY`.
- `StreamIdsAsync` returns ids in exactly the order of a plain `ORDER BY key, id` over the same rows (ties broken by id in the sort's direction, nulls last when descending and first when ascending) for every sort and direction, in chunks of 512 then 32,768, using keyset seeks (`(key, id) < (?, ?)` descending, `>` ascending; never `OFFSET`). No transaction stays open between chunks. Cancelling stops the stream before the next chunk and interrupts a running statement.
- An M1a library opens and migrates to 0002 (the pre-migration backup is taken, as for every migration).

**Design:**
- Sort expressions (same text in the index and the query, or SQLite will not use the index): Imported `imported_at`; Size `size`; Resolution `coalesce(width * height, -1)`; Duration `coalesce(duration_ms, -1)`.
- `0002_search.sql`:
  ```sql
  ALTER TABLE known_hashes ADD COLUMN status_changed_at INTEGER;
  -- Inbox and Trash views (status = ?): one index per sort key; ix_files_imported (0001) serves Imported.
  CREATE INDEX ix_files_status_size     ON files(status, size, id);
  CREATE INDEX ix_files_status_res      ON files(status, coalesce(width * height, -1), id);
  CREATE INDEX ix_files_status_duration ON files(status, coalesce(duration_ms, -1), id);
  -- All view (status <> 'trashed'): partial indexes; the view's WHERE text must stay exactly `status <> 'trashed'`.
  CREATE INDEX ix_files_live_imported ON files(imported_at, id)                      WHERE status <> 'trashed';
  CREATE INDEX ix_files_live_size     ON files(size, id)                             WHERE status <> 'trashed';
  CREATE INDEX ix_files_live_res      ON files(coalesce(width * height, -1), id)     WHERE status <> 'trashed';
  CREATE INDEX ix_files_live_duration ON files(coalesce(duration_ms, -1), id)        WHERE status <> 'trashed';
  ```
  SQLite scans an index backwards for `ORDER BY k DESC, id DESC`, so one direction per index is enough (`ix_files_imported` is declared DESC; it serves ascending by scanning forwards). If a plan test shows a temp B-tree for a case, fix the index (not the test) and say so in the report; Task 25 measures and may adjust.
- Statement shape (descending shown): first chunk `SELECT id, <k> FROM files WHERE <view> AND (<query>) ORDER BY <k> DESC, id DESC LIMIT $limit`; next chunks add `AND (<k>, id) < ($k, $id)`. Keep the last row's `<k>` value (nullable in SQL only through `coalesce`, so it is always a number) and id. Read with a new `OpenReader()` connection per chunk (or one connection with one statement per chunk; never `BEGIN`), `ct.Register(cmd.Cancel)` to interrupt, `ct.ThrowIfCancellationRequested()` between chunks; `[EnumeratorCancellation]`.
- Compiler: a visitor writing into a `StringBuilder` and a parameter list. Hash: `(files.<col> = $pN OR files.id IN (SELECT CASE status WHEN 'replaced' THEN replaced_by_file_id ELSE file_id END FROM known_hashes WHERE algo = '<algo>' AND hash = $pN AND status IN ('in_library', 'same_pixels', 'replaced')))` (`<col>`/`<algo>` come from the enum, never from user text). Name (FTS): `files.id IN (SELECT file_id FROM file_names WHERE id IN (SELECT rowid FROM file_names_fts WHERE file_names_fts MATCH $pN))` with `$pN = "\"" + text.Replace("\"", "\"\"") + "\""`; (LIKE): `files.id IN (SELECT file_id FROM file_names WHERE name LIKE $pN ESCAPE '\')` with `$pN = "%" + Escape(text) + "%"`. Note in the code that SQLite `LIKE` folds ASCII case only while the trigram tokenizer folds Unicode case; names of one or two non-ASCII letters therefore match case-sensitively (accepted, documented).
- `DeletedHashesAsync`: collect the hash predicates in the query (any depth, negated ones included), look each up in `known_hashes` (`status IN ('deleted','ignored')` and no live file has that hash in its own column), return notices in query order.
- Status time: the upsert's insert sets `status_changed_at = $now`; its `DO UPDATE` sets `status_changed_at = CASE WHEN known_hashes.status IS excluded.status THEN known_hashes.status_changed_at ELSE excluded.status_changed_at END`; the purge's updates set `status_changed_at = $now` (the purge's clock). Find every writer with the grep above and cover each one with a test.
- `SearchSeed` (tests): `static long Insert(SqliteDatabase db, Action<SeedFile>? edit = null)` inserting a `files` row with defaults (random sha256/md5, `image/png`, `png`, 100×100, size 1,000, `inbox`, `imported_at` increasing per call) and optional names (`file_names` row with `source='import'`); `static void KnownHash(SqliteDatabase db, string algo, byte[] hash, string status, long? fileId, long? replacedBy, long? changedAt)`.

- [ ] **Step 1: Write the failing tests** — `SqlCompilerTests`: `Values_are_parameters` (compile every predicate kind; assert no parameter value appears in the SQL text), `Views_and_status_intersect`, `Unit_equality_is_a_range`. `SearchEngineTests` (seeded temp library via `LibrarySession.CreateAsync`): `Each_predicate_matches_expected_ids` (theory over ≥ 25 queries parsed with `SearchParser`), `Hash_predicates_follow_known_hashes` (in_library, same_pixels → kept copy, replaced → replacement, pixel hash shared by two files finds both, deleted/ignored match nothing), `Deleted_hashes_report_date_and_skip`, `Name_search_fts_and_like` (3+ chars, 1–2 chars, case-insensitive ASCII, quotes and wildcards literal), `Injection_attempts_are_inert` (the files table still has its rows afterwards), `Keyset_order_matches_full_sort` (theory: 3 views × 4 keys × 2 directions over 2,000 seeded rows with many ties and nulls; collect all chunks and compare with `SELECT id … ORDER BY …` run directly), `Chunk_sizes_are_512_then_32768` (40,000 rows; seeding inside one transaction), `Query_plans_use_indexes` (theory: 3 views × 4 keys × 2 directions, first and seek statements), `Cancel_stops_between_chunks`, `Bare_word_matches_nothing`. `RepositoriesTests`: `Upsert_sets_status_changed_at_only_when_status_changes`. `TrashServiceTests`: `Purge_sets_status_changed_at`. `MigratorTests`: `Migrates_m1a_library_to_0002`.
- [ ] **Step 2: Run** `dotnet test tests/Curio.Data.Tests --filter "FullyQualifiedName~Search|FullyQualifiedName~SqlCompiler"` → FAIL.
- [ ] **Step 3: Implement** the migration, the status-time writes, `ISearchEngine.cs`, `SqlCompiler`, `SearchEngine`.
- [ ] **Step 4: Run** Step 2's command → PASS; then `dotnet test tests/Curio.Data.Tests --filter "Category!=Performance"` → PASS (migration tests and every existing repository test included).
- [ ] **Step 5: Commit** — `bash scripts/bd-save.sh && git add .beads/ src/Curio.Core/Search/ISearchEngine.cs src/Curio.Data tests/Curio.Data.Tests && git commit -m "feat(ts-ahp.22): search compiler, keyset id streaming and sort indexes (ts-ahp.22)"`

---

### Task 11a: Host support in Core and Data: quarantine store, backup restore, start-up hooks (`ts-ls3`)

Task 11 is split in two (11a here, 11b next) because together they are over 2,000 lines: 11a adds the Core and Data pieces the App host needs and tests them where they live; 11b builds the App host on top. Both commit under `ts-ls3`; the bead closes with 11b.

**Files:**
- Modify: `src/Curio.Core/Jobs/JobScheduler.cs` (`IsActive`)
- Modify: `src/Curio.Data/Library/LibrarySession.cs` (a callback when a migration is about to run)
- Modify: `src/Curio.Data/Library/BackupService.cs` (`NewestIn`)
- Modify: `src/Curio.Data/Maintenance/LibraryCheck.cs` (`RunStartupSlicesAsync` overload that yields between slices)
- Create: `src/Curio.Data/Migrations/Library/0003_quarantine.sql`
- Create: `src/Curio.Data/Maintenance/QuarantineStore.cs`
- Create: `src/Curio.Data/Library/LibraryRestore.cs`
- Test: `tests/Curio.Core.Tests/JobSchedulerTests.cs`, `tests/Curio.Data.Tests/LibrarySessionTests.cs`, `tests/Curio.Data.Tests/BackupServiceTests.cs`, `tests/Curio.Data.Tests/LibraryCheckTests.cs`, `tests/Curio.Data.Tests/MigratorTests.cs`, `tests/Curio.Data.Tests/QuarantineStoreTests.cs` (new), `tests/Curio.Data.Tests/LibraryRestoreTests.cs` (new)

**Interfaces:**
- Consumes (real M1a code): `JobScheduler` (lock-guarded `_runningByType`, `_queues`, `IsBlocked`), `LibrarySession.OpenCoreAsync` and its migrate hook, `BackupService` (`BackupName()` regex, `SortKey`), `LibraryCheck.CheckShardAsync/CheckTrashAsync/CheckReviewAsync/ForgetOtherFilesRootsAsync/CheckDatabaseAsync`, `QuarantineMarkers` keys (the path given to `IDecodeMarker.Enter`: a staged, stored or trashed `<sha256>.<ext>`), `LibraryLayout.TryParseStoreName/StagedPath/StoredPath`, `FilesRepository.GetBySha`, `TrashPlacement.PixelHolder/LiveTwin/HandOver`, `SettingsRepository.ReadBackupFolder`, `LibraryPaths.DefaultLayout`, `LibraryLock.Acquire`, Task 4's `LibrarySession.Thumbs.DeleteFilesAsync`.
- Produces:
  - `JobScheduler.IsActive(string type) : bool` — true while a job of the type runs, or one is queued and the type is neither paused nor held.
  - `LibrarySession.OpenAsync(string root, IClock clock, IFileStore files, Action onMigrating)` — `onMigrating` runs on the opening thread just before the pre-migration backup, only when migrations are pending on a non-empty database. Internal test overload `OpenAsync(root, clock, files, MigrateStep migrate, Action? onMigrating = null)`.
  - `static string? BackupService.NewestIn(IFileStore files, string folder)` — the newest `library-<stamp>[-N].db` (null when none; throws for a folder that cannot be listed).
  - `LibraryCheck.RunStartupSlicesAsync(Func<CancellationToken, Task> betweenSlices, CancellationToken ct)` — calls `betweenSlices` after each of the 256 shard slices and after `.trash` (257 calls); the old `RunStartupSlicesAsync(ct)` delegates to it.
  - Migration `0003_quarantine.sql`: `quarantined(name TEXT PRIMARY KEY, found_at INTEGER NOT NULL) STRICT`.
  - `sealed class QuarantineStore(LibrarySession session)` with `Task PersistAsync(IReadOnlyCollection<string> keys)` and `IReadOnlyList<string> QuarantinedPaths()`.
  - `static class LibraryRestore` with `const string NoBackup = "restore.no_backup"` and `static Task<string> RestoreNewestAsync(string libraryRoot, IFileStore files, IClock clock)` (returns the restored backup's file name).

**Acceptance Criteria:**
- `IsActive("import")` is true while an import job runs, false once the scheduler is idle, and false for a queued job of a paused type.
- Opening a library with a pending migration calls `onMigrating` once, before the pre-migration backup is written; opening one without pending migrations never calls it.
- `NewestIn` returns the backup with the latest stamp (and highest `-N` suffix), null for an empty or missing folder.
- `RunStartupSlicesAsync(betweenSlices, ct)` calls `betweenSlices` 257 times on a healthy library and stops with `OperationCanceledException` when the callback cancels.
- A fresh library has a `quarantined` table and the latest schema version (3).
- `PersistAsync` of a stored file's path sets that row's `decode_state='quarantined'`, clears `phash`, `pixel_hash` and `pixel_hash_decoder`, removes its pixel-hash row (no live twin) and the pHash of its SHA-256 row, deletes its thumbnails, and records the name once.
- `PersistAsync` of a held copy's staged path quarantines that Import review item; the library file it matched is untouched.
- After `PersistAsync` of a staged path, `QuarantinedPaths()` returns that staged path and the store path of the same name, and an import of those bytes through a pipeline given them is stored `quarantined` without calling the analyzer.
- Keys not named `<sha256>.<ext>` are skipped; persisting the same key twice keeps one row.
- `RestoreNewestAsync` copies the newest backup to `library.db`, keeps the old database as `library-damaged-<UTC stamp>.db` beside it (with its `-wal`/`-shm` if present), returns the backup's file name, uses the backup folder configured in the damaged database, throws `LibraryInUseException` while the library is open (nothing renamed) and `FileNotFoundException(NoBackup)` when there is no backup.

- [ ] **Step 1: Write the failing Core test**

Append to `tests/Curio.Core.Tests/JobSchedulerTests.cs`, inside `public class JobSchedulerTests` (it already has `Limit` and `MemoryJobStore`):

```csharp
    [Fact]
    public async Task IsActive_follows_running_and_runnable_jobs_of_a_type()
    {
        var store = new MemoryJobStore();
        await using var s = new JobScheduler(store, 2);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        s.Register("import", async (_, _, _) =>
        {
            started.TrySetResult();
            await finish.Task;
            return "ok";
        });
        Assert.False(s.IsActive("import"));

        await s.EnqueueAsync("import", "a");
        await started.Task.WaitAsync(Limit, TestContext.Current.CancellationToken);
        Assert.True(s.IsActive("import"));
        Assert.False(s.IsActive("other"));

        finish.SetResult();
        await s.WhenIdleAsync().WaitAsync(Limit, TestContext.Current.CancellationToken);
        Assert.False(s.IsActive("import"));

        s.Pause("import", "disk_full");
        var queued = await s.EnqueueAsync("import", "b");
        Assert.False(s.IsActive("import"));   // queued, but nothing will run until it is resumed
        s.Resume("import");
        await s.WhenIdleAsync().WaitAsync(Limit, TestContext.Current.CancellationToken);
        Assert.Equal(JobState.Done, store.Get(queued).State);
    }
```

- [ ] **Step 2: Run** `dotnet test tests/Curio.Core.Tests --filter "FullyQualifiedName~JobSchedulerTests.IsActive"` → FAIL (compile error: `JobScheduler` has no `IsActive`).

- [ ] **Step 3: Implement `IsActive`**

In `src/Curio.Core/Jobs/JobScheduler.cs`, add after `public bool IsPaused(string type)`:

```csharp
    /// <summary>
    /// True while a job of <paramref name="type"/> runs, or one is queued and the type is neither paused nor held: work
    /// the type is doing or about to do. Low-priority work (the App's start-up maintenance) waits while it is true; a
    /// paused or held type does not keep it waiting.
    /// </summary>
    public bool IsActive(string type)
    {
        ArgumentNullException.ThrowIfNull(type);
        lock (_lock)
        {
            return _runningByType.GetValueOrDefault(type) > 0
                || (!IsBlocked(type) && _queues.TryGetValue(type, out var q) && q.Count > 0);
        }
    }
```

- [ ] **Step 4: Run** the Step 2 command → PASS.

- [ ] **Step 5: Write the failing Data tests for the small hooks**

Append to `tests/Curio.Data.Tests/LibrarySessionTests.cs`, inside `public class LibrarySessionTests`:

```csharp
    [Fact]
    public async Task Open_reports_a_pending_migration_before_the_pre_migration_backup()
    {
        using var tmp = new TempDir();
        await using (await LibrarySession.CreateAsync(tmp.Path, new FakeClock(0), new FileStore())) { }

        var backups = Path.Combine(tmp.Path, "backups");
        var reported = 0;
        var backupsWhenReported = -1;
        await using var again = await LibrarySession.OpenAsync(tmp.Path, new FakeClock(1_700_000_000_000), new FileStore(),
            (_, beforeFirstMigration) => { beforeFirstMigration(); return 2; },
            () =>
            {
                reported++;
                backupsWhenReported = Directory.Exists(backups) ? Directory.GetFiles(backups).Length : 0;
            });
        Assert.Equal(1, reported);
        Assert.Equal(0, backupsWhenReported);            // reported first, then the backup is written
        Assert.Single(Directory.GetFiles(backups));
    }

    [Fact]
    public async Task Open_without_pending_migrations_does_not_report_migrating()
    {
        using var tmp = new TempDir();
        await using (await LibrarySession.CreateAsync(tmp.Path, new FakeClock(0), new FileStore())) { }
        var reported = 0;
        await using var again = await LibrarySession.OpenAsync(tmp.Path, new FakeClock(0), new FileStore(), () => reported++);
        Assert.Equal(0, reported);
    }
```

Append to `tests/Curio.Data.Tests/BackupServiceTests.cs`, inside `public class BackupServiceTests`:

```csharp
    [Fact]
    public async Task NewestIn_finds_the_latest_stamp_and_suffix_and_null_when_there_is_none()
    {
        using var tmp = new TempDir();
        var clock = new FakeClock(1_700_000_000_000);
        await using var s = await LibrarySession.CreateAsync(tmp.Path, clock, new FileStore());
        Assert.Null(BackupService.NewestIn(s.Files, s.Layout.BackupFolder));                 // folder not there yet
        Assert.Null(BackupService.NewestIn(s.Files, Path.Combine(tmp.Path, "nowhere")));

        await s.Backups.CreateAsync("a");
        clock.NowMs += 1000;
        await s.Backups.CreateAsync("b");
        var sameSecond = await s.Backups.CreateAsync("c");                                   // library-<stamp>-1.db
        File.WriteAllText(Path.Combine(s.Layout.BackupFolder, "library-99991231-235959.db.partial"), "x");
        File.WriteAllText(Path.Combine(s.Layout.BackupFolder, "notes.txt"), "x");

        Assert.Equal(sameSecond, BackupService.NewestIn(s.Files, s.Layout.BackupFolder));
    }
```

Append to `tests/Curio.Data.Tests/LibraryCheckTests.cs`, inside its test class (it already uses `PipelineFixture`):

```csharp
    [Fact]
    public async Task Startup_slices_call_back_between_slices_and_stop_when_the_callback_cancels()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var check = new LibraryCheck(f.Session, f.Pipeline);
        var calls = 0;
        await check.RunStartupSlicesAsync(_ =>
        {
            calls++;
            return Task.CompletedTask;
        }, TestContext.Current.CancellationToken);
        Assert.Equal(257, calls);   // after each of the 256 shards and after .trash

        using var cts = new CancellationTokenSource();
        var seen = 0;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => check.RunStartupSlicesAsync(ct =>
        {
            if (++seen == 3) cts.Cancel();
            ct.ThrowIfCancellationRequested();
            return Task.CompletedTask;
        }, cts.Token));
        Assert.Equal(3, seen);
    }
```

In `tests/Curio.Data.Tests/MigratorTests.cs`, the test that migrates an empty database (`Empty_db_gets_all_tables_and_version_1`; Task 10 may have renamed it and set the expected version to 2) now expects the latest version 3 in both `Assert.Equal(…, Migrator.Migrate(…))` lines, and `"quarantined"` joins the array of expected table names:

```csharp
            Assert.Equal(3, Migrator.Migrate(c, Prefix, () => called = true));
```

```csharp
            foreach (var t in new[] { "files", "file_names", "file_names_fts", "known_hashes", "import_review", "jobs", "settings", "findings", "quarantined", "file_names_ai", "file_names_ad" })
```

```csharp
            Assert.Equal(3, Migrator.Migrate(c, Prefix, () => called = true));   // no-op
```

- [ ] **Step 6: Run** `dotnet test tests/Curio.Data.Tests --filter "FullyQualifiedName~Open_reports_a_pending_migration|FullyQualifiedName~Open_without_pending_migrations|FullyQualifiedName~NewestIn_finds|FullyQualifiedName~Startup_slices_call_back|FullyQualifiedName~MigratorTests"` → FAIL (compile errors: no `OpenAsync(…, Action)`, no `BackupService.NewestIn`, no `RunStartupSlicesAsync(Func<…>, …)`).

- [ ] **Step 7: Implement the hooks and the migration**

In `src/Curio.Data/Library/LibrarySession.cs`, replace the two `OpenAsync` overloads and the `CreateAsync` body so every path reaches `OpenCoreAsync` with an `onMigrating` argument:

```csharp
    /// <summary>Creates a new library; the task faults with <see cref="InvalidOperationException"/> if <c>library.db</c> exists.</summary>
    public static Task<LibrarySession> CreateAsync(string root, IClock clock, IFileStore files)
        => OpenCoreAsync(root, clock, files, create: true, null, null);

    /// <summary>Opens an existing library; the task faults with <see cref="FileNotFoundException"/> if <c>library.db</c> is missing.</summary>
    public static Task<LibrarySession> OpenAsync(string root, IClock clock, IFileStore files)
        => OpenCoreAsync(root, clock, files, create: false, null, null);

    /// <summary>
    /// Opens an existing library like <see cref="OpenAsync(string, IClock, IFileStore)"/>, calling <paramref name="onMigrating"/>
    /// on the opening thread just before the pre-migration backup, only when migrations are pending on a non-empty
    /// database: the App switches its opening screen to "updating" then (spec §3 ST-M1-8). This method runs the backup and
    /// the migrations synchronously on the caller: call it off the UI thread.
    /// </summary>
    public static Task<LibrarySession> OpenAsync(string root, IClock clock, IFileStore files, Action onMigrating)
    {
        ArgumentNullException.ThrowIfNull(onMigrating);
        return OpenCoreAsync(root, clock, files, create: false, null, onMigrating);
    }

    /// <summary>Open with a replaceable migration step (tests use it to simulate a pending migration).</summary>
    internal static Task<LibrarySession> OpenAsync(string root, IClock clock, IFileStore files, MigrateStep migrate, Action? onMigrating = null)
        => OpenCoreAsync(root, clock, files, create: false, migrate, onMigrating);
```

Change the signature of `OpenCoreAsync` to

```csharp
    private static async Task<LibrarySession> OpenCoreAsync(string root, IClock clock, IFileStore files, bool create, MigrateStep? migrate,
        Action? onMigrating)
```

and, inside it, replace the line `step(c, () => backups.Create("before migration"));` with:

```csharp
                step(c, () =>
                {
                    onMigrating?.Invoke();   // only when migrations are pending on a non-empty DB (Migrator's hook)
                    backups.Create("before migration");
                });
```

In `src/Curio.Data/Library/BackupService.cs`, add after `Rotate`:

```csharp
    /// <summary>
    /// The newest backup in <paramref name="folder"/>: the latest stamp in its name, then the highest <c>-N</c> suffix, as
    /// <see cref="Rotate"/> orders them. Null when the folder holds none or does not exist. Used to restore one (M1b).
    /// </summary>
    /// <exception cref="IOException">Or <see cref="UnauthorizedAccessException"/>: the folder exists but cannot be listed.</exception>
    public static string? NewestIn(IFileStore files, string folder)
    {
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(folder);
        return files.Enumerate(folder)
            .Select(f => f.Path)
            .Where(p => BackupName().IsMatch(Path.GetFileName(p)))
            .OrderByDescending(SortKey)
            .FirstOrDefault();
    }
```

In `src/Curio.Data/Maintenance/LibraryCheck.cs`, replace `RunStartupSlicesAsync(CancellationToken ct)` with the two overloads:

```csharp
    /// <summary>
    /// The start-up check, after <see cref="RepairStagingAsync"/>: every shard (one slice each, with the gate taken per
    /// slice), then <c>.trash</c>, then the Import review items whose staged file is gone (reported <c>missing</c>, so the
    /// panel can offer Skip), then findings about paths outside the current files root go (found before a files-root move),
    /// then <c>PRAGMA quick_check</c> (a failure is a <c>check_failed</c> finding without file or path).
    /// </summary>
    public Task RunStartupSlicesAsync(CancellationToken ct) => RunStartupSlicesAsync(static _ => Task.CompletedTask, ct);

    /// <summary>
    /// <see cref="RunStartupSlicesAsync(CancellationToken)"/>, awaiting <paramref name="betweenSlices"/> after each shard
    /// slice and after <c>.trash</c> (257 times), outside the maintenance gate: the App's maintenance waits there while
    /// imports run or a search streams. A cancellation it throws stops the check.
    /// </summary>
    public async Task RunStartupSlicesAsync(Func<CancellationToken, Task> betweenSlices, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(betweenSlices);
        for (var shard = 0; shard < 256; shard++)
        {
            await CheckShardAsync((byte)shard, ct).ConfigureAwait(false);
            await Task.Yield();
            await betweenSlices(ct).ConfigureAwait(false);
        }

        await CheckTrashAsync(ct).ConfigureAwait(false);
        await betweenSlices(ct).ConfigureAwait(false);
        await CheckReviewAsync(ct).ConfigureAwait(false);
        await ForgetOtherFilesRootsAsync(ct).ConfigureAwait(false);
        await CheckDatabaseAsync(ct).ConfigureAwait(false);
    }
```

Create `src/Curio.Data/Migrations/Library/0003_quarantine.sql`:

```sql
-- Decode crashes found at start-up (spec §9.3): the library file name <sha256>.<ext> of bytes whose decode a crashed
-- process left a marker for (QuarantineStore). Imports and adoptions of those bytes store them without decoding.
CREATE TABLE quarantined (
  name     TEXT    PRIMARY KEY,
  found_at INTEGER NOT NULL
) STRICT;
```

- [ ] **Step 8: Run** the Step 6 command → PASS.

- [ ] **Step 9: Write the failing quarantine and restore tests**

```csharp
// tests/Curio.Data.Tests/QuarantineStoreTests.cs
using System.Security.Cryptography;
using Curio.Core.Hashing;
using Curio.Core.Import;
using Curio.Core.Thumbs;
using Curio.Data.Maintenance;

namespace Curio.Data.Tests;

public class QuarantineStoreTests
{
    private static Hash256 Sha(string path)
    {
        using var s = File.OpenRead(path);
        return Hash256.FromBytes(SHA256.HashData(s));
    }

    [Fact]
    public async Task A_marker_on_a_stored_file_quarantines_its_row_and_drops_its_decode_hashes()
    {
        await using var f = await PipelineFixture.CreateAsync();
        using (var img = PipelineFixture.Photoish(120, 80, 1)) img.WriteToFile(f.Src("a.png"));
        var imported = await f.Import(f.Src("a.png"));
        var sha = Sha(f.Src("a.png"));
        Assert.Equal(1, f.Count("SELECT count(*) FROM known_hashes WHERE algo='pixel'"));
        Assert.Equal(1, f.Count("SELECT count(*) FROM known_hashes WHERE algo='sha256' AND phash IS NOT NULL"));

        var store = new QuarantineStore(f.Session);
        await store.PersistAsync([f.Session.Layout.StoredPath(sha, "png")]);
        await store.PersistAsync([f.Session.Layout.StoredPath(sha, "png")]);   // a second start-up with the same key

        Assert.Equal(1, f.Count(
            "SELECT count(*) FROM files WHERE decode_state='quarantined' AND phash IS NULL AND pixel_hash IS NULL AND pixel_hash_decoder IS NULL"));
        Assert.Equal(0, f.Count("SELECT count(*) FROM known_hashes WHERE algo='pixel'"));                       // no live twin holds it
        Assert.Equal(0, f.Count("SELECT count(*) FROM known_hashes WHERE algo='sha256' AND phash IS NOT NULL"));  // no near-match entry
        Assert.Equal(1, f.Count("SELECT count(*) FROM known_hashes WHERE algo='sha256' AND status='in_library'")); // the bytes stay known
        Assert.Equal(1, f.Count("SELECT count(*) FROM quarantined"));
        Assert.Null(f.Session.Thumbs.Get(imported.FileId!.Value, ThumbKind.T256));
    }

    [Fact]
    public async Task A_marker_on_a_held_copy_quarantines_its_review_item_and_not_its_match()
    {
        await using var f = await PipelineFixture.CreateAsync();
        using var img = PipelineFixture.Photoish(400, 300, 4);
        img.WriteToFile(f.Src("orig.png"));
        await f.Import(f.Src("orig.png"));
        using (var half = img.Resize(0.5)) half.Jpegsave(f.Src("small.jpg"), q: 75);
        var held = await f.Import(f.Src("small.jpg"));
        Assert.Equal(ImportOutcomeKind.HeldForReview, held.Kind);
        var staged = Assert.Single(f.Staging());

        await new QuarantineStore(f.Session).PersistAsync([staged]);

        Assert.Equal(1, f.Count("SELECT count(*) FROM import_review WHERE decode_state='quarantined' AND phash IS NULL AND pixel_hash IS NULL"));
        Assert.Equal(1, f.Count("SELECT count(*) FROM files WHERE decode_state='ok' AND phash IS NOT NULL"));
    }

    [Fact]
    public async Task A_marker_on_a_staged_copy_makes_an_import_of_those_bytes_skip_decoding()
    {
        await using var f = await PipelineFixture.CreateAsync();
        using (var img = PipelineFixture.Photoish(120, 80, 2)) img.WriteToFile(f.Src("b.png"));
        var sha = Sha(f.Src("b.png"));
        var store = new QuarantineStore(f.Session);
        await store.PersistAsync([f.Session.Layout.StagedPath(sha, "png"), Path.Combine(f.SrcDir, "notes.txt"), ""]);

        var paths = store.QuarantinedPaths();
        Assert.Equal([f.Session.Layout.StagedPath(sha, "png"), f.Session.Layout.StoredPath(sha, "png")], paths);
        Assert.Equal(1, f.Count("SELECT count(*) FROM quarantined"));   // the other keys name no library file

        foreach (var p in paths) f.Quarantined.Add(p);
        var calls = f.Analyzer.Calls;
        var o = await f.Import(f.Src("b.png"));
        Assert.Equal(ImportOutcomeKind.Imported, o.Kind);
        Assert.Equal(calls, f.Analyzer.Calls);   // nothing was decoded
        Assert.Equal(1, f.Count("SELECT count(*) FROM files WHERE decode_state='quarantined' AND phash IS NULL AND pixel_hash IS NULL"));
    }
}
```

```csharp
// tests/Curio.Data.Tests/LibraryRestoreTests.cs
using Microsoft.Data.Sqlite;
using Curio.Data.Library;
using Curio.Data.Sql;
using Curio.Media.Files;

namespace Curio.Data.Tests;

public class LibraryRestoreTests
{
    private static string? Setting(string dbPath, string key)
    {
        using var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = dbPath, Pooling = false }.ToString());
        c.Open();
        using var cmd = c.Cmd("SELECT value FROM settings WHERE key=$k").P("$k", key);
        return cmd.ExecuteScalar() as string;
    }

    [Fact]
    public async Task Restores_the_newest_backup_and_keeps_the_damaged_database_beside_it()
    {
        using var tmp = new TempDir();
        var clock = new FakeClock(1_700_000_000_000);   // 2023-11-14 22:13:20 UTC
        await using (var s = await LibrarySession.CreateAsync(tmp.Path, clock, new FileStore()))
        {
            await s.SaveSettingsAsync(s.Settings with { TrashDays = 11 });
            await s.Backups.CreateAsync("older");
            clock.NowMs += 1000;
            await s.SaveSettingsAsync(s.Settings with { TrashDays = 12 });
            await s.Backups.CreateAsync("newest");
            await s.SaveSettingsAsync(s.Settings with { TrashDays = 13 });   // after the newest backup: the restore loses it
        }

        clock.NowMs += 60_000;
        var name = await LibraryRestore.RestoreNewestAsync(tmp.Path, new FileStore(), clock);

        Assert.Equal("library-20231114-221321.db", name);
        var damaged = Assert.Single(Directory.GetFiles(tmp.Path, "library-damaged-*"));
        Assert.Equal("library-damaged-20231114-221421.db", Path.GetFileName(damaged));
        Assert.Equal("13", Setting(damaged, "trash_days"));                 // kept as it was
        Assert.Empty(Directory.GetFiles(tmp.Path, "*.restore-tmp"));
        await using var again = await LibrarySession.OpenAsync(tmp.Path, clock, new FileStore());
        Assert.Equal(12, again.Settings.TrashDays);
    }

    [Fact]
    public async Task Uses_the_backup_folder_the_damaged_database_names()
    {
        using var tmp = new TempDir();
        var custom = Path.Combine(tmp.Path, "elsewhere");
        var clock = new FakeClock(1_700_000_000_000);
        await using (var s = await LibrarySession.CreateAsync(tmp.Path, clock, new FileStore()))
        {
            await s.SaveSettingsAsync(s.Settings with { BackupFolder = custom });
            await s.Backups.CreateAsync("custom");
        }

        var name = await LibraryRestore.RestoreNewestAsync(tmp.Path, new FileStore(), clock);
        Assert.Equal(Path.GetFileName(Assert.Single(Directory.GetFiles(custom))), name);
    }

    [Fact]
    public async Task Refuses_while_the_library_is_open_and_when_there_is_no_backup()
    {
        using var tmp = new TempDir();
        var clock = new FakeClock(1_700_000_000_000);
        await using (var s = await LibrarySession.CreateAsync(tmp.Path, clock, new FileStore()))
        {
            await s.Backups.CreateAsync("one");
            await Assert.ThrowsAsync<LibraryInUseException>(() => LibraryRestore.RestoreNewestAsync(tmp.Path, new FileStore(), clock));
            Assert.Empty(Directory.GetFiles(tmp.Path, "library-damaged-*"));
        }

        foreach (var backup in Directory.GetFiles(Path.Combine(tmp.Path, "backups"))) File.Delete(backup);
        var e = await Assert.ThrowsAsync<FileNotFoundException>(() => LibraryRestore.RestoreNewestAsync(tmp.Path, new FileStore(), clock));
        Assert.Equal(LibraryRestore.NoBackup, e.Message);
        Assert.True(File.Exists(Path.Combine(tmp.Path, "library.db")));
        Assert.Empty(Directory.GetFiles(tmp.Path, "library-damaged-*"));
    }
}
```

- [ ] **Step 10: Run** `dotnet test tests/Curio.Data.Tests --filter "FullyQualifiedName~QuarantineStoreTests|FullyQualifiedName~LibraryRestoreTests"` → FAIL (compile errors: `QuarantineStore`, `LibraryRestore` do not exist).

- [ ] **Step 11: Implement `QuarantineStore`**

```csharp
// src/Curio.Data/Maintenance/QuarantineStore.cs
using System.Diagnostics;
using Microsoft.Data.Sqlite;
using Curio.Core.Library;
using Curio.Data.Library;
using Curio.Data.Repositories;
using Curio.Data.Sql;

namespace Curio.Data.Maintenance;

/// <summary>
/// Start-up quarantine collection (spec §9.3, M1a Task 19). The App reads the keys of the decode markers a crashed process
/// left (<see cref="QuarantineMarkers.ReadLeftovers"/>), records them here and commits, and only then clears the markers;
/// all of it before any decode worker starts. A key is the path a decode was given: a staged copy (<c>.staging</c>), a
/// stored file (a shard folder) or a trashed one (<c>.trash</c>), each named <c>&lt;sha256&gt;.&lt;ext&gt;</c> under the
/// files root of that time. It is recorded by that file name, so it outlives a files-root move.
/// <para>
/// The files row with those bytes, if any, becomes <c>decode_state='quarantined'</c> and loses what decoding gave it: its
/// pHash (also on its SHA-256 row, which is its near-match entry), its pixel hash and decoder id, its pixel-hash row (handed to
/// the oldest live file with those pixels, as a trash hands it over, else deleted) and its thumbnails. An Import review item
/// held under that name is quarantined the same way. <see cref="QuarantinedPaths"/> gives the import pipeline the paths
/// under which those bytes are stored without decoding. A key not named like a library file is not the library's: it is
/// traced and skipped.
/// </para>
/// </summary>
public sealed class QuarantineStore(LibrarySession session)
{
    private readonly LibrarySession _s = session ?? throw new ArgumentNullException(nameof(session));

    /// <summary>Records <paramref name="keys"/> in one transaction (see the class remarks). Recording a name twice keeps the first.</summary>
    public async Task PersistAsync(IReadOnlyCollection<string> keys)
    {
        ArgumentNullException.ThrowIfNull(keys);
        var names = new List<(string Name, Core.Hashing.Hash256 Sha)>();
        foreach (var key in keys)
        {
            var name = Path.GetFileName(key ?? "");
            if (LibraryLayout.TryParseStoreName(name, out var sha, out _)) names.Add((name, sha));
            else Trace.TraceWarning($"Quarantine: the decode marker key '{key}' names no library file; skipped.");
        }

        if (names.Count == 0) return;
        var now = _s.Clock.NowMs;
        var quarantinedIds = await _s.Db.Writer.RunAsync((c, tx) =>
        {
            var ids = new List<long>();
            foreach (var (name, sha) in names)
            {
                using (var cmd = c.Cmd("INSERT INTO quarantined(name, found_at) VALUES($n, $t) ON CONFLICT(name) DO NOTHING", tx)
                           .P("$n", name).P("$t", now))
                {
                    cmd.ExecuteNonQuery();
                }

                if (FilesRepository.GetBySha(c, tx, sha) is { } row)
                {
                    QuarantineRow(c, tx, row);
                    ids.Add(row.Id);
                }

                using (var cmd = c.Cmd("""
                           UPDATE import_review SET decode_state='quarantined', phash=NULL, pixel_hash=NULL, pixel_hash_decoder=NULL
                            WHERE staged_name=$n COLLATE NOCASE
                           """, tx).P("$n", name))
                {
                    cmd.ExecuteNonQuery();
                }

                Trace.TraceWarning($"Quarantine: a decode of '{name}' stopped the app before; those bytes are not decoded again.");
            }

            return ids;
        }).ConfigureAwait(false);

        if (quarantinedIds.Count == 0) return;
        try
        {
            await _s.Thumbs.DeleteFilesAsync(quarantinedIds).ConfigureAwait(false);
        }
        catch (Exception e) when (e is SqliteException or IOException)
        {
            // thumbs.db is disposable: ThumbnailService serves no thumbnail for a quarantined file anyway.
            Trace.TraceWarning($"Quarantine: thumbnails of quarantined files stay in thumbs.db: {e.Message}");
        }
    }

    /// <summary>
    /// For every recorded name, its staged path and its store path under the current layout: the import pipeline's
    /// quarantine set (<c>ImportPipeline</c>'s <c>quarantinedPaths</c>). Build it after a pending files-root move resumed.
    /// </summary>
    public IReadOnlyList<string> QuarantinedPaths()
    {
        var layout = _s.Layout;
        var paths = new List<string>();
        using var c = _s.Db.OpenReader();
        using var cmd = c.Cmd("SELECT name FROM quarantined ORDER BY name");
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            if (!LibraryLayout.TryParseStoreName(r.GetString(0), out var sha, out var ext)) continue;
            paths.Add(layout.StagedPath(sha, ext));
            paths.Add(layout.StoredPath(sha, ext));
        }

        return paths;
    }

    // Writer thread. The pixel-hash row follows PixelHashRecompute's rule for an old hash: to the oldest live twin, else gone.
    private static void QuarantineRow(SqliteConnection c, SqliteTransaction tx, FileRow row)
    {
        using (var cmd = c.Cmd(
                   "UPDATE files SET decode_state='quarantined', phash=NULL, pixel_hash=NULL, pixel_hash_decoder=NULL WHERE id=$id", tx)
                   .P("$id", row.Id))
        {
            cmd.ExecuteNonQuery();
        }

        using (var cmd = c.Cmd("UPDATE known_hashes SET phash=NULL WHERE algo='sha256' AND hash=$h", tx).P("$h", row.Sha256.ToArray()))
        {
            cmd.ExecuteNonQuery();
        }

        if (row.PixelHash is not { } px || TrashPlacement.PixelHolder(c, tx, px) != row.Id) return;
        if (TrashPlacement.LiveTwin(c, tx, px, row.Id) is long twin)
        {
            TrashPlacement.HandOver(c, tx, row.Id, twin, px);
            return;
        }

        using var delete = c.Cmd("DELETE FROM known_hashes WHERE algo='pixel' AND hash=$h", tx).P("$h", px.ToArray());
        delete.ExecuteNonQuery();
    }
}
```

(`_s.Thumbs` is Task 4's `ThumbnailStore`; if its `DeleteFilesAsync` reports failures with another exception type, catch that one instead.)

- [ ] **Step 12: Implement `LibraryRestore`**

```csharp
// src/Curio.Data/Library/LibraryRestore.cs
using System.Diagnostics;
using System.Globalization;
using Microsoft.Data.Sqlite;
using Curio.Core.Files;
using Curio.Core.Library;
using Curio.Core.Time;

namespace Curio.Data.Library;

/// <summary>
/// Restores the newest backup over a damaged library database (spec §9.1: offered when <c>PRAGMA quick_check</c> fails).
/// Run it with the library closed: it takes the library lock itself. The newest backup in the backup folder (the one the
/// damaged database names when it can still be read, else the default <c>backups</c>) is copied beside <c>library.db</c> and
/// flushed; then <c>library.db</c> and its <c>-wal</c> and <c>-shm</c> are renamed to <c>library-damaged-&lt;UTC stamp&gt;.db</c>
/// (and <c>.db-wal</c>, <c>.db-shm</c>) beside it, never deleted; then the copy is renamed to <c>library.db</c>. Nothing else
/// changes: start-up repair and the library check bring the files and the restored rows together when it opens, and
/// <c>thumbs.db</c> regenerates what no longer matches.
/// </summary>
public static class LibraryRestore
{
    /// <summary><see cref="FileNotFoundException"/> message: the backup folder holds no backup; nothing was changed.</summary>
    public const string NoBackup = "restore.no_backup";

    private const string TempSuffix = ".restore-tmp";

    /// <summary>Restores (see the class remarks) and returns the restored backup's file name.</summary>
    /// <exception cref="LibraryInUseException">The library is open; nothing was changed.</exception>
    /// <exception cref="FileNotFoundException"><see cref="NoBackup"/>: there is no backup; nothing was changed.</exception>
    /// <exception cref="IOException">Or <see cref="UnauthorizedAccessException"/>: copying or renaming failed. A failure before the
    /// renames leaves <c>library.db</c> as it was; the temporary copy is removed or replaced by the next attempt.</exception>
    public static Task<string> RestoreNewestAsync(string libraryRoot, IFileStore files, IClock clock)
    {
        ArgumentException.ThrowIfNullOrEmpty(libraryRoot);
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(clock);
        return Task.Run(() => Restore(libraryRoot, files, clock));
    }

    private static string Restore(string libraryRoot, IFileStore files, IClock clock)
    {
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(libraryRoot));
        var layout = LibraryPaths.DefaultLayout(root);
        using var lck = LibraryLock.Acquire(layout.LockFile);
        var backup = BackupService.NewestIn(files, ConfiguredBackupFolder(root, layout)) ?? throw new FileNotFoundException(NoBackup);

        var temp = layout.LibraryDb + TempSuffix;
        if (files.Exists(temp)) files.Delete(temp);
        using (var src = files.OpenRead(backup))
        using (var dst = files.CreateNew(temp))
        {
            src.CopyTo(dst);
            files.Flush(dst);
        }

        var damaged = FreeDamagedName(files, root, clock);
        foreach (var suffix in new[] { "", "-wal", "-shm" })
        {
            if (files.Exists(layout.LibraryDb + suffix)) files.MoveAtomic(layout.LibraryDb + suffix, damaged + suffix);
        }

        files.MoveAtomic(temp, layout.LibraryDb);
        return Path.GetFileName(backup);
    }

    // The damaged database may not open: then the default folder is where its backups are.
    private static string ConfiguredBackupFolder(string root, LibraryLayout defaults)
    {
        try
        {
            var cs = new SqliteConnectionStringBuilder { DataSource = defaults.LibraryDb, Mode = SqliteOpenMode.ReadOnly, Pooling = false };
            using var c = new SqliteConnection(cs.ToString());
            c.Open();
            return SettingsRepository.ReadBackupFolder(c, root) ?? defaults.BackupFolder;
        }
        catch (SqliteException e)
        {
            Trace.TraceWarning($"Restore: the damaged database's settings cannot be read ({e.Message}); using the default backup folder.");
            return defaults.BackupFolder;
        }
    }

    private static string FreeDamagedName(IFileStore files, string root, IClock clock)
    {
        var stamp = DateTimeOffset.FromUnixTimeMilliseconds(clock.NowMs).UtcDateTime.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        for (var n = 0; ; n++)
        {
            var name = Path.Combine(root, n == 0 ? $"library-damaged-{stamp}.db" : $"library-damaged-{stamp}-{n}.db");
            if (!files.Exists(name) && !files.Exists(name + "-wal") && !files.Exists(name + "-shm")) return name;
        }
    }
}
```

- [ ] **Step 13: Run** the Step 10 command, then the whole Data and Core suites: `dotnet test tests/Curio.Data.Tests --filter "Category!=Performance"` and `dotnet test tests/Curio.Core.Tests` → PASS.

- [ ] **Step 14: Commit**

```bash
bash scripts/bd-save.sh && git add src/Curio.Core/Jobs/JobScheduler.cs src/Curio.Data/Library/LibrarySession.cs \
  src/Curio.Data/Library/BackupService.cs src/Curio.Data/Library/LibraryRestore.cs src/Curio.Data/Maintenance/LibraryCheck.cs \
  src/Curio.Data/Maintenance/QuarantineStore.cs src/Curio.Data/Migrations/Library/0003_quarantine.sql \
  tests/Curio.Core.Tests/JobSchedulerTests.cs tests/Curio.Data.Tests/LibrarySessionTests.cs tests/Curio.Data.Tests/BackupServiceTests.cs \
  tests/Curio.Data.Tests/LibraryCheckTests.cs tests/Curio.Data.Tests/MigratorTests.cs tests/Curio.Data.Tests/QuarantineStoreTests.cs \
  tests/Curio.Data.Tests/LibraryRestoreTests.cs .beads/ \
  && git commit -m "feat(ts-ls3): quarantine store, backup restore and start-up hooks for the App host (ts-ls3)"
```

---

### Task 11b: App host: app settings, `LibraryHost`, start-up and shutdown order, maintenance (`ts-ls3`)

**Files:**
- Create: `src/Curio.App/Services/AppSettings.cs` (`AppSettings`, `PlayInGrid`, `AppJson` source-generated context), `AppSettingsStore.cs`, `HostModels.cs` (`HostOpenRequest`, `OpenStage`, `OpenFailure`, `LibraryOpenException`, `HostNotice` and its records, `SyncTarget`, `PlatformServices`, `MediaServices`), `PlatformFactory.cs`, `LibraryHost.cs`, `MaintenanceRunner.cs`
- Modify: `tests/Curio.App.Tests/Curio.App.Tests.csproj` (link `..\Curio.Data.Tests\TempDir.cs` and `..\Shared\*.cs`)
- Test: `tests/Curio.App.Tests/AppSettingsStoreTests.cs`, `LibraryHostTests.cs`, `MaintenanceRunnerTests.cs`, `HostFakes.cs` (fake clock, sync detector, recycle bin; recording hooks)

**Interfaces:**
- Consumes: Task 11a (`QuarantineStore`, `LibraryRestore`, `LibrarySession.OpenAsync(…, onMigrating)`, `JobScheduler.IsActive`, `LibraryCheck.RunStartupSlicesAsync(betweenSlices, ct)`), Task 7a/7b (job results, `store_error` pause events), Task 4 (`ThumbnailService`, `LibrarySession.Thumbs`), Task 10 (`SearchEngine`), Tasks 1–6 (`FfmpegTools`, `VideoProbe`, `ThumbnailMaker`, `FfmpegImageDecoder`, `MediaAnalyzer` constructor). M1a: `LibrarySession.CreateAsync/OpenAsync`, `LibraryInUseException`, `DatabaseTooNewException`, `QuarantineMarkers.ReadLeftovers/ClearLeftovers`, `MoveFilesRoot.ResumePendingAsync/AbandonPendingAsync`, `LibraryCheck.RepairStagingAsync`, `ImportPipeline(session, services, nearMatch, quarantinedPaths)`, `ImportPipeline.JobType`, `JobScheduler(store, maxConcurrency)`, `ResumeAsync`, `NearMatchIndex.DropIfIdle`, `BackupService.IsDailyDue/CreateAsync/Rotate`, `TrashService.PurgeAsync`, `PixelHashRecompute.RunAsync`, `LibraryPaths.Normalize`, `ISyncFolderDetector.Detect`, `RecycleBinFactory`, `SyncFolderDetector`, `FreeSpace`, `FileStore`, `SystemClock`.
- Produces (shared interfaces, App `Services/`): `AppSettings`, `PlayInGrid`, `AppSettingsStore`; `LibraryHost` with the members listed in the shared interfaces plus `IReadOnlyList<HostNotice> StartupNotices` (notices found while opening, before anyone could subscribe) and `static Task<string> RestoreNewestBackupAsync(string root, PlatformServices platform)`; `HostOpenRequest(string Root, bool Create)`; `OpenStage`, `OpenFailure`, `LibraryOpenException`; `HostNotice` records `SyncFolderNotice`, `IntegrityNotice`, `MovePendingNotice`, `PauseNotice`, `BackupFailedNotice(string Detail)`, `FfmpegNotice(FfmpegStatus Status)` (and `FilesRootUnavailableNotice` from Task 21); `PlatformServices`, `MediaServices`; `static class PlatformFactory { static PlatformServices CreateDefault(); static MediaServices CreateMedia(LibrarySession session, PlatformServices platform, out FfmpegStatus ffmpeg); }`; `MaintenanceRunner` with `static readonly TimeSpan StartDelay` (5 s), `void Start()`, `void SearchStarted()`, `void SearchEnded()`, `bool IsBusy`, `event Action? BusyChanged`, `ValueTask DisposeAsync()`; test constructor `MaintenanceRunner(IReadOnlyList<MaintenanceStep> steps, Func<bool> mustYield, Func<TimeSpan, CancellationToken, Task> delay)` with `sealed record MaintenanceStep(string Name, Func<Func<CancellationToken, Task>, CancellationToken, Task> Run, bool Writes)`.

**Acceptance Criteria:**
- `AppSettingsStore` stores JSON at `Environment.SpecialFolder.LocalApplicationData/Curio/settings.json` (Windows `%LOCALAPPDATA%`, Linux `~/.local/share`), writes atomically (temp file + replace), loads defaults when the file is missing, and when it is corrupt loads defaults and keeps the bad file as `settings.corrupt.json`.
- `LibraryHost.OpenAsync` runs entirely off the calling thread and reports `Locking`, then `Migrating` (only when a migration runs), then `Repairing`, then `Ready`.
- Failures map to `LibraryOpenException`: lock held → `Locked`; newer schema → `TooNew`; no `library.db` (open) → `NotALibrary`; `library.db` present (create) → `AlreadyExists`; a SQLite error or an unreadable file → `Unreadable` with the message as detail. Anything opened before the failure is disposed, and the lock is released.
- Start-up order, each step before the next: open (lock, migrations with the pre-migration backup) → quarantine markers read → persisted (`QuarantineStore.PersistAsync`, committed) → markers cleared → pending files-root move resumed (an `IOException`/`ArgumentException` becomes a `MovePendingNotice` and opening continues) → import pipeline built with the quarantine set from `QuarantineStore.QuarantinedPaths()` → staging repair → job handlers registered (`import`, `thumbs_rebuild`, and later tasks' types) → `Scheduler.ResumeAsync()` → sync-folder check of the database folder and the files root (both `LibraryPaths.Normalize`d) → `Ready`. No decode starts before the markers are persisted.
- An unreadable quarantine folder does not stop opening: the markers are left in place and a trace line is written.
- `ffmpeg` missing or tampered: the library opens, `Media.Video` and `Media.Ffmpeg` are null, and `StartupNotices` holds an `FfmpegNotice` with the status.
- Every `Scheduler.PauseChanged(type, reason)` is raised as `PauseNotice(type, reason)` (reasons `disk_full`, `store_error`, Task 21's `files_root_unavailable`; a null reason means the type was resumed); `Notice` is raised on a worker thread.
- `DisposeAsync` order: maintenance → scheduler (drain) → import pipeline → near-match index → thumbnail service → library session (thumbs.db, then library.db). A failing step does not skip later steps; the exceptions are rethrown together at the end. A batch pending in the commit batcher at shutdown commits, and its job is resumed (not failed) on the next open.
- `MaintenanceRunner.Start()` waits `StartDelay`, then runs, in order and one at a time: `PRAGMA quick_check` on a reader first (any result but `ok`, or a reader that cannot be opened, raises `IntegrityNotice` and skips every remaining writing step, the backup and `Rotate(7)` included, so a damaged database is never backed up and good backups are never rotated away), daily backup when due (then `Rotate(7)`; a failure raises `BackupFailedNotice` and the next step runs), start-up check slices, trash purge, pixel-hash recompute, re-analysis of `unsupported` files (Task 6b `Reanalysis.RunAsync`, a writing step), thumbnail cache eviction to `ThumbCacheCapBytes`; then every 60 s `NearMatchIndex.DropIfIdle()`. Between slices and steps it waits (polling every 250 ms) while an import job is active or a search is streaming. A step that throws is traced and the next one runs. `Start()` twice starts once. `DisposeAsync` cancels and waits for the running step.
- `RestoreNewestBackupAsync` (library closed) calls `LibraryRestore.RestoreNewestAsync` and returns the backup's file name.

**As built (final review):** `RestoreNewestBackupAsync` also takes `olderThan`. A pending move that is refused (`MoveRefusedException`) becomes a notice and the library opens. An open after a restore raises `RestoredNotice`; a files folder lost during the open is told and holds the file jobs. An empty or schema-less `library.db` beside a library's other files fails as damaged (SQLite 26). `LibraryCheck.HoldImports` is set by the host, and a relocation of an open restored library is looked at at once, imports held.

**Design:**
- `OpenAsync` body is `await Task.Run(() => OpenCoreAsync(...), CancellationToken.None)`; `ct` is checked between steps (never during a migration). Collect built parts in a local `Stack<IAsyncDisposable>`; on failure unwind it.
- Media: `PlatformFactory.CreateMedia`: `var tools = FfmpegTools.Locate(Path.Combine(platform.AppFolder, "ffmpeg"), FfmpegManifest.Embedded)`; a build without a manifest (developer runs) uses test mode only when the `CURIO_FFMPEG_DIR` environment variable names a folder (document this in the code; the shipped app always has a manifest). `video = tools.Status == Ready ? new VideoProbe(tools, new ProcessRunner()) : null`; `fallback` likewise; `marker = new QuarantineMarkers(session.Layout, platform.Files)`; one `DecodeMemoryGate` shared by analyzer, maker and loop maker.
- Scheduler concurrency: the value the M1a import benchmark used (read `ImportThroughputTests`); note it in the code.
- `PauseNotice` comes from `JobScheduler.PauseChanged` (M1a event; Task 7b adds the `store_error` reason); map the reason string unchanged.
- `MaintenanceRunner` steps are built by `LibraryHost` with closures over its parts; `mustYield = () => Scheduler.IsActive(ImportPipeline.JobType) || Volatile.Read(ref _searches) > 0`. The check-slice step passes the runner's `WaitWhileBusyAsync` as `betweenSlices`.
- Tests use real temp libraries (`TempDir`), `FileStore`, a fake clock, a fake sync detector returning a configured hit, `UnsupportedRecycleBin` or the fake from Data tests, the real `MediaAnalyzer` with no ffmpeg. Order is checked with recording wrappers where a seam exists (`onMigrating`, `PlatformServices` fakes, `IProgress`), otherwise with observable effects: a quarantine marker file left in the folder before opening becomes a `quarantined` row and is gone after open; a `.part` staging file from a queued import job survives repair and the job completes after open; a pending move's target missing yields `MovePendingNotice`.

- [ ] **Step 1: Write the failing tests** — `AppSettingsStoreTests`: `Missing_file_loads_defaults`, `Round_trips`, `Corrupt_file_loads_defaults_and_keeps_a_copy`, `Write_is_atomic` (a pre-existing file survives a save that throws mid-write via a read-only temp path). `LibraryHostTests`: `Creates_and_opens`, `Create_over_existing_is_AlreadyExists`, `Open_missing_is_NotALibrary`, `Second_open_is_Locked`, `Too_new_is_TooNew` (set `user_version` high), `Garbage_db_is_Unreadable_and_releases_the_lock`, `Reports_stages_in_order` (`Migrating` only with a pending migration: open an M1a-schema library built from `TestMigrations`), `Quarantine_markers_are_persisted_then_cleared`, `Unreadable_quarantine_folder_does_not_block_open` (Linux: chmod 000; skip on Windows), `Staging_repair_runs_before_jobs_resume`, `Pending_move_failure_becomes_a_notice`, `Sync_folder_hits_become_notices`, `Missing_ffmpeg_becomes_a_notice`, `Dispose_commits_pending_batch_and_job_resumes_next_open`, `Dispose_continues_after_a_failing_step`, `Restore_newest_backup_after_close`. `MaintenanceRunnerTests`: `Waits_start_delay_then_runs_steps_in_order`, `Yields_while_busy`, `Integrity_failure_skips_writing_steps`, `Failing_step_does_not_stop_the_rest`, `Start_twice_runs_once`, `Dispose_cancels_running_step`, `Daily_backup_rotates_to_seven` (host-level test with a fake clock over 9 days).
- [ ] **Step 2: Run** `dotnet test tests/Curio.App.Tests --filter "FullyQualifiedName~AppSettingsStore|FullyQualifiedName~LibraryHost|FullyQualifiedName~MaintenanceRunner"` → FAIL.
- [ ] **Step 3: Implement** per the design.
- [ ] **Step 4: Run** Step 2's command → PASS; `dotnet test --filter "Category!=Performance"` → PASS; `dotnet publish src/Curio.App -c Release -r linux-x64` shows no AOT/trim warnings for the new code (warnings are errors).
- [ ] **Step 5: Commit** — `bash scripts/bd-save.sh && git add .beads/ src/Curio.App tests/Curio.App.Tests && git commit -m "feat(ts-ls3): App host with start-up and shutdown order, maintenance and app settings (ts-ls3)"`, then `bd close ts-ls3`, and push the branch (Windows CI checkpoint).

---

### Task 12: App shell: start and opening pages, library page layout, banners, toasts, dialogs (`ts-ahp.23`)

**Files:**
- Create: `src/Curio.App/Services/IUiServices.cs` (`IDialogService`, `IToastService`, `ToastMessage`, `ToastAction`), `IUiDispatcher.cs` (`IUiDispatcher`, `AvaloniaUiDispatcher`, `UiContext`), `DialogService.cs`, `ToastService.cs`; `src/Curio.App/ViewModels/ShellViewModel.cs`, `StartPageViewModel.cs`, `OpeningPageViewModel.cs`, `LibraryPageViewModel.cs`, `RightPaneViewModel.cs`, `BannerViewModel.cs`, `ToastHostViewModel.cs`, `HostNoticeText.cs` (notice → banner text and actions); `src/Curio.App/Views/StartPage.axaml(.cs)`, `OpeningPage.axaml(.cs)`, `LibraryPage.axaml(.cs)`, `ConfirmDialog.axaml(.cs)`, `ToastHost.axaml(.cs)`
- Modify: `src/Curio.App/App.axaml.cs` (shell, real platform services, demo mode), `src/Curio.App/Views/MainWindow.axaml(.cs)` (hosts `CurrentPage` with `DataTemplate`s; close awaits the host's dispose), `src/Curio.App/ViewModels/NavItem.cs`, `src/Curio.App/Resources/Strings.resx`; delete `MainWindowViewModel.cs` after moving its demo behaviour into `LibraryPageViewModel`
- Test: `tests/Curio.App.Tests/ImmediateUiDispatcher.cs`, `FakeDialogService.cs`, `ShellViewModelTests.cs`, `StartPageViewModelTests.cs`, `BannerTests.cs`, `ToastHostTests.cs`, `ShellSnapshotTests.cs`; update `MainWindowTests.cs` and `GridPerformanceTests.cs` to the new view-models (demo mode keeps the M0 grid benchmark working unchanged)

**Interfaces:**
- Consumes: Task 11b `LibraryHost`, `HostOpenRequest`, `OpenStage`, `OpenFailure`, `LibraryOpenException`, `HostNotice` records, `AppSettingsStore`, `PlatformFactory`, `LibraryHost.RestoreNewestBackupAsync`, `MaintenanceRunner.Start`; M1a `SyncFolderHit`/`SyncHitKind`, `MoveFilesRoot.AbandonPendingAsync`; M0 `FileGrid`/`VirtualizingUniformGrid`, `StartupOptions`.
- Produces (shared interfaces): `IDialogService`, `IToastService`, `ToastMessage`, `ToastAction`, `IUiDispatcher`, `AvaloniaUiDispatcher`, `UiContext`; `ShellViewModel` (`object? CurrentPage`, `ObservableCollection<BannerViewModel> Banners`, `Task OpenLibraryAsync(HostOpenRequest)`, `Task CloseLibraryAsync()`, `Task<bool> RequestCloseAsync()` for the window); `StartPageViewModel`, `OpeningPageViewModel` (`string StageText`), `LibraryPageViewModel` (constructor `(LibraryHost? host, UiContext ui, int demoItemCount = 0)`; `NavItems`, `SelectedView`, `RightPane`, `StatusText`, `ActivityText`, `SidebarCommands` slot list, `Action? FirstPaint` hook that starts `Maintenance`), `RightPaneViewModel` (`RightPaneTab SelectedTab`), `BannerViewModel(string Text, IReadOnlyList<BannerAction> Actions, bool Dismissable, BannerTone Tone)` with `sealed record BannerAction(string Label, Func<Task> Run)` and `enum BannerTone { Info, Warning, Error }`; `LibraryPage.axaml` slots `SidebarCommands`, `SearchSlot`, `GridSlot`, `InspectorSlot`, `JobsSlot`, `ReviewSlot`, `CheckSlot`.

**Acceptance Criteria:**
- With no library remembered, the window shows the start page with "Create library…" and "Open library…"; each picks a folder (`IDialogService.PickFolderAsync`) and opens it through `ShellViewModel.OpenLibraryAsync`. The last library path in `AppSettings` opens automatically at launch; a failed auto-open shows the start page with the error.
- While opening, the opening page shows the current stage ("Opening library…", "Updating the library database. Don't close the app.", "Checking unfinished imports…") and an indeterminate progress bar; there is no Cancel during `Migrating`.
- Each `OpenFailure` has its own sentence on the start page (locked: open in another window or another app instance; too new: made by a newer Curio; not a library; already exists; unreadable with the detail); the remembered path is cleared only for `NotALibrary`.
- The library page lays out: sidebar (header with a "Library" menu button: Close library, Open another library…, Settings… disabled until Task 20; navigation Inbox, All files, Trash; Folders, Smart folders, Downloads shown disabled with the tooltip "Arrives in a later version"), a top bar with the search slot, the banner area, the grid slot, a right pane with tabs Info, Jobs, Review, Check, and a status bar (item count, activity text). Empty slots render nothing.
- Banners from `HostNotice`: sync folder (database = Warning tone, files root = Info tone) with a sentence per `SyncHitKind` and the provider name only inside the sentence for known clients and Cloud Files roots, never "Network" or "Cloud Files" shown as a name; integrity → Error tone with "Restore newest backup…" (confirm → close library → restore → reopen → toast naming the backup; a missing backup shows a sentence instead); move pending → Warning with "Try again" and "Abandon the move" (confirm); backup failed → Warning, dismissable; ffmpeg missing/tampered → Warning, dismissable ("Video thumbnails are off: the bundled video tools are missing or were changed. Reinstall Curio."). Pause notices are Task 14's.
- Toasts appear bottom-right, one at a time in order; a toast without actions hides after 6 s, a toast with actions stays until acted on or closed; toasts never take keyboard focus.
- Closing the window while a library is open cancels the close, awaits `LibraryHost.DisposeAsync` (the window shows "Closing…" in the status bar), then closes; a second close request while disposing is ignored. "Close library" returns to the start page; "Open another library…" closes the current one first.
- `--demo-items N` shows the library page with N placeholder tiles and no library (the M0 grid benchmarks pass unchanged).
- Snapshot tests: start page, start page with an error, opening page (migrating), library page (empty library), library page with a sync-folder banner and a toast. Every new text is in `Strings.resx` and every colour/size comes from `Tokens.axaml` (`LocalizationTests`, `ThemeTokenTests` pass).

**As built (2026-12-21; code written by DeepSeek V4.1 Flash through a tool harness, reviewed by Claude; RAZUMNO chose it over the earlier Qwen version, kept on branch `qwen-task12`):** `ShellViewModel(IUiDispatcher, IDialogService, AppSettingsStore, PlatformServices, IToastService? toasts = null, int? demoItemCount = null)` builds the `UiContext` and has `StartAsync()` (auto-open), `Banners`, `ToastHost`, `NeedsCloseConfirmation` and the test seams `OpenForTests`/`RestoreForTests`; only one open, close or restore runs at a time, and the window waits for all of them before it closes. `ToastService` owns the queue and the 6 s timer; `ToastHostViewModel` shows its `Current`. `HostNoticeText` maps notices to banners (a sentence per `SyncHitKind`; "Network"/"Cloud Files" never appear as names). `LibraryPageViewModel` slots are null properties until later tasks fill them; the `SidebarCommands` slot is a `ContentControl`. The library page has real columns (sidebar, 1, *, 1, inspector); `SidebarWidth`/`InspectorWidth` are now `GridLength` tokens; `Space1..Space6` stay doubles. "Open another library…" asks for the folder first, then closes the current library and opens it (a cancelled picker keeps the library open). After the final review: The start page offers the restore for a damaged database, then the next older backup; restore titles say "a backup" (an unreadable one is passed over). The restored banner has "Locate folder" when the backup had an unfinished move. A close during "Open another" opens none.

**Design:**
- `MainWindow` content: `ContentControl Content="{Binding CurrentPage}"` with `DataTemplate DataType=` entries for the three page view-models (compiled bindings). Banners are part of `LibraryPage` (bound to `ShellViewModel.Banners` through the page view-model) so the start page never shows library banners.
- Host notices arrive on worker threads: `host.Notice += n => ui.Dispatcher.Post(() => AddBanner(n))`, plus `host.StartupNotices` once on `Ready`. Equal notices are not shown twice (same type and payload).
- Close flow in `MainWindow.OnClosing`: if the shell has an open host and is not already closing, `e.Cancel = true`, then `await shell.RequestCloseAsync()` and `Close()` again; never `.Wait()` on the UI thread.
- `DialogService` uses `TopLevel.StorageProvider.OpenFolderPickerAsync`/`OpenFilePickerAsync` (multi-select) and a small `ConfirmDialog` window (`ShowDialog<bool>`); file-system paths come from `IStorageItem.TryGetLocalPath()` (items without a local path are skipped and counted for a toast).
- Demo mode: `LibraryPageViewModel(null, ui, n)` fills the grid slot with the M0 placeholder grid (the existing `FileGrid` setup moved from `MainWindowViewModel`); `GridPerformanceTests` construct it the same way.

- [ ] **Step 1: Write the failing tests** — `StartPageViewModelTests`: `Create_picks_folder_and_opens`, `Open_picks_folder_and_opens`, `Cancelled_picker_does_nothing`, `Shows_text_for_each_open_failure` (theory over `OpenFailure`), `Clears_remembered_path_only_for_not_a_library`. `ShellViewModelTests`: `Auto_opens_last_library`, `Failed_auto_open_shows_start_page_with_error`, `Opening_page_follows_stages`, `Close_library_returns_to_start`, `Request_close_disposes_host_once`, `Open_another_closes_current_first`, `Demo_mode_shows_library_page_without_host`. `BannerTests`: `Sync_banner_text_per_kind` (theory over `SyncHitKind` × `SyncTarget`; asserts "Network" and "Cloud Files" never appear as names), `Integrity_banner_restores_and_reopens` (fake dialogs confirm; real temp library with a backup), `Integrity_banner_without_backup_says_so`, `Move_pending_banner_retry_and_abandon`, `Duplicate_notices_show_once`, `Ffmpeg_banner`. `ToastHostTests`: `Shows_one_at_a_time_in_order`, `Hides_plain_toast_after_6s` (injected delay), `Keeps_toast_with_actions`. `ShellSnapshotTests` (`[AvaloniaFact]`): the five snapshots in the acceptance criteria.
- [ ] **Step 2: Run** `dotnet test tests/Curio.App.Tests --filter "FullyQualifiedName~StartPage|FullyQualifiedName~ShellViewModel|FullyQualifiedName~Banner|FullyQualifiedName~ToastHost|FullyQualifiedName~ShellSnapshot"` → FAIL.
- [ ] **Step 3: Implement** services, view-models, views and strings; move the demo grid; delete `MainWindowViewModel`.
- [ ] **Step 4: Run** Step 2's command → PASS; read the snapshots in `artifacts/snapshots/`; `dotnet test tests/Curio.App.Tests --filter "Category!=Performance"` → PASS; `dotnet test tests/Curio.App.Tests --filter "Category=Performance"` → the M0 grid budgets still pass.
- [ ] **Step 5: Commit** — `bash scripts/bd-save.sh && git add .beads/ src/Curio.App tests/Curio.App.Tests && git commit -m "feat(ts-ahp.23): App shell with start, opening and library pages, banners and toasts (ts-ahp.23)"`

---

### Task 13: Import sources: drag and drop, Add files/folder, Ctrl+V, import options (`ts-ces`)

**Files:**
- Create: `src/Curio.App/Services/FolderWalker.cs`, `ImportSources.cs`, `IClipboardFiles.cs` (+ `AvaloniaClipboardFiles`); `src/Curio.App/ViewModels/ImportCommandsViewModel.cs`, `ImportOptionsViewModel.cs`; `src/Curio.App/Views/ImportCommands.axaml(.cs)`, `ImportOptionsDialog.axaml(.cs)`
- Modify: `src/Curio.App/Services/IUiServices.cs` (`IDialogService.ShowImportOptionsAsync`), `DialogService.cs`, `src/Curio.App/Services/AppSettings.cs` (nothing new: `DeleteOriginals` exists), `ViewModels/LibraryPageViewModel.cs` (`Import` child, drop handling), `Views/LibraryPage.axaml(.cs)` (drop target, key bindings), `Resources/Strings.resx`
- Test: `tests/Curio.App.Tests/FolderWalkerTests.cs`, `ImportSourcesTests.cs`, `ImportOptionsViewModelTests.cs`, `ImportCommandsTests.cs`, `FakeClipboardFiles.cs`; extend `FakeDialogService`

**Interfaces:**
- Consumes: Task 12 `LibraryPageViewModel`, `UiContext`, `IDialogService`, `IToastService`; Task 11b `LibraryHost` (`Scheduler`, `Jobs`, `Session`, `RecycleBin`), `AppSettingsStore`; Task 7a `JobStore.NextBatchIdAsync`, `RecycleVolumeState`, `IRecycleBin.ProbeVolume`; M1a `ImportJobPayload`, `JobJson`, `ImportPipeline.JobType`, `JobScheduler.EnqueueManyAsync(type, payloads, priority, batchId)`, `LibraryPaths.Normalize`, `WindowsPathRules`.
- Produces: `static class FolderWalker { static IEnumerable<string> Enumerate(string root, IReadOnlyList<string> excluded, Action<string> unreadable, CancellationToken ct); }`; `sealed record ImportScan(IReadOnlyList<string> Files, int InsideLibrary, int UnreadableFolders, IReadOnlyDictionary<RecycleVolumeState, int> VolumeStates)`; `sealed class ImportSources(LibraryHost host) { Task<ImportScan> ScanAsync(IReadOnlyList<string> paths, IProgress<int> found, CancellationToken ct); Task<long> EnqueueAsync(ImportScan scan, bool deleteOriginals); }`; `interface IClipboardFiles { Task<IReadOnlyList<string>> GetFilesAsync(); }`; `ImportCommandsViewModel` (`AddFilesCommand`, `AddFolderCommand`, `PasteCommand`, `Task ImportPathsAsync(IReadOnlyList<string> paths)`); `ImportOptionsViewModel` (`int FoundCount`, `bool Scanning`, `bool DeleteOriginals`, `IReadOnlyList<string> VolumeNotes`, `bool CanImport`); `IDialogService.ShowImportOptionsAsync(ImportOptionsViewModel vm) : Task<bool>`.

**Acceptance Criteria:**
- Entry points: drop files and folders (mixed) onto the window (the grid area shows a drop highlight while dragging files over it), "Add files…" (multi-select picker, Ctrl+O), "Add folder…" (folder picker, Ctrl+Shift+O), and Ctrl+V with files on the clipboard (Ctrl+V while the search box has focus pastes text as usual). With no library open, none of them is offered.
- `FolderWalker` recurses depth-first in name order; skips entries with the Hidden or System attribute (and, on Linux, names starting with `.`); never follows or returns a link (file or folder; changed after the final review: a link is a symbolic link, junction, mount point or other name-surrogate reparse point, `Curio.Core.Files.Links`; a OneDrive or other Cloud Files placeholder is an ordinary file or folder, and the dialog counts the links left alone); skips any folder in `excluded` (the library folder and the files root, compared after `LibraryPaths.Normalize`); reports an unreadable folder through `unreadable` and continues; stops promptly on cancellation.
- `ImportSources.ScanAsync` runs off the UI thread, expands folders, keeps files as given (a dropped symlink file is refused like the walker's), drops duplicates (same normalized path), counts and drops paths inside the library folder or files root, and counts `ProbeVolume` states per distinct volume root of the files found.
- Before every import the options dialog opens at once: a live "Scanning… N files" count, then "N files"; the checkbox "Send originals to the Recycle Bin after import" (initial value and saved value = `AppSettings.DeleteOriginals`); one note per volume state other than `Available` found ("Some files are on a drive without a Recycle Bin; those originals stay where they are." / "… the Recycle Bin is turned off …" / "… could not check the Recycle Bin …"), shown only while the checkbox is ticked; Import (default button, Enter; disabled while scanning or when 0 files) and Cancel (Esc; cancels the scan). Unreadable folders and files inside the library show as a line ("2 folders could not be read", "3 files are already inside the library folder").
- Import enqueues one batch: `NextBatchIdAsync()`, then `EnqueueManyAsync(ImportPipeline.JobType, payloads, batchId: id)` with `ImportJobPayload(path, Path.GetFileName(path), deleteOriginals)` serialized with `JobJson`. The right pane switches to the Jobs tab.
- Paths from pickers and drops without a local path are skipped and a toast says how many.

**As built:** `UiContext` has an init property `Clipboard` (`IClipboardFiles`); `ShellViewModel` a trailing optional `IClipboardFiles? clipboard`. `IDialogService.PickFilesAsync` returns "" for an item without a local path; `ImportCommandsViewModel` counts and toasts those. `ImportOptionsViewModel(AppSettingsStore)` saves the checkbox only in `Remember()` after Import, and that value goes into the payloads. `ShellViewModel.CloseHostAsync` calls `Import.CloseAsync()` (cancels an open dialog, turns the entry points off, lets a batch being enqueued finish) before the host is disposed: later children that hold host work do the same there. The scan also resolves links above a given path and excludes a pending move's folders. After the final review: The dialog says how many links were left alone; only name-surrogate reparse points are links, so OneDrive files are imported.

**Design:**
- Attributes: `File.GetAttributes`/`FileSystemInfo.Attributes`; a link is `Links.IsLink(path, attributes)` (name-surrogate reparse tag; was any `ReparsePoint` before the final review). Use `new DirectoryInfo(dir).EnumerateFileSystemInfos()` with `EnumerationOptions { RecurseSubdirectories = false, IgnoreInaccessible = false, AttributesToSkip = 0, ReturnSpecialDirectories = false }`, catching `UnauthorizedAccessException`/`IOException`/`DirectoryNotFoundException` per folder.
- Volume probe: `Path.GetPathRoot(path)` groups files; probe once per root with `host.RecycleBin.ProbeVolume(root)`.
- Drag and drop and the clipboard use Avalonia 12's data-transfer API (read the XML docs in the Avalonia 12.2.1 package for the file format and `TryGetLocalPath`); keep the Avalonia types inside `LibraryPage.axaml.cs` and `AvaloniaClipboardFiles` so view-models stay testable.
- The dialog's view-model receives scan progress through `IProgress<int>` created on the UI thread (`Progress<T>` captures the dispatcher context); the scan's `CancellationTokenSource` is cancelled on Cancel or close.

- [ ] **Step 1: Write the failing tests** — `FolderWalkerTests`: `Recurses_in_name_order`, `Skips_hidden_and_dot_entries`, `Skips_system_entries` (Windows only), `Does_not_follow_symlinks` (Linux `File.CreateSymbolicLink`/`Directory.CreateSymbolicLink`; skip when creation throws), `Skips_excluded_folders`, `Reports_unreadable_folder_and_continues` (Linux chmod 000; skip on Windows), `Stops_on_cancel`. `ImportSourcesTests` (temp library through `LibraryHost`): `Mixed_files_and_folders_expand`, `Duplicates_dropped`, `Paths_inside_library_are_counted_and_dropped`, `Volume_states_counted_per_root` (fake recycle bin), `Enqueue_makes_one_batch_with_payloads`. `ImportOptionsViewModelTests`: `Remembers_delete_originals`, `Notes_only_when_ticked_and_state_not_available`, `Import_disabled_while_scanning_or_empty`, `Cancel_cancels_scan`. `ImportCommandsTests`: `Add_files_opens_dialog_and_enqueues`, `Add_folder_scans_recursively`, `Paste_with_files_imports`, `Paste_without_files_does_nothing`, `Picker_items_without_local_path_toast`, `Drop_enqueues_one_batch` (`[AvaloniaFact]`: raise a drop on the page with a fake data transfer if Avalonia 12 allows constructing one; otherwise call the page's drop handler method directly).
- [ ] **Step 2: Run** `dotnet test tests/Curio.App.Tests --filter "FullyQualifiedName~FolderWalker|FullyQualifiedName~ImportSources|FullyQualifiedName~ImportOptions|FullyQualifiedName~ImportCommands"` → FAIL.
- [ ] **Step 3: Implement**; add the dialog and the sidebar buttons ("Add files…", "Add folder…") to the `SidebarCommands` slot.
- [ ] **Step 4: Run** Step 2's command → PASS; App tests without Performance → PASS; snapshot `import-options-dialog` read and checked.
- [ ] **Step 5: Commit** — `bash scripts/bd-save.sh && git add .beads/ src/Curio.App tests/Curio.App.Tests && git commit -m "feat(ts-ces): import by drag and drop, Add files/folder, Ctrl+V and the import options dialog (ts-ces)"`

---

### Task 14: Jobs panel, batch reports, summary toast, pause banners (`ts-ahp.24`)

**Files:**
- Create: `src/Curio.App/ViewModels/JobsViewModel.cs`, `BatchViewModel.cs`, `ImportReportText.cs`, `ReasonText.cs` (reason code → sentence); `src/Curio.App/Views/JobsPanel.axaml(.cs)`
- Modify: `ViewModels/LibraryPageViewModel.cs` (`Jobs` child, status bar activity), `ViewModels/HostNoticeText.cs` (pause banners), `Views/LibraryPage.axaml` (`JobsSlot`), `Resources/Strings.resx`
- Test: `tests/Curio.App.Tests/JobsViewModelTests.cs`, `ImportReportTextTests.cs`, `ReasonTextTests.cs`, `PauseBannerTests.cs`, `JobsSnapshotTests.cs`

**Interfaces:**
- Consumes: Task 7a `ImportJobResult.FromJob`, `ImportReport.Build`, `ImportReportLine`, `ImportReasons` (all codes), `OriginalAction` values, `JobStore.ListBatchAsync/ListOpenBatchIdsAsync/DeleteBatchAsync`; Task 7b pause reasons (`store_error`); M1a `JobScheduler.StateChanged`, `PauseChanged`, `Cancel(long id)`, `Resume(string type)`, `IsPaused`; Task 12 banners and toasts; Task 13 (batches exist).
- Produces: `JobsViewModel` (`ObservableCollection<BatchViewModel> Batches`, `string? ActivityText`, `event Action<long>? BatchFinished`); `BatchViewModel` (`long BatchId`, `int Done`, `int Total`, `bool Finished`, `ImportReport? Report`, `IReadOnlyList<string> Headline`, `IReadOnlyList<string> KeptLines`, `IReadOnlyList<ReportProblemRow> Problems`, `CancelCommand`, `DismissCommand`); `static class ImportReportText { static IReadOnlyList<string> Headline(ImportReport r); static IReadOnlyList<string> Originals(ImportReport r); static string Toast(ImportReport r); }`; `static class ReasonText { static string For(string kind, string? reason); }`; `ReportProblemRow(string Name, string Text, bool CanReview)`.

**Acceptance Criteria:**
- At open, the panel lists every batch from `ListOpenBatchIdsAsync` (finished ones with their report); new batches appear when enqueued. A running batch shows "34 of 120" with a progress bar and Cancel (cancels its queued and running jobs; finished jobs keep their results).
- Progress reaches the UI at most 10 times per second however fast jobs finish (`StateChanged` is coalesced on a 100 ms timer); the final state is always shown.
- A finished batch shows its report: headline counts per outcome ("Imported 120", "3 already in the library", "2 held for review", "1 failed", …), then one line per kept-original reason with its own text (user decision 3): no Recycle Bin on the drive, Recycle Bin turned off, too big for the Recycle Bin, could not check the Recycle Bin's size, recycling failed, library copy in the Trash, library copy missing, changed after copying, inside the library folder; "Sent N originals to the Recycle Bin" for recycled ones; `DeletedPermanently` shows as "N originals were deleted permanently. This should not happen; please report it." and is never counted as kept. Then an expandable list of problem files (sanitized name; reason in words; held items have a "Review" link that opens the Review tab).
- Every reason code in `ImportReasons.All` and every `OriginalAction` value has its own `Strings.resx` text (a test enumerates them; no fallback text is used for a known code). Unknown codes show a generic sentence with the code.
- Dismiss calls `DeleteBatchAsync` and removes the batch; failed jobs stay in the store until then (spec §4).
- When a batch finishes, a toast shows `ImportReportText.Toast` ("Imported 120 · 3 already in the library · 2 held for review") with "Show report" (opens the Jobs tab and expands the batch).
- Pause banners: `disk_full` → "The disk is full. Imports are paused; staged files are kept." + Resume; `store_error` → "Imports are paused: the library database could not be written." + Resume; `files_root_unavailable` → handled by Task 21 (no duplicate banner). The banner goes when the type is resumed (by the button or by the scheduler).
- Status bar activity: "Importing 34 of 120…" summed over running batches; empty when idle.
- Snapshot `jobs-panel-report` of a finished batch with kept originals and problems.

**As built:** `JobsViewModel` counts from the store (`JobStore.CountBatchAsync`); `Scheduler.StateChanged` only marks it dirty and a worker reads at most every 100 ms. `ImportSources.EnqueueAsync` takes an optional callback and `JobsViewModel.TrackEnqueue` keeps a batch unfinished until all slices are in. `HostNoticeActions` gained `ResumeJobs`; pause notices bypass the shown-once set and are checked against `Scheduler.IsPaused`; pause banners cover the import type only (Task 20 adds a rebuild type). The panel is closed in `ShellViewModel.CloseHostAsync` like `Import`. File names use `Path.GetFileName` and details are raw exception messages until Task 17 sanitizes them.

**Design:**
- Counting: per batch keep a dictionary job id → state; `StateChanged(id, state, outcome)` updates it (map ids to batches with `ListBatchAsync` when a new batch appears, and by `JobRecord.BatchId` from enqueue results). Mark the batch dirty; a `DispatcherTimer`-like 100 ms tick (through `IUiDispatcher` plus a `PeriodicTimer` on a worker) pushes dirty batches to the UI.
- When a batch's jobs are all done/failed/cancelled: load `ListBatchAsync` off the UI thread, `ImportReport.Build(jobs.Select(j => (payload.SourcePath, ImportJobResult.FromJob(j))))`, then post.
- Report lines use `DisplayText.SanitizeName` if Task 17 has landed; until then `Path.GetFileName` (Task 17 replaces it and its test asserts the report too).

- [ ] **Step 1: Write the failing tests** — `ReasonTextTests`: `Every_reason_code_has_text` (iterate `ImportReasons.All`; assert the resx key exists and is not the generic one), `Unknown_code_uses_generic_text`. `ImportReportTextTests`: `Headline_counts_per_kind`, `Kept_originals_one_line_per_reason` (theory over every `OriginalAction`), `Deleted_permanently_is_never_kept`, `Toast_text`. `JobsViewModelTests` (temp library + real scheduler with a fake import handler that returns `ImportJobResult` JSON): `Lists_open_batches_at_open`, `Progress_is_throttled` (1,000 instant jobs → ≤ 12 UI posts recorded by a counting dispatcher), `Cancel_cancels_queued_jobs`, `Finished_batch_has_report_and_toast`, `Dismiss_deletes_batch`, `Activity_text_sums_running_batches`. `PauseBannerTests`: `Disk_full_banner_resumes`, `Store_error_banner_resumes`, `Banner_goes_when_resumed_elsewhere`. `JobsSnapshotTests`: `jobs-panel-report`.
- [ ] **Step 2: Run** `dotnet test tests/Curio.App.Tests --filter "FullyQualifiedName~Jobs|FullyQualifiedName~ReportText|FullyQualifiedName~ReasonText|FullyQualifiedName~PauseBanner"` → FAIL.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run** Step 2's command → PASS; App tests without Performance → PASS; read the snapshot.
- [ ] **Step 5: Commit** — `bash scripts/bd-save.sh && git add .beads/ src/Curio.App tests/Curio.App.Tests && git commit -m "feat(ts-ahp.24): Jobs panel with batch reports, summary toast and pause banners (ts-ahp.24)"`

---

### Task 15: Search bar, result streaming, views, grid reset (`ts-qkr`; closes `ts-ahp.1`)

**Files:**
- Create: `src/Curio.App/ViewModels/SearchBarViewModel.cs`, `ChipViewModel.cs`, `GridViewModel.cs`, `ResultList.cs`, `FileTile.cs`; `src/Curio.App/Views/SearchBar.axaml(.cs)`, `ResultsGrid.axaml(.cs)`
- Modify: `ViewModels/LibraryPageViewModel.cs` (`Search`, `Grid`; view selection → `LibraryView`; first paint → `Maintenance.Start()`), `Views/LibraryPage.axaml` (`SearchSlot`, `GridSlot`), `src/Curio.App/Controls/VirtualizingUniformGrid.cs` (only if the Reset test shows it keeps a stale End), `Resources/Strings.resx`
- Test: `tests/Curio.App.Tests/SearchBarViewModelTests.cs`, `ResultListTests.cs`, `GridViewModelTests.cs`, `GridResetTests.cs`, `SearchSnapshotTests.cs`

**Interfaces:**
- Consumes: Tasks 9–10 (`SearchParser.Parse(text, now, zone)`, `ParseResult`, `SearchErrors`, `ISearchEngine`, `SearchRequest`, `SortOrder`, `LibraryView`, `DeletedHashNotice`), Task 11b (`LibraryHost.Search`, `Maintenance.SearchStarted/SearchEnded/Start`), Task 12 page and dispatcher; M0 `VirtualizingUniformGrid`, `FileGrid`.
- Produces: `SearchBarViewModel` (`string Text`, `ObservableCollection<ChipViewModel> Chips`, `string? Hint`, `IReadOnlyList<string> DeletedMessages`, `SortKey Sort`, `bool Descending`, `event Action<SearchRequest>? SearchRequested`, `void SubmitNow()`); `ChipViewModel(string Text, string? ErrorText)`; `ResultList : IReadOnlyList<FileTile>, IList, INotifyCollectionChanged` (`void Reset()`, `void Append(long[] ids)`, `long IdAt(int index)`, `int Count`); `FileTile` (`long Id`, observable `Thumbnail`, `Badge`, `State` filled by Task 16); `GridViewModel(LibraryHost host, UiContext ui)` (`ResultList Items`, `string CountText`, `Task RunAsync(SearchRequest request)`, `event Action? FirstPaint`).

**Acceptance Criteria:**
- Typing parses at once (chips update on every change) and searches 250 ms after the last keystroke; Enter, a sort change or a view change searches at once. A query with an error chip does not search: the chip shows its error text (one `Strings.resx` sentence per `SearchErrors` code) as a tooltip and in the hint line. A bare word shows "Tag search arrives in M2; use name: to search file names" and searches (matching nothing for that term).
- A hash predicate whose hash was deleted or skipped shows "You deleted this file on <local date>" / "You skipped this file on <local date>" (without a date when unknown) under the bar.
- Sort picker: Imported, Size, Resolution, Duration; ascending or descending; default Imported, newest first.
- Sidebar Inbox, All files and Trash map to `LibraryView`; switching keeps the query.
- A new search raises one `Reset` on `ResultList` and scrolls the grid to the top, so a remembered End position is forgotten (`ts-ahp.1`); each streamed chunk raises one `Add` with its index range; the previous stream is cancelled before the new one starts; tiles for an id are the same `FileTile` instance while realized.
- The status bar shows "1,234 files…" while streaming and "1,234 files" when done (current culture grouping).
- The first chunk paints without waiting for the rest; the first grid paint after a library opens calls `Maintenance.Start()` once. `SearchStarted`/`SearchEnded` bracket every stream, also when cancelled or failed.
- A search that throws (SQLite error) shows "Search failed: <message>" in the hint line and leaves the grid empty; it does not crash.
- Snapshot `search-bar-chips` with a valid chip, an error chip and the bare-word hint.

**As built:** `ResultsGrid` scrolls to the top on a reset (`ts-ahp.1`; `VirtualizingUniformGrid` unchanged). `Maintenance.Start` has one caller, the grid's first layout. A view or sort change while the box holds an error runs the last valid query in the new view. The grid is closed (stream cancelled and awaited) in `ShellViewModel.CloseHostAsync`. Avalonia's selection-changed event copies the whole selection, so Ctrl+A creates every tile (100,000 tiles: 122 ms).

**Design:**
- `ResultList` holds `long[] _ids` (grow ×2) and `int _count`; `FileTile` instances live in a `Dictionary<long, FileTile>` that Task 16 trims when containers are cleared; the indexer creates on demand. Raise `NotifyCollectionChangedEventArgs(Reset)` and `Add` with `(IList newItems, int startIndex)` where `newItems` is a lightweight `IList` view over the appended range (not materialized tiles).
- `GridViewModel.RunAsync`: cancel + await the previous run; `Items.Reset()`; `host.Maintenance.SearchStarted()`; `await foreach (var chunk in host.Search.StreamIdsAsync(req, ct).WithCancellation(ct))` on a worker (`Task.Run`), posting `Items.Append(chunk)` through the dispatcher; `finally SearchEnded()`. Deleted notices: `DeletedHashesAsync` in parallel, posted to the bar.
- Debounce with a `CancellationTokenSource` per keystroke and `Task.Delay(250, ct)` (injectable delay for tests).
- Grid reset regression test: follow `VirtualizingUniformGridResizeTests`: fill 10,000 items, press End, then `Reset` with 50 items, then resize; the first visible index is 0 and no exception is thrown. If it fails, fix `VirtualizingUniformGrid` (forget the anchored End on Reset) and close `ts-ahp.1` with this commit.

- [ ] **Step 1: Write the failing tests** — `SearchBarViewModelTests`: `Chips_follow_text`, `Debounces_250ms` (injected delay), `Enter_searches_at_once`, `Error_chip_blocks_search` (theory over every `SearchErrors` code: text exists in resx), `Bare_word_hint`, `Deleted_and_skipped_messages`, `Sort_change_searches`. `ResultListTests`: `Reset_then_append_raises_events_in_order`, `Same_tile_instance_for_same_id`, `Append_event_has_start_index`. `GridViewModelTests` (temp library seeded with Data's `SearchSeed`-style inserts through SQL): `First_chunk_posts_before_stream_ends`, `New_search_cancels_previous`, `Count_text_while_streaming_and_done`, `Search_hooks_bracket_stream` (also on cancel), `Search_failure_shows_message`, `View_switch_searches`, `First_paint_starts_maintenance_once`. `GridResetTests` (`[AvaloniaFact]`): `Reset_after_End_scrolls_to_top` (`ts-ahp.1`). `SearchSnapshotTests`: `search-bar-chips`.
- [ ] **Step 2: Run** `dotnet test tests/Curio.App.Tests --filter "FullyQualifiedName~SearchBar|FullyQualifiedName~ResultList|FullyQualifiedName~GridViewModel|FullyQualifiedName~GridReset|FullyQualifiedName~SearchSnapshot"` → FAIL.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run** Step 2's command → PASS; App tests without Performance → PASS; `Category=Performance` grid budgets still pass; read the snapshot.
- [ ] **Step 5: Commit** — `bash scripts/bd-save.sh && git add .beads/ src/Curio.App tests/Curio.App.Tests && git commit -m "feat(ts-qkr): search bar, streamed results, views and grid reset (ts-qkr, ts-ahp.1)"`, then `bd close ts-qkr ts-ahp.1`.

---

### Task 16: Tiles: visible-range loading, thumbnail memory cache, badges, Del and restore (`ts-ahp.25`)

**Files:**
- Create: `src/Curio.Data/Queries/FileQueries.cs` (`TileInfo`, `GetTilesAsync`), `src/Curio.App/Services/TileLoader.cs`, `ThumbnailMemoryCache.cs`, `src/Curio.App/ViewModels/TileBadges.cs`, `TileCommands.cs` (trash, restore, undo)
- Modify: `src/Curio.App/ViewModels/FileTile.cs` (thumbnail, badge, state, placeholder kind), `GridViewModel.cs` (selection, commands, removal of trashed/restored ids), `ResultList.cs` (`RemoveIds`), `src/Curio.App/Views/ResultsGrid.axaml(.cs)` (tile template, `ContainerPrepared`/`ContainerClearing` hooks, context menu, key bindings), `Resources/Strings.resx`, `Themes/Tokens.axaml` (badge colours/sizes if missing)
- Test: `tests/Curio.Data.Tests/FileQueriesTests.cs`, `tests/Curio.App.Tests/TileLoaderTests.cs`, `ThumbnailMemoryCacheTests.cs`, `TileBadgesTests.cs`, `TileCommandsTests.cs`, `GridSnapshotTests.cs`

**Interfaces:**
- Consumes: Task 4 `ThumbnailService.GetAsync(fileId, kind, ct)`, `ThumbKind`; Task 15 `GridViewModel`, `ResultList`, `FileTile`; Task 11b `LibraryHost.Trash`, `Thumbs`; M1a `TrashService.TrashAsync/RestoreAsync`, `LibraryBusyException`, `DecodeState`.
- Produces: `sealed record TileInfo(long Id, string Mime, string Ext, int? Width, int? Height, long? DurationMs, int? FrameCount, DecodeState State, string Status)`; `static Task<IReadOnlyList<TileInfo>> FileQueries.GetTilesAsync(SqliteDatabase db, IReadOnlyList<long> ids, CancellationToken ct)`; `TileLoader(LibraryHost host, ThumbnailMemoryCache cache, IUiDispatcher ui)` with `void Realized(FileTile tile)`, `void Cleared(FileTile tile)`, `int TilePixelSize { set; }`; `ThumbnailMemoryCache(long capBytes)` with `Bitmap? TryGet(ThumbCacheKey key)`, `void Add(ThumbCacheKey key, Bitmap bitmap)`, `void Pin(ThumbCacheKey)`/`Unpin`; `sealed record ThumbCacheKey(long FileId, ThumbKind Kind)`; `static class TileBadges { static string? For(TileInfo t); }`; `FileTile` gains `TileInfo? Info`, `Bitmap? Thumbnail`, `string? Badge`, `TilePlaceholder Placeholder` (`enum TilePlaceholder { None, Image, Video, Animation, Vector, Other, Unsupported, Quarantined }`).

**Acceptance Criteria:**
- `GetTilesAsync` returns rows for the given ids in one statement per ≤ 500 ids (`id IN (…)` with bound parameters), in the order asked, skipping ids that no longer exist.
- Realized tiles request their info in batches (≤ 200 ids, collected for one UI frame, then one query off the UI thread) and their thumbnail: `T256` while the tile is ≤ 256 px on screen (device pixels), `T768` above. WebP bytes are decoded to an Avalonia `Bitmap` off the UI thread. A tile cleared before its load finishes cancels that load and never receives its result.
- `ThumbnailMemoryCache` evicts least-recently-used entries once decoded bytes (width × height × 4) exceed the cap (default 128 MB); a bitmap shown by a realized tile (pinned) is never disposed; an evicted unpinned bitmap is disposed.
- Badges (spec §10): videos show their duration (`m:ss`, `h:mm:ss` from one hour); animations show "GIF" for GIFs and "Animated" otherwise; `unsupported` files show the uppercase extension; `quarantined` files show a warning glyph from the icon font/geometry tokens and the tooltip "This file crashed the image decoder; it is not opened again"; a file with no thumbnail shows its type placeholder.
- Del in Inbox and All files moves the selected files to the Trash (one `TrashAsync` each, off the UI thread), removes their tiles, and moves focus to the next tile (or the previous at the end); a toast "Moved N files to the Trash" offers Undo (restores them; Ctrl+Z does the same while the toast shows). `LibraryBusyException` shows the toast "The library is moving its files; try again when it finishes" and nothing changes.
- In the Trash view, Del does nothing; "Restore" (context menu, a button in the Trash view's bar, Ctrl+R) restores the selection and removes the tiles. The context menu has "Move to Trash" or "Restore" by view (Task 24 adds "Make a thumbnail…").
- Scrolling through 100,000 tiles keeps the M0 grid budgets (frame time measured by the existing performance tests with tiles bound to a fake loader that answers from memory).
- Snapshot `grid-thumbnails` of a temp library with real imported images, a video (fake probe), an animation, an unsupported file and a quarantined file.

**As built:** The tile is one self-drawing control, `src/Curio.App/Controls/TileView.cs` (a XAML template missed the page budget). `IToastTracker` (`IsPending`, `Withdraw`) sits beside `IToastService`; a newer Del's Undo toast replaces the older one and Ctrl+Z works while it waits. `ResultList` holds tiles weakly. Controller's addition: F5 re-runs the search, and a finished import with a new file re-runs it when the grid is empty or at the top with nothing selected.

**Design:**
- Hook realization with `ListBox.ContainerPrepared`/`ContainerClearing` (Avalonia 12 names; check the XML docs) in `ResultsGrid.axaml.cs`, calling `TileLoader.Realized/Cleared` with the container's `DataContext` tile.
- `TileLoader` keeps a pending-info set flushed by `IUiDispatcher.Post` once per frame (or a 16 ms timer), a `CancellationTokenSource` per tile id, and a 4-wide `SemaphoreSlim` for thumbnail loads. Decoding: `using var ms = new MemoryStream(webp); new Bitmap(ms)` on a worker (Avalonia's Skia decoder reads WebP); for `T768` on small screens use `Bitmap.DecodeToWidth` to the tile's pixel width.
- `ThumbnailMemoryCache`: `LinkedList` + `Dictionary` under a lock; pin counts per key; dispose on the UI thread through the dispatcher.
- Trashing many files: run sequentially on one worker, collecting successes; remove tiles with one `ResultList.RemoveIds(ids)` (raises `Remove` per contiguous run, or one `Reset` above 1,000 removals keeping the scroll position).

- [ ] **Step 1: Write the failing tests** — `FileQueriesTests`: `Returns_rows_in_requested_order`, `Skips_missing_ids`, `Chunks_over_500_ids`. `TileLoaderTests` (fake thumbnail source through a small `ITileSource` seam over `ThumbnailService` + `FileQueries`): `Batches_info_requests`, `Chooses_kind_by_tile_size`, `Cleared_tile_cancels_and_ignores_late_result`, `Decodes_off_ui_thread` (records the thread). `ThumbnailMemoryCacheTests`: `Evicts_lru_over_cap`, `Pinned_bitmap_not_disposed`, `Evicted_unpinned_disposed`. `TileBadgesTests`: theory over durations (59 s, 61 s, 3,600 s), GIF vs WebP animation, unsupported, quarantined, plain image (null). `TileCommandsTests` (temp library): `Del_trashes_selection_and_moves_focus`, `Undo_restores`, `Busy_library_shows_toast`, `Trash_view_restore`, `Del_in_trash_view_does_nothing`. `GridSnapshotTests`: `grid-thumbnails`.
- [ ] **Step 2: Run** `dotnet test --filter "FullyQualifiedName~FileQueries|FullyQualifiedName~TileLoader|FullyQualifiedName~ThumbnailMemoryCache|FullyQualifiedName~TileBadges|FullyQualifiedName~TileCommands|FullyQualifiedName~GridSnapshot"` → FAIL.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run** Step 2's command → PASS; full suite without Performance → PASS; `dotnet test tests/Curio.App.Tests --filter "Category=Performance"` → grid budgets pass; read the snapshot.
- [ ] **Step 5: Commit** — `bash scripts/bd-save.sh && git add .beads/ src/Curio.Data/Queries src/Curio.App tests && git commit -m "feat(ts-ahp.25): grid tiles with thumbnails, badges, memory cache, trash and restore (ts-ahp.25)"`, then push the branch (Windows CI checkpoint).

---

### Task 17: Inspector (`ts-5ij`)

**Files:**
- Create: `src/Curio.Core/Text/DisplayText.cs`, `src/Curio.App/ViewModels/InspectorViewModel.cs`, `src/Curio.App/Views/InspectorPanel.axaml(.cs)`
- Modify: `src/Curio.Data/Queries/FileQueries.cs` (`FileDetails`, `GetDetailsAsync`), `src/Curio.App/ViewModels/LibraryPageViewModel.cs` (`RightPane.Inspector`, focus/selection wiring), `ViewModels/BatchViewModel.cs` and `ImportReportText.cs` (sanitized names), `Views/LibraryPage.axaml` (`InspectorSlot`), `Resources/Strings.resx`
- Test: `tests/Curio.Core.Tests/DisplayTextTests.cs`, `tests/Curio.Data.Tests/FileQueriesTests.cs`, `tests/Curio.App.Tests/InspectorViewModelTests.cs`, `InspectorSnapshotTests.cs`, `ImportReportTextTests.cs` (sanitized name case)

**Interfaces:**
- Consumes: Task 16 `FileQueries`, grid selection and focus (`GridViewModel.FocusedId`, `SelectedIds` — add them in this task if Task 16 did not); M1a schema (`files`, `file_names`, `known_hashes`).
- Produces: `static class DisplayText { static string SanitizeName(string name); static (string Stem, string Extension) SplitName(string sanitized); }`; `sealed record FileName(string Name, string Source, long FirstSeenMs)`; `sealed record FileHashRow(string Algo, string Hex, string Status, bool IsReplacement)`; `sealed record FileDetails(long Id, string Mime, string Ext, long Size, int? Width, int? Height, long? DurationMs, int? FrameCount, bool? HasAudio, long ImportedAt, long ModifiedAt, string Status, DecodeState DecodeState, IReadOnlyList<FileName> Names, IReadOnlyList<FileHashRow> KnownHashes)`; `static Task<FileDetails?> FileQueries.GetDetailsAsync(SqliteDatabase db, long id, CancellationToken ct)`; `InspectorViewModel(LibraryHost host, UiContext ui)` with `void Show(IReadOnlyList<long> selected, long? focused)`.

**Acceptance Criteria:**
- `SanitizeName` removes C0 and C1 control characters, U+202A–U+202E, U+2066–U+2069, U+200E and U+200F; a name that is only such characters becomes "(no name)" (from `Strings.resx` through the App; Core returns an empty string and the App substitutes). `SplitName` splits at the last dot that is not the first character.
- `GetDetailsAsync` returns the file's columns, every arrival name (oldest first), and every `known_hashes` row with `file_id = id` (its own and same-pixels hashes) or `replaced_by_file_id = id` (`IsReplacement = true`).
- The inspector shows for the focused file: type (format and kind), dimensions, size (KB/MB/GB with one decimal, current culture), duration, frame count, audio yes/no, imported and modified in local time, status (Inbox, Archived, In Trash), decode state explained (unsupported: "Curio can't show this format yet"; quarantined: "This file crashed the image decoder; it is not opened again"), every arrival name sanitized with the real extension shown separately when it differs from the name's, and every known hash as algorithm, short hex (first 12 characters with the full value in a tooltip) and status in words, each with a copy button (copies the full hex to the clipboard).
- Several selected → "N files selected" and their total size; nothing selected → the empty text. Loads run off the UI thread; a newer focus cancels an older load and a late result never shows.
- Batch report problem rows show sanitized names (a name with U+202E shows without it).
- Snapshot `inspector-file` with a name containing U+202E and two known hashes.

**As built:** `DisplayText` (Core) also strips DEL, U+061C and U+2028/2029; the App shows arrival names through `NameText.Of` (`ViewModels/NameText.cs`), which adds "(no name)". `FileQueries.GetTotalSizeAsync` totals a selection. `InspectorViewModel.Show(selected, focused)` ignores `focused`: one selected file is shown, none shows the empty text; there is no `GridViewModel.FocusedId`. The real extension reads "Stored as .png".

**Design:**
- Copy uses `TopLevel.Clipboard` through a small `IClipboardText` seam next to Task 13's `IClipboardFiles`.
- Hash status words: in_library "This file", same_pixels "Same pixels, not kept", replaced "Replaced by this file", deleted/ignored never appear for a live file (they have no `file_id` after trash purge) but get text anyway.

- [ ] **Step 1: Write the failing tests** — `DisplayTextTests`: theory over each stripped range (first, last and one middle code point), `Only_controls_becomes_empty`, `Split_name_cases` (`.hidden`, `a.b.c`, `noext`, `trailing.`). `FileQueriesTests`: `Details_include_names_and_hashes`, `Details_include_replacement_rows`, `Missing_id_is_null`. `InspectorViewModelTests`: `Formats_sizes_and_durations`, `Local_times`, `Multi_selection_total`, `Stale_load_is_ignored`, `Decode_state_texts`, `Copy_hash_copies_full_hex`. `ImportReportTextTests`: `Problem_names_are_sanitized`. `InspectorSnapshotTests`: `inspector-file`.
- [ ] **Step 2: Run** `dotnet test --filter "FullyQualifiedName~DisplayText|FullyQualifiedName~FileQueries|FullyQualifiedName~Inspector|FullyQualifiedName~ImportReportText"` → FAIL.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run** Step 2's command → PASS; full suite without Performance → PASS; read the snapshot.
- [ ] **Step 5: Commit** — `bash scripts/bd-save.sh && git add .beads/ src tests && git commit -m "feat(ts-5ij): inspector with arrival names and known hashes; sanitized display names (ts-5ij)"`

---

### Task 18: Import review panel and the in-Trash prompt (`ts-ahp.13`)

**Files:**
- Create: `src/Curio.App/ViewModels/ImportReviewViewModel.cs`, `ReviewItemViewModel.cs`, `ReviewPeekViewModel.cs`, `InTrashPrompt.cs`; `src/Curio.App/Views/ImportReviewPanel.axaml(.cs)`, `ReviewPeekWindow.axaml(.cs)`
- Modify: `src/Curio.App/ViewModels/LibraryPageViewModel.cs` (`RightPane.Review`, tab badge count), `JobsViewModel.cs` (batch finished → in-Trash prompt; "Review" links), `Views/LibraryPage.axaml` (`ReviewSlot`), `Resources/Strings.resx`
- Test: `tests/Curio.App.Tests/ImportReviewViewModelTests.cs`, `InTrashPromptTests.cs`, `ReviewSnapshotTests.cs`

**Interfaces:**
- Consumes: M1a `ImportReviewRepository.List`, `ReviewItem` (`Kind`: `near_match`, `previously_deleted`, `in_trash`, and `already_held` results), `ImportReviewActions.SkipAsync/ImportAnywayAsync/RestoreFromTrashAsync/DiscardAsync`, `LibraryBusyException`, `LibraryLayout.StagedPath`; Task 4 `ThumbnailService.RenderStagedAsync/GetAsync`; Task 14 `JobsViewModel.BatchFinished`, `ImportReport.InTrashFileIds`; Task 17 `DisplayText`; Task 12 toasts and dialogs.
- Produces: `ImportReviewViewModel(LibraryHost host, UiContext ui)` (`ObservableCollection<ReviewItemViewModel> Items`, `string? KindFilter`, `Task RefreshAsync()`, `SkipCommand`, `ImportAnywayCommand`, `RestoreCommand`, `DiscardCommand`, `PeekCommand`, `int Count`); `ReviewItemViewModel` (`long Id`, `string Kind`, `string Name`, `string Explanation`, `int? Distance`, `long? MatchFileId`); `static class InTrashPrompt { static Task ShowAsync(ImportReviewViewModel review, IReadOnlyList<long> heldReviewIds, UiContext ui); }`.

**Acceptance Criteria:**
- The Review tab lists held items (refreshed at open, when a batch finishes with held items, and after every action), newest first, filterable by kind, multi-select; the tab header shows the count.
- Explanations per kind: near match "Looks like a file you already have (difference N of 64)"; previously deleted "You deleted this file before"; held by the library check (detail marks it) "Found in the library's storage, but you had deleted or replaced it"; in Trash "This file is in the Trash".
- Actions: near match and previously deleted → Skip, Import anyway; in Trash → Restore now, Discard, Later. Actions run off the UI thread one item at a time through `ImportReviewActions`; each finished item leaves the list; a `LibraryBusyException` shows "The library is moving its files; try again when it finishes" and keeps the item; a failed `ImportAnywayAsync` outcome shows its reason text (Task 14 `ReasonText`).
- Peek opens a window with the newcomer (rendered from the staged copy at 768 px, memory only) beside the match (`T768` of the matched file); a match that is gone shows "Deleted file" and its hash; Esc closes.
- In-Trash prompt (user decision 2026-12-11): when a finished batch held exactly one `in_trash` item, a toast offers Restore now / Discard / Later (Later closes it; the item stays in Review); when it held several, the Review tab opens filtered to in-Trash items with all of them selected.
- Snapshot `review-near-match` of the panel with a near match (spec §12).

**As built:** Skip's button reads "Skip and delete copy" where the held copy may be the last one (a delete-originals batch already recycled the original). Library-check holds have no mark in the data: they are recognised by their source being the file's own store name. The in-Trash prompt takes the screen from the batch report toast, gives way after 6 s and returns. Task 19 calls `Review.RefreshAsync()` after a check adopts or holds files. Since the batch-3 fixes: Skip and Discard ask before deleting a held copy that may be the only one (no library row has its SHA-256 and the original does not hold those bytes). A library copy that is missing or fails size and SHA-256 takes the held copy (`TrashPlacement.PlaceCopyIfNeeded`; `SkipAsync`/`DiscardAsync` then return true, Restore now and Import anyway give reason `library_copy_repaired`); if it cannot, `HeldCopyKeptException` and the item stays. A held copy that is not found counts as gone only after `ProveFilesRoot()`. After the final review: Restore now and Import anyway keep the held copy when the trashed match has no good file. After a restore, files the backup did not know wait here ("the restored backup did not know this file").

**Design:**
- Reading the list: `ImportReviewRepository.List` on a reader connection off the UI thread. Map `ReviewItem` to the row view-model; the arrival name through `DisplayText.SanitizeName`.
- The prompt keys on the batch's held `in_trash` items: Task 7a records the trashed file's id in `ImportJobResult.FileId` and `ImportReport.InTrashFileIds` lists them, so take the review rows of kind `in_trash` whose `match_file_id` is in that list (and whose `SourcePath` is one of the batch's sources, since an older hold may name the same trashed file).

- [ ] **Step 1: Write the failing tests** — `ImportReviewViewModelTests` (temp library; create held items by importing look-alikes, a deleted file's bytes, and a trashed file's bytes through the real pipeline): `Lists_held_items_by_kind`, `Skip_removes_and_marks_ignored`, `Import_anyway_imports`, `Restore_now_restores_trashed_file`, `Discard_drops_hold`, `Busy_library_keeps_item`, `Explanations_per_kind` (incl. the library-check variant), `Peek_renders_both_sides` (fake thumbnail source), `Peek_match_gone`. `InTrashPromptTests`: `One_item_shows_toast_with_three_actions`, `Several_items_open_filtered_tab`, `Later_keeps_item`. `ReviewSnapshotTests`: `review-near-match`.
- [ ] **Step 2: Run** `dotnet test tests/Curio.App.Tests --filter "FullyQualifiedName~ImportReview|FullyQualifiedName~InTrashPrompt|FullyQualifiedName~ReviewSnapshot"` → FAIL.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run** Step 2's command → PASS; App tests without Performance → PASS; read the snapshot.
- [ ] **Step 5: Commit** — `bash scripts/bd-save.sh && git add .beads/ src/Curio.App tests/Curio.App.Tests && git commit -m "feat(ts-ahp.13): Import review panel, peek and the in-Trash prompt (ts-ahp.13)"`, then `bd close ts-ahp.13`.

---

### Task 19: Library check panel (`ts-ahp.26`)

**Files:**
- Create: `src/Curio.App/ViewModels/LibraryCheckViewModel.cs`, `FindingGroupViewModel.cs`, `FindingText.cs`; `src/Curio.App/Services/RevealInFolder.cs`; `src/Curio.App/Views/LibraryCheckPanel.axaml(.cs)`
- Modify: `src/Curio.Data/Maintenance/LibraryCheck.cs` (make the finding kind and detail constants public: `Missing`, `HashMismatch`, `UnknownInTrash`, `CheckFailed`, `Trashed`, `StagedUnderAnotherExtension`, `DuplicateOf`, `FilesRootUnreachable`), `MoveFilesRoot.cs` (`LeftoversFinding` public), `ViewModels/LibraryPageViewModel.cs` (`RightPane.CheckPanel`, tab count), `Views/LibraryPage.axaml` (`CheckSlot`), `Resources/Strings.resx`
- Test: `tests/Curio.App.Tests/LibraryCheckViewModelTests.cs`, `FindingTextTests.cs`, `CheckSnapshotTests.cs`

**Interfaces:**
- Consumes: M1a `FindingsRepository.List`, `Finding(Id, Kind, FileId, Path, Detail)`, `LibraryCheck.VerifyAllAsync(IProgress<double>, ct)`, `MoveFilesRoot` cleanup finding; Task 11b `MaintenanceRunner` (refresh after the start-up slices: add `event Action? StartupChecksFinished` to `MaintenanceRunner` in this task), `LibraryHost.Check`; Task 12 toasts.
- Produces: `LibraryCheckViewModel(LibraryHost host, UiContext ui)` (`ObservableCollection<FindingGroupViewModel> Groups`, `CheckCommand`, `CancelCommand`, `double? Progress`, `Task RefreshAsync()`, `int Count`); `static class FindingText { static string Title(string kind); static string Explain(Finding f); }`; `static class RevealInFolder { static void Show(string path); }`.

**Acceptance Criteria:**
- Findings are grouped by kind with a count, a title and an explanation per kind and detail: missing file, file content changed (`hash_mismatch`), unknown file in the Trash folder, check failed (with `files_root_unreachable` explained as "The files folder could not be reached; the check will run again when it can"), staged under another extension, duplicate of another file, files left behind after a files-root move (`move_leftovers`, including the cleanup-pending case: "The old files folder still holds copies; you can delete it yourself once you've checked the new one"). Each finding names its file (sanitized name, or path) and offers "Show in folder" when it has a path or a stored file.
- "Check library" runs `VerifyAllAsync` off the UI thread with a progress bar updated at most 10 times per second and a Cancel button; the panel refreshes when it ends (also after cancel) and after the start-up check slices.
- `RevealInFolder.Show` on Windows starts `explorer.exe` with the argument list `["/select,", path]` (no shell); on Linux it starts `xdg-open` on the folder, best effort (a failure shows a toast).
- Every finding kind and detail constant has its own text (test enumerates the public constants).
- No fix actions beyond those M1a has; the panel does not delete anything.
- Snapshot `check-panel` with a missing file and move leftovers.

**As built:** `LibraryCheck` makes the background check and "Check library" take turns per step. The `move_leftovers` text also warns that a file reported missing or changed may have its only good copy in the old folder. `RevealInFolder` starts Explorer by full path with `/select,"<path>"` always quoted (not `ArgumentList`, which leaves commas unquoted). `MaintenanceRunner.StartupChecksFinished` refreshes the panel. The leftovers finding stays after the user deletes the old folder: Task 21 covers it. After the final review: While a restore's look at the files is incomplete, the checks only take in files the database has no row for; a file it cannot read is a `check_failed` finding. "Check library" looks again first, and otherwise says the check did not run and why. A command that fails here says so.

**Design:**
- Progress throttle: keep the latest value in a field; a 100 ms timer posts it if changed.
- `explorer.exe /select,<path>` needs `/select,` and the path as separate list items in `ProcessStartInfo.ArgumentList` (Explorer parses the joined command line); document why.

- [ ] **Step 1: Write the failing tests** — `FindingTextTests`: `Every_kind_has_text`, `Check_failed_details`, `Move_leftovers_cleanup_text`. `LibraryCheckViewModelTests` (temp library; delete a stored file to make `missing`; overwrite one to make `hash_mismatch`): `Groups_findings_by_kind`, `Check_runs_and_refreshes`, `Progress_is_throttled`, `Cancel_stops_check`, `Refreshes_after_startup_slices`. `CheckSnapshotTests`: `check-panel`.
- [ ] **Step 2: Run** `dotnet test tests/Curio.App.Tests --filter "FullyQualifiedName~LibraryCheckViewModel|FullyQualifiedName~FindingText|FullyQualifiedName~CheckSnapshot"` → FAIL.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run** Step 2's command → PASS; full suite without Performance → PASS; read the snapshot.
- [ ] **Step 5: Commit** — `bash scripts/bd-save.sh && git add .beads/ src tests && git commit -m "feat(ts-ahp.26): Library check panel with findings, check run and reveal in folder (ts-ahp.26)"`

---

### Task 20: Settings window (`ts-kbd`)

**Files:**
- Create: `src/Curio.App/ViewModels/SettingsViewModel.cs`, `MoveFilesRootViewModel.cs`; `src/Curio.App/Views/SettingsWindow.axaml(.cs)`, `MoveFilesRootDialog.axaml(.cs)`
- Modify: `ViewModels/LibraryPageViewModel.cs` (enable "Settings…"), `Services/IUiServices.cs` (`ShowSettingsAsync`, `ShowMoveProgressAsync`), `DialogService.cs`, `Resources/Strings.resx`
- Test: `tests/Curio.App.Tests/SettingsViewModelTests.cs`, `MoveFilesRootViewModelTests.cs`, `SettingsSnapshotTests.cs`

**Interfaces:**
- Consumes: M1a `LibrarySettings`, `LibrarySession.SaveSettingsAsync` (throws `LibraryBusyException`, `ArgumentException` with keys), `SettingsRepository.ValidateBackupFolder`, `MoveFilesRoot.RunAsync(newRoot, progress, ct)` and its `MoveResult`/`move_files_root.*` keys, `ISyncFolderDetector`; Task 4 `ThumbnailStore.Size()`, `ThumbnailService.RebuildJobType`, `LibrarySettings.ThumbCacheCapBytes`; Task 11b `AppSettings`, `PlayInGrid`, `AppSettingsStore`; Task 23 reads `PlayInGrid` (null = follow Windows).
- Produces: `SettingsViewModel(LibraryHost host, UiContext ui)` with editable properties (`BackupFolder`, `TrashDays`, `RememberDeleted`, `NearMatchThreshold`, `PixelLimitMegapixels`, `ThumbCacheCapGb`, `PlayInGrid`), read-only `FilesRoot`, `CacheSizesText`, `IReadOnlyDictionary<string, string> Errors`, `SaveCommand`, `MoveFilesRootCommand`, `RebuildThumbnailsCommand`; `event Action? SettingsChanged` on `LibraryHost` raised after a save (Task 23 and the grid listen).

**Acceptance Criteria:**
- The window shows the files root (read-only path, "Move files root…"), backup folder (folder picker; validated with `ValidateBackupFolder` before saving; a sync-folder hit shows as information, never blocks), trash days (1–3650), remember deleted files, near-match threshold (0–20, "Lower finds fewer look-alikes"), pixel limit in megapixels (1–2000), thumbnail cache cap in GB (0.25–100) with the current sizes ("Small thumbnails 120 MB · cached 1.4 GB · database file 1.6 GB"), "Rebuild thumbnails" (enqueues `thumbs_rebuild`; disabled while one is queued), and Play in grid (Off, GIFs only, GIFs and videos, Follow Windows animation setting = null).
- Invalid values show an inline error beside the field and Save stays disabled; Save writes library settings with `SaveSettingsAsync` (a `LibraryBusyException` shows "The library is busy; try again in a moment", an `ArgumentException` maps its key to the field's error) and app settings with `AppSettingsStore`, then raises `SettingsChanged`.
- Move files root: folder picker → confirm dialog ("Curio copies every file to the new folder and checks it before switching. It needs room for a full copy, even on the same drive. Imports wait until the move ends.") → progress dialog with Cancel → result text per `MoveResult` and per `move_files_root.*` key (every key has text; a test enumerates them). The files root shown updates after success.
- Keyboard: Esc closes (asks to discard unsaved changes), Enter saves when valid, every control reachable with Tab in visual order.
- Snapshot `settings-window`.

**As built:** The cache cap range is 0.25-64 GB (the Data layer's maximum is 64). Save writes only the fields the user edited and closes the window. A move started here uses the shell's one tracked move operation; starting the same move again (its target reachable) clears an unfinished abandon. A save that lowers the cap evicts at once. `LibraryHost.SettingsChanged` has no listener until Task 23. A `thumbs_rebuild` pause shows a banner too.

**Design:**
- Edit a copy (`LibrarySettings with { … }`); the dialog never writes `files_root` directly.
- Cache sizes are read off the UI thread when the window opens and after a rebuild is queued.

- [ ] **Step 1: Write the failing tests** — `SettingsViewModelTests` (temp library): `Loads_current_values`, `Range_validation_per_field` (theory), `Backup_folder_validated_before_save`, `Sync_folder_backup_is_info_only`, `Save_writes_library_and_app_settings`, `Busy_library_message`, `Argument_key_maps_to_field`, `Rebuild_enqueues_once`, `Escape_with_changes_asks`. `MoveFilesRootViewModelTests`: `Confirm_then_move_succeeds` (temp library, real move to a sibling folder), `Cancel_during_move`, `Every_move_key_has_text`, `Refused_target_shows_reason` (nested target). `SettingsSnapshotTests`: `settings-window`.
- [ ] **Step 2: Run** `dotnet test tests/Curio.App.Tests --filter "FullyQualifiedName~Settings|FullyQualifiedName~MoveFilesRootViewModel"` → FAIL.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run** Step 2's command → PASS; App tests without Performance → PASS; read the snapshot.
- [ ] **Step 5: Commit** — `bash scripts/bd-save.sh && git add .beads/ src/Curio.App tests/Curio.App.Tests && git commit -m "feat(ts-kbd): settings window with files-root move and thumbnail cache controls (ts-kbd)"`

---

### Task 21: Files root unavailable: degraded open, relocate, forget an old root (`ts-ahp.15`, `ts-ahp.19`)

**Files:**
- Create: `src/Curio.Data/Maintenance/RelocateFilesRoot.cs`; `src/Curio.App/ViewModels/RelocateViewModel.cs`
- Modify: `src/Curio.Data/Library/LibrarySession.cs` (degraded open: `FilesRootAvailable`; the `EnsureDirectory` calls for `.staging`/`.trash`/`.decoding` are skipped), `src/Curio.Data/Library/BackupService.cs` (pre-migration backup falls back to the default folder when the configured one is unreachable), `src/Curio.Data/Maintenance/MoveFilesRoot.cs` (`ForgetPendingCleanupAsync`), `src/Curio.Data/Repositories/FindingsRepository.cs` (`MovePathsUnder` if absent), `src/Curio.App/Services/LibraryHost.cs` (notice, pause, skip file-touching maintenance, `RecheckFilesRootAsync`), `ViewModels/HostNoticeText.cs` (banner), `LibraryCheckViewModel.cs` and `SettingsViewModel.cs` ("Forget the old files folder"), `Resources/Strings.resx`
- Test: `tests/Curio.Data.Tests/LibrarySessionTests.cs`, `RelocateFilesRootTests.cs`, `MoveFilesRootTests.cs`, `BackupServiceTests.cs`; `tests/Curio.App.Tests/LibraryHostTests.cs`, `FilesRootBannerTests.cs`

**Interfaces:**
- Consumes: M1a `LibraryPaths.CanReachFilesRoot(IFileStore, string)`, `LibrarySession` start-up (`EnsureDirectory` of `.staging`/`.trash`), `MoveFilesRoot` keys and cleanup state, `FindingsRepository`, `LibraryCheck.Sha256Async`; Task 11b host and `MaintenanceRunner` steps (`Writes`/file-touching flags); Task 19/20 panels.
- Produces: `bool LibrarySession.FilesRootAvailable { get; }`; `sealed class RelocateFilesRoot(LibrarySession session)` with `Task<RelocateReport> RunAsync(string newRoot, bool verifyAll, IProgress<double> progress, CancellationToken ct)`, `enum RelocateResult { Switched, NotThisLibrary, MissingFiles, MovePending, Unreachable }` and `sealed record RelocateReport(RelocateResult Result, int Checked, int Missing, int Mismatched)`; `Task MoveFilesRoot.ForgetPendingCleanupAsync()`; `Task<bool> LibraryHost.RecheckFilesRootAsync()`; `FilesRootUnavailableNotice(string FilesRoot)`.

**Acceptance Criteria:**
- Opening a library whose files root cannot be reached (`CanReachFilesRoot` false: unplugged drive, missing folder, unreadable) succeeds: the session skips creating `.staging`, `.trash` and `.decoding`, `FilesRootAvailable` is false, the host raises `FilesRootUnavailableNotice`, pauses `import` with reason `files_root_unavailable` (queued imports stay queued), and maintenance skips the check slices, purge, recompute and thumbnail work (backup and `quick_check` still run).
- A pre-migration backup whose configured backup folder is unreachable is written to the default backup folder instead (traced), so a migration never fails for that reason.
- The banner "The files folder <path> is not available. Imports are paused." offers "Try again" (re-checks; when reachable it creates the folders, resumes imports and removes the banner) and "Locate folder…" (relocate flow).
- `RelocateFilesRoot.RunAsync` refuses while a move is pending (`MovePending`), refuses an unreachable folder, checks that every stored row's file exists at the new root with its size (`MissingFiles` with counts otherwise), then hashes a sample of 64 files spread by id (or every file when `verifyAll`) and refuses on any mismatch (`NotThisLibrary`); only then switches `files_root` in one transaction, rewriting path findings under the old root; it never deletes or moves a file.
- `ForgetPendingCleanupAsync` (after the user confirms "The old copies stay where they are; Curio stops reminding you") removes the cleanup key and the `move_leftovers` findings; the panel and settings offer it only while a cleanup is pending.
- The grid and inspector still work in degraded mode from `thumbs.db` (thumbnails that need the files show placeholders).

**As built** (after the batch-3 fixes): the files folder is judged first by its mark, `<files root>/.curio-library` (`LibraryMarker`: the library's id from `settings.library_id`, plus a move id and `role` source/target during a move). Ours: it opens. Another library's: never used, also not on the user's word or for relocation. No mark: the sample rules of `FilesRootProbe` decide. In a custom folder without the mark that holds stored names the library does not know, nothing is adopted or marked and a move is refused (`FolderNotProven`) until the user presses "This is my files folder" in the Check tab (`ConfirmFilesRootAsync`). `LibrarySession.DeletionsOff()` turns off staging deletions and the `.trash` sweep when vouched, foreign or doubtful; strangers never degrade the recorded folder. `ProveFilesRoot()` is asked before every step that acts on a missing file and can degrade an open library. A move touches its target and old root only while their marks match id and role; a pending move keeps its id, refuses an unreachable target, and waits (`OldRootNotWritable`) if a marked old root cannot take the id (full drive). "Use this folder anyway" confirms with the missing count. Files already recorded missing or changed do not block a relocation; their findings move to the new paths, and a relocation forgets a pending old-folder cleanup. While degraded: Del, Restore, Undo, review actions, Check library, moves and rebuilds refuse and change nothing; imports and rebuild jobs stay queued; purge, checks, recompute, re-analysis and eviction are skipped. The host has `RelocateFilesRootAsync` and `RecheckFilesRootAsync`. Task 22 pauses its preview job type the same way. After the final review: Move refusals are `MoveRefusedException`. A move takes `.restored` along and deletes a set-aside file only against its own verified copy. Nothing is purged or swept while a restore's look is incomplete; a relocation of a restored library marks it to be looked at again.

**Design:**
- Keep `LibraryPaths.CanReachFilesRoot`'s rule (a reachable root lists `.staging` or `.trash`); for a brand-new library the session creates them as today.
- Sample: `SELECT id, sha256, ext FROM files WHERE storage='store' AND status<>'trashed' ORDER BY id` then take every `n/64`-th row; trashed files are checked under `.trash`.
- Relocation runs under the maintenance gate's exclusive mode (as `MoveFilesRoot` does) so imports and trash actions wait.

- [ ] **Step 1: Write the failing tests** — `LibrarySessionTests`: `Opens_degraded_when_files_root_unreachable`, `Does_not_create_folders_in_degraded_mode`. `BackupServiceTests`: `Pre_migration_backup_falls_back_to_default_folder`. `RelocateFilesRootTests`: `Switches_when_files_match`, `Refuses_missing_files`, `Refuses_other_library` (same names, different bytes), `Refuses_while_move_pending`, `Verify_all_hashes_every_file`, `Never_deletes_anything` (file counts in both folders unchanged), `Rewrites_findings_paths`. `MoveFilesRootTests`: `Forget_pending_cleanup_removes_key_and_findings`. `LibraryHostTests`: `Unreachable_root_pauses_imports_and_raises_notice`, `Recheck_resumes_when_reachable`, `Maintenance_skips_file_steps_when_degraded`. `FilesRootBannerTests`: `Banner_try_again`, `Banner_locate_relocates` (fake dialogs; temp folders).
- [ ] **Step 2: Run** `dotnet test --filter "FullyQualifiedName~Relocate|FullyQualifiedName~FilesRootBanner|FullyQualifiedName~LibrarySessionTests|FullyQualifiedName~LibraryHostTests|FullyQualifiedName~BackupServiceTests|FullyQualifiedName~MoveFilesRootTests"` → FAIL (new tests).
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run** Step 2's command → PASS; full suite without Performance → PASS.
- [ ] **Step 5: Commit** — `bash scripts/bd-save.sh && git add .beads/ src tests && git commit -m "feat(ts-ahp.15): open with the files root unavailable, relocate it, forget an old root (ts-ahp.15, ts-ahp.19)"`, then `bd close ts-ahp.15 ts-ahp.19`.

---

### Task 22: Preview loops (`ts-c3b`)

**Files:**
- Create: `src/Curio.Media/Previews/PreviewLoopMaker.cs`, `src/Curio.Data/Thumbs/PreviewLoopJob.cs`
- Modify: `src/Curio.Data/Import/ImportPipeline.cs` (enqueue a loop job after an `Imported` commit of an animation or video, through a callback the host sets: the pipeline has no scheduler), `src/Curio.Data/Thumbs/ThumbnailService.cs` (`Loop` kind: source key ignores `thumb_time_ms`; regenerate on demand), `src/Curio.App/Services/LibraryHost.cs` and `PlatformFactory.cs` (create the maker, register the job type)
- Test: `tests/Curio.Media.Tests/Previews/PreviewLoopMakerTests.cs`, `PreviewLoopIntegrationTests.cs`, `tests/Curio.Data.Tests/PreviewLoopJobTests.cs`, `ThumbnailServiceTests.cs`

**Interfaces:**
- Consumes: Task 1 `FfmpegTools`, `IProcessRunner`; Task 2 `IVideoProbe`, `VideoInfo`; Task 3 `ThumbSpec`, `ThumbnailEncoder` (sRGB conversion), `EncodedThumb`; Task 4 `ThumbnailStore.PutAsync`, `ThumbnailService`; M1a `DecodeMemoryGate`, `IDecodeMarker`, `ImageProbe` (frame delays, APNG flag), `JobScheduler.Register/EnqueueAsync(type, payload, priority)`.
- Produces: `PreviewLoopMaker(DecodeMemoryGate gate, IDecodeMarker marker, FfmpegTools? tools, IProcessRunner runner)` with `Task<EncodedThumb?> MakeAsync(string path, FileType type, int? frameCount, long? durationMs, CancellationToken ct)`; `static class PreviewLoopJob { const string JobType = "preview_loop"; static JobHandler Handler(ThumbnailService thumbs); static string Payload(long fileId); }`; `ImportPipeline.Imported` hook: `Action<long, FileType>? OnImported { set; }` (called after commit and rename, outside locks).

**Acceptance Criteria:**
- A loop is an animated WebP (loop forever) fit in 256×256, about 10 fps (frame delays rounded to 100 ms, never under 20 ms), sRGB, no metadata.
- GIF and animated WebP: libvips reads only the frames that start within the first 10 s (cumulative delay), at most 100 frames, re-timed to 10 fps by timestamp (frames dropped or repeated); decoded bytes counted against the gate before the read.
- APNG (libvips reads only its default image) and video: ffmpeg emits raw RGBA frames to stdout (`-f rawvideo -pix_fmt rgba` with `fps=10,scale=w:h:force_original_aspect_ratio=decrease`); a video gives four 1 s moments at 20/40/60/80% of its duration (two moments under 10 s, one under 2 s); stdout is capped at 64 MiB; timeouts as for frames (20 s per call); the process tree is killed on timeout.
- Every decode runs under the gate and the quarantine marker; ffmpeg runs only from `FfmpegTools` (no PATH, hash checked).
- A loop job is enqueued (priority below imports and thumbnail rebuilds) only for imported animations (`frame_count > 1`) and videos; it stores `ThumbKind.Loop` under the cache cap; `GetAsync(id, Loop)` regenerates a missing loop; a file that cannot make a loop records nothing and the job ends Done with outcome `no_loop`.
- Without ffmpeg (missing or tampered), GIF and WebP loops still work; APNG and video loop jobs end Done with `no_ffmpeg`.

**As built:** Core interface `IPreviewLoopMaker` (Data may not reference Media). `JobScheduler.Register` has optional `maxRunning` and `yieldsTo`; loop jobs run one at a time after imports and rebuilds and pause while the files root is unavailable. ffmpeg gets the exact output size (`scale=W:H`). An ffmpeg crash ends the job `no_loop` without quarantine, as does a timeout before the first moment (a later one keeps what was made); a libvips crash inside the marker quarantines the file under the existing rule. For Task 23: honour each stored frame's own delay (the encoder merges identical frames; a static clip is a still WebP), a file without a loop records nothing so every request tries again, and an on-demand render waits behind the background loop. Since the batch-3 fixes (`FfmpegMemory`): 2 decoder threads and `-max_pixels`, canvases weighed at the gate, videos over about 54 MP get no frame or loop. A run gets 20 s, 60 s above 3840x2160, and a loop 120 s in all. APNG frames without a delay play at 10 a second and the stored frame count comes from `acTL`. A full cache ends a background job `cache_full`. Trash, restore, purge, review restore and the check's moves first stop the file's renders (`LibrarySession.StopReadersAsync`).

**Design:**
- GIF/WebP: frame delays from `ImageProbe` (`delay` field), `n` = count of frames starting before 10 s, `Image.Thumbnail(path, 256, … option "[n=N]")` keeps pages stacked (`page-height` set); re-time by building a new page list (`Image.Arrayjoin` of selected pages with `across: 1`) and set `delay` to an array of 100 ms; `WebpsaveBuffer(q: 70, keep: None)` with `page-height`. Check NetVips 3.2 names for `Arrayjoin` and `ExtractArea` on stacked pages.
- ffmpeg arguments (each a list item): `-nostdin -hide_banner -loglevel error -protocol_whitelist file,pipe -ss <t> -t 1 -i file:<path> -an -vf fps=10,scale=256:256:force_original_aspect_ratio=decrease -f rawvideo -pix_fmt rgba pipe:1`; frame size from the scaled dimensions (compute them the same way ffmpeg does from `VideoInfo` width/height, then verify `stdout.Length % (w*h*4) == 0`).
- RGBA bytes → `Image.NewFromMemory(bytes, w, h * frames, 4, BandFormat.Uchar)` with `page-height = h`, then encode.

- [ ] **Step 1: Write the failing tests** — `PreviewLoopMakerTests`: `Gif_loop_is_10fps_and_fits_256` (generated 40-frame GIF with 50 ms delays → 20 frames of 100 ms), `Cuts_at_10_seconds` (GIF of 150 frames × 100 ms → 100 frames), `Webp_animation_loop`, `Video_moments_by_duration` (fake runner records the `-ss` values for 60 s, 8 s and 1.5 s clips), `Apng_uses_ffmpeg` (fake runner), `Respects_gate_and_marker` (recording marker; tiny gate budget → null), `No_ffmpeg_skips_video`. `PreviewLoopIntegrationTests` (`TestFfmpeg.Require()`): `Real_video_loop_has_frames` (fixture `tiny.mp4`). `PreviewLoopJobTests`: `Enqueued_only_for_animations_and_videos`, `Stores_loop_under_cap`, `No_loop_outcome`. `ThumbnailServiceTests`: `Loop_regenerates_when_missing`, `Loop_source_key_ignores_thumb_time`.
- [ ] **Step 2: Run** `dotnet test --filter "FullyQualifiedName~PreviewLoop|FullyQualifiedName~ThumbnailServiceTests"` → FAIL.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run** Step 2's command → PASS; full suite without Performance → PASS.
- [ ] **Step 5: Commit** — `bash scripts/bd-save.sh && git add .beads/ src tests && git commit -m "feat(ts-c3b): preview loops for animations and videos (ts-c3b)"`

---

### Task 23: Grid playback (`ts-zug`)

**Files:**
- Create: `src/Curio.App/Services/PreviewPlayer.cs`, `AnimationSettings.cs` (+ `AnimationSettings.Windows.cs` with `[LibraryImport]` of `SystemParametersInfoW`), `WebpFrameDecoder.cs` (SkiaSharp `SKCodec`)
- Modify: `src/Curio.App/Services/TileLoader.cs` (visible tiles, scroll activity), `ViewModels/FileTile.cs` (`PreviewFrame`), `Views/ResultsGrid.axaml(.cs)` (show `PreviewFrame` over the thumbnail; scroll offset events), `Views/MainWindow.axaml.cs` (window state → player), `Services/LibraryHost.cs` (`SettingsChanged` → player filter)
- Test: `tests/Curio.App.Tests/PreviewPlayerTests.cs`, `AnimationSettingsTests.cs`, `WebpFrameDecoderTests.cs`

**Interfaces:**
- Consumes: Task 22 loops via `ThumbnailService.GetAsync(id, ThumbKind.Loop, ct)`; Task 16 `TileLoader`, `FileTile`, `TileInfo`; Task 20 `PlayInGrid` and `SettingsChanged`; Task 11b `AppSettings`.
- Produces: `PreviewPlayer(ILoopSource loops, IUiDispatcher ui, IPlaybackClock clock, long frameBudgetBytes = 64L << 20)` with `void Visible(FileTile tile)`, `void Hidden(FileTile tile)`, `void ScrollActivity()`, `bool WindowMinimized { set; }`, `PlayInGrid Mode { set; }`, `long DecodedBytes { get; }`; `interface ILoopSource { Task<byte[]?> GetLoopAsync(long fileId, CancellationToken ct); }`; `interface IPlaybackClock { IDisposable Every(TimeSpan period, Action tick); DateTime UtcNow { get; } }`; `static class AnimationSettings { static bool AnimationsEnabled(); static PlayInGrid Effective(PlayInGrid? chosen); }`; `sealed class WebpFrameDecoder : IDisposable` (`int FrameCount`, `int DelayMs(int i)`, `void Decode(int i, SKBitmap target)`).

**Acceptance Criteria:**
- Only realized tiles inside the viewport play, and only when the mode allows their kind (Off: none; GIFs only: files with ext `gif`; GIFs and videos: every animation and video). A null setting follows Windows "Animation effects" (`SPI_GETCLIENTAREAANIMATION`; Linux: on).
- One shared timer at 10 fps drives every playing tile; each tile decodes its next frame off the UI thread into a reused bitmap and posts it; a frame that is not ready by the next tick is skipped, not queued.
- While the grid scrolls (any offset change in the last 200 ms), tiles show their still thumbnail; playback resumes after. When the window is minimized, the timer stops.
- The decoded frame buffers of all playing tiles stay ≤ 64 MB (w × h × 4 per tile buffer); tiles beyond the budget stay still; the test fills a viewport with 300 tiles and asserts `DecodedBytes` ≤ 64 MB.
- Hidden or cleared tiles release their decoder and buffer at once.
- Changing Play in grid in Settings applies without reopening.

**As built:** Playback runs only when a clock is passed in (`UiContext.Playback`, `ShellViewModel(playback:)`), so snapshot tests stay still. `ResultsGrid` handles window minimize and activation and subscribes to `LibraryHost.SettingsChanged`; `MainWindow` and `LibraryHost` are unchanged. Loop frames are decoded outside the gate and marker (the app's own cache data, size checked first).

**Design:**
- `WebpFrameDecoder`: `SKCodec.Create(new SKMemoryStream(bytes))`, `codec.FrameInfo` for delays, `codec.GetPixels(info, ptr, new SKCodecOptions(i, priorFrame))` with the `RequiredFrame` rule; keep one `SKBitmap` per tile and hand Avalonia a `WriteableBitmap` copy (or Avalonia's Skia interop if public in 12.2.1; check the API) on the UI thread.
- `AnimationSettings.Windows.cs`: `[LibraryImport("user32.dll", EntryPoint = "SystemParametersInfoW", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool SystemParametersInfo(uint action, uint param, out int value, uint winIni);` with `SPI_GETCLIENTAREAANIMATION = 0x1042`; guarded by `OperatingSystem.IsWindows()`.
- Tests use a fake clock with manual ticks and a fake loop source producing small generated WebP animations (NetVips in the test).

- [ ] **Step 1: Write the failing tests** — `PreviewPlayerTests`: `Plays_only_visible_tiles`, `Mode_filters_kinds` (theory over modes), `Shared_timer_advances_frames`, `Skips_late_frames`, `Still_while_scrolling_then_resumes`, `Stops_when_minimized`, `Budget_caps_decoded_bytes` (300 tiles), `Hidden_tile_releases_buffer`, `Mode_change_applies_live`. `AnimationSettingsTests`: `Effective_mode_follows_system_when_null` (inject the system value through an internal seam), `Windows_query_does_not_throw` (Windows only). `WebpFrameDecoderTests`: `Reads_frame_count_and_delays`, `Decodes_each_frame`.
- [ ] **Step 2: Run** `dotnet test tests/Curio.App.Tests --filter "FullyQualifiedName~PreviewPlayer|FullyQualifiedName~AnimationSettings|FullyQualifiedName~WebpFrameDecoder"` → FAIL.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run** Step 2's command → PASS; App tests without Performance → PASS; grid performance budgets with playback on still pass.
- [ ] **Step 5: Commit** — `bash scripts/bd-save.sh && git add .beads/ src/Curio.App tests/Curio.App.Tests && git commit -m "feat(ts-zug): grid playback of preview loops with a shared timer and a 64 MB frame budget (ts-zug)"`

---

### Task 24: Make a thumbnail (`ts-i4m`)

**Files:**
- Create: `src/Curio.App/ViewModels/MakeThumbnailViewModel.cs`, `src/Curio.App/Views/MakeThumbnailWindow.axaml(.cs)`
- Modify: `src/Curio.Data/Repositories/FilesRepository.cs` (`SetThumbTimeAsync`), `src/Curio.Data/Thumbs/ThumbnailService.cs` (`InvalidateAsync` regenerates `t256` and drops `t768`), `src/Curio.App/Views/ResultsGrid.axaml` (context menu item for videos and animations), `Services/IUiServices.cs` (`ShowMakeThumbnailAsync`), `Resources/Strings.resx`
- Test: `tests/Curio.Data.Tests/RepositoriesTests.cs`, `ThumbnailServiceTests.cs`, `tests/Curio.App.Tests/MakeThumbnailViewModelTests.cs`, `MakeThumbnailSnapshotTests.cs`

**Interfaces:**
- Consumes: Task 2 `IVideoProbe.GrabFramePngAsync`; Task 3 `IThumbnailMaker.MakeAsync(path, type, 768, atMs)`, `ThumbSpec.SourceKey`; Task 4 `ThumbnailService.InvalidateAsync`; Task 16 tiles and context menu; M1a `files.thumb_time_ms`, `LibraryLayout.StoredPath`.
- Produces: `static Task FilesRepository.SetThumbTimeAsync(SqliteDatabase db, long fileId, long? thumbTimeMs, long nowMs)` (through the writer; also bumps `modified_at`); `MakeThumbnailViewModel(LibraryHost host, UiContext ui, long fileId)` (`long Position`, `long Maximum`, `bool IsAnimation`, `Bitmap? Preview`, `UseCommand`, `ResetCommand`).

**Acceptance Criteria:**
- "Make a thumbnail…" appears in the context menu of videos and animations only; it opens a window with a time slider (videos: milliseconds over the duration, arrow keys step 1 s, Shift+arrow 0.1 s; animations: one step per frame, positioned at each frame's start time) and a live 768 px preview that follows the slider 150 ms after it stops.
- "Use this frame" stores the time in `files.thumb_time_ms`, regenerates `t256` and drops `t768` (regenerated on demand with the new source key); the tile updates without a new search. "Reset to automatic" stores null and does the same.
- The pHash, pixel hash and preview loop never change (a test compares the row before and after).
- The preview for a video comes from `GrabFramePngAsync(path, ms, 768)` through the gate and marker; for an animation from `IThumbnailMaker.MakeAsync(path, type, 768, atMs)`; a frame that fails shows "This frame can't be shown".
- Snapshot `make-thumbnail` of the window with an animation.

**As built:** The preview goes through `ThumbnailService.RenderPreviewAsync` (guarded, one at a time). `IThumbnailMaker` has a default method `ReadFrameDelaysAsync`. `InvalidateAsync` takes an optional token, and `ThumbnailService` does not store a render whose thumbnail time changed while it ran. Since the batch-3 fixes: a chosen time with no frame gives no preview (`IVideoProbe.GrabExactFramePngAsync`); the slider ends 100 ms before the duration; the menu item is hidden for APNG; `ThumbnailMaker` probes a video for a chosen time too, for the grab's gate weight and timeout.

- [ ] **Step 1: Write the failing tests** — `RepositoriesTests`: `Set_thumb_time_and_reset`. `ThumbnailServiceTests`: `Invalidate_regenerates_t256_with_new_key_and_drops_t768`. `MakeThumbnailViewModelTests`: `Video_slider_range_and_steps`, `Animation_steps_by_frame`, `Preview_debounced`, `Use_frame_stores_time_and_updates_tile`, `Reset_stores_null`, `Hashes_and_loop_unchanged`, `Failed_frame_shows_message`, `Menu_only_for_video_and_animation`. `MakeThumbnailSnapshotTests`: `make-thumbnail`.
- [ ] **Step 2: Run** `dotnet test --filter "FullyQualifiedName~MakeThumbnail|FullyQualifiedName~ThumbnailServiceTests|FullyQualifiedName~RepositoriesTests"` → FAIL (new tests).
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run** Step 2's command → PASS; full suite without Performance → PASS; read the snapshot.
- [ ] **Step 5: Commit** — `bash scripts/bd-save.sh && git add .beads/ src tests && git commit -m "feat(ts-i4m): Make a thumbnail for videos and animations (ts-i4m)"`

---

### Task 25: M1 benchmarks (`ts-ahp.27`)

**Files:**
- Create: `tests/Curio.Data.Tests/Performance/SyntheticLibrary.cs` (500k-row generator), `SearchBudgetTests.cs`; `tests/Curio.App.Tests/Performance/ColdStartTests.cs`, `IdleMemoryTests.cs`
- Modify: `docs/benchmarks/m1-library.md` (M1b section), `src/Curio.Data/Migrations/Library/0002_search.sql` only if a budget misses (indexes; M1b is unreleased, so 0002 may be amended in place, as 0001 was in M1a; say so in the doc)
- Test: the files above (`[Trait("Category", "Performance")]`)

**Interfaces:**
- Consumes: Task 10 `SearchEngine`; Task 11b `LibraryHost.OpenAsync`; Tasks 12–16 headless window with the library page; Task 23 `PreviewPlayer.DecodedBytes`; M1a `ImportThroughputTests` pattern.
- Produces: `static class SyntheticLibrary { static Task<string> CreateAsync(string folder, int files, int seed); }` (writes rows directly in batches of 10,000 inside transactions, names, known hashes, a backup older than one day so a daily backup is due, and `t256` blobs for the first 200 ids).

**Acceptance Criteria (spec §12 budgets, Release build, reported with machine and commit):**
- First page (first chunk) of a predicate query (`type:image width:>1000`) on 500k files: < 30 ms; each sort key both directions measured.
- Full id list of the All view on 500k files: < 200 ms.
- Cold start to first grid paint (open with a daily backup due, first chunk, first screen of tiles with `t256`): < 1.0 s; the backup runs after the paint, not before.
- Idle RAM with playback off (process working set after a full GC, library page open, 10 s idle): < 150 MB.
- Preview frame memory ≤ 64 MB with a full viewport of animations (Task 23 accounting).
- Import throughput for images and videos is reported (no budget), next to the M1a numbers.
- Every budget that misses is either fixed (index, query, start-up order) or listed in the doc with its measured value and a follow-up bead; the doc records the final numbers.

**As built:** `SyntheticLibrary.CreateAsync` has an extra overload with `storedFiles`. The app benchmarks drive the built NativeAOT app under Xvfb (`CURIO_BENCH_APP`), else they skip. `FilesRootProbe` now seeks its 16 sampled rows. `0002_search.sql` is amended in place again: the sort indexes carry the predicate columns. The id-chunk seek continues inside equal sort keys by id. `MaintenanceRunner` takes an optional `settled` action (one compacting GC). Idle memory missed on Linux (188 MB against 150 MB): ts-ahp.38. Other follow-ups: ts-ahp.39, ts-ahp.40, ts-ahp.41.

- [ ] **Step 1: Write the benchmark tests** with the budgets as assertions (they run with `--filter "Category=Performance"`, not in the CI gate).
- [ ] **Step 2: Run** `dotnet test -c Release --filter "Category=Performance" --logger "console;verbosity=detailed"`; record results.
- [ ] **Step 3: Fix** what misses (indexes in 0002, query shapes, start-up order), re-running only the failing benchmark after each fix.
- [ ] **Step 4: Write** the M1b section of `docs/benchmarks/m1-library.md` (method, machine, numbers, changes made).
- [ ] **Step 5: Commit** — `bash scripts/bd-save.sh && git add .beads/ tests docs/benchmarks src/Curio.Data/Migrations && git commit -m "perf(ts-ahp.27): M1 budgets on a 500k synthetic library (ts-ahp.27)"`

---

### Task 26: NativeAOT self-tests on the real paths, Windows smoke checklist M1 (`ts-s9p`, `ts-ahp.18`)

**Files:**
- Modify: `src/Curio.Media/Imaging/SelfTest.cs` (media self-test runs `MediaAnalyzer`), `src/Curio.App/Program.cs` (`--self-test-video <dir>`, `--self-test-thumbs`, `--self-test-recycle`), `.github/workflows/ci.yml` (Windows steps after publish for each self-test, with expected values), `tests/fixtures/aot-sample.png` (unchanged unless the pinned values need a new sample)
- Create: `docs/windows-smoke/M1.md`, `src/Curio.App/SelfTests.cs` (the App-level self-tests), `tests/Curio.App.Tests/SelfTestsTests.cs`
- Test: `tests/Curio.Media.Tests/SelfTestTests.cs`, `tests/Curio.App.Tests/SelfTestsTests.cs`

**Interfaces:**
- Consumes: Tasks 1–6 (`FfmpegTools`, `VideoProbe`, `MediaAnalyzer`, `ThumbnailEncoder`), Task 23 `WebpFrameDecoder`, Task 7a `IRecycleBin.ProbeVolume`, M1a `WindowsRecycleBin`.
- Produces: CLI flags `--self-test-media <png>` (prints `pixel=<hex> phash=<hex> t256=<w>x<h> blocked=ok`), `--self-test-video <fixtures dir>` (probes `tiny.mp4` and grabs a frame with the bundled, hash-checked ffmpeg; prints `duration=<ms> frame=<w>x<h>`), `--self-test-thumbs` (encodes a generated image to WebP and decodes it with SkiaSharp; prints `webp=ok`), `--self-test-recycle <dir>` (Windows: creates a temp file in `<dir>`, recycles it with `WindowsRecycleBin`, prints `recycled=ok` when the file is gone and the result is `Recycled`).

**Acceptance Criteria:**
- Under NativeAOT on the Windows runner, `--self-test-media` runs the real analyzer on `tests/fixtures/aot-sample.png` and prints the pixel hash and pHash equal to the JIT test values (pinned in `SelfTestTests` and the CI step), the `t256` size, and `blocked=ok` after confirming a file-path SVG read and a non-allowlisted loader are refused.
- `--self-test-video` succeeds with the bundled ffmpeg (hash check on), and fails with exit code 2 and a message when an exe is missing or tampered.
- `--self-test-thumbs` and `--self-test-recycle` succeed on the Windows runner (ts-aek note: the COM Recycle Bin runs under NativeAOT in CI).
- Each self-test exits 0 on success, non-zero with a one-line reason otherwise; CI fails on a mismatch.
- `docs/windows-smoke/M1.md` follows `M0.md`'s format (numbered checks with the expected result, about 20–25 minutes) and covers: create a library; a second instance shows the lock message; drag a folder in (JPEG, PNG, GIF, animated WebP, AVIF, HEIC from an iPhone, BMP, JPEG XL, SVG, MP4, MKV): thumbnails and badges; search predicates, `name:` and sort; Del, Undo and Restore; Import review (re-import a resized copy; Skip, Import anyway, peek); delete originals on (a) a normal drive → the original is in the Windows Recycle Bin and the library copy imported, (b) a USB drive → kept with "no Recycle Bin", (c) a file larger than the bin → kept with "too big for the Recycle Bin"; sync-folder detection: a OneDrive folder and a not-yet-created subfolder of it (OneDrive named), a mapped network drive, the Google Drive for desktop virtual drive (record the DriveType it reports), Yandex Disk and MEGA folders (record whether they are detected by config or by folder name), and a disconnected mapped drive does not slow opening a library on a local disk; files-root move; unplug the files-root drive → banner, relocate; preview loops and Play in grid (and the Windows animation setting); Make a thumbnail; close the app during an import → reopen resumes it; budgets eyeballed (cold start under 1 s, RAM under 150 MB in Task Manager); folder size ≤ 120 MB.

**As built:** A `win*` publish fails unless `ffmpeg.exe`, `ffprobe.exe` and the manifest are present; other publishes are not blocked. The self-tests were run on the linux-x64 NativeAOT publish; the four Windows CI steps have never run (ts-ahp.42). After the final review: The publish output carries the licence notices; `check-publish-notices.sh` is written for the Windows publish (a linux-x64 one has no ANGLE or bundled-ffmpeg notices).

**Design:**
- Pinned values come from running the JIT test once and pasting the output into both the test and the CI step (as M1a did for `ed63ac7b…`).
- `--self-test-video` locates the tools exactly like the app (`PlatformFactory`), so it also proves the embedded manifest matches the published exes.

- [ ] **Step 1: Write the failing tests** — `SelfTestTests` (Media): `Media_self_test_prints_pinned_values`, `Blocked_loaders_are_refused`. `SelfTestsTests` (App): `Thumbs_self_test_round_trips`, `Video_self_test_with_test_ffmpeg` (`TestFfmpeg.Require()`), `Video_self_test_missing_tools_exits_2`, `Recycle_self_test` (Windows only).
- [ ] **Step 2: Run** `dotnet test --filter "FullyQualifiedName~SelfTest"` → FAIL.
- [ ] **Step 3: Implement** the self-tests, the CI steps and `docs/windows-smoke/M1.md`.
- [ ] **Step 4: Run** Step 2's command → PASS; full suite without Performance → PASS; push the branch and confirm the Windows job runs every self-test green and the artifact is ≤ 120 MB.
- [ ] **Step 5: Commit** — `bash scripts/bd-save.sh && git add .beads/ src tests .github/workflows/ci.yml docs/windows-smoke/M1.md && git commit -m "test(ts-s9p): NativeAOT self-tests on the real media, video, thumbnail and Recycle Bin paths; Windows smoke M1 (ts-s9p, ts-ahp.18)"`, then `bd close ts-s9p ts-ahp.18`.
