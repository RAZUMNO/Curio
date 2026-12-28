# M1 Library core (design spec)

- **Date:** 2026-12-10 · **Status:** approved section by section in brainstorm `ts-o4j`
- **Epic:** `ts-ahp` (M1: Library core). Frame: `.internal/specs/2026-12-09-curio-architecture-design.md`
  (§3–§7, §12 row M1, ST-n notes). This spec refines that frame; §16 lists every change
  it makes to the frame.
- **Delivery:** one spec, a plan in **two phases**, one PR per phase.
  - **M1a – store and import (headless):** Core, Data, Media without thumbnails; library
    folder, schema, migrations, backups, lock, jobs, import pipeline, all hashes,
    `known_hashes`, Import review data, trash, library check.
  - **M1b – see and find:** custom ffmpeg build, thumbnails (image and video), App screens
    (create/open library, import, grid, inspector, jobs, Import review, library check,
    settings), search, then animated grid previews and "Make a thumbnail".
  - The Windows smoke checklist `docs/windows-smoke/M1.md` runs once, after M1b.

## 1. Decisions taken in this brainstorm

| # | Decision | Rejected |
|---|---|---|
| B1 | Two phases (M1a headless, M1b UI) under one spec | one block; two milestones |
| B2 | Video thumbnails in M1 via a bundled ffmpeg/ffprobe **child process** | defer to M3; FFmpeg DLLs via P/Invoke |
| B3 | ffmpeg is a **minimal LGPL build compiled in CI** (stock LGPL builds are 74 MB zipped shared / 163 MB static, over the 120 MB budget) | optional download; raising the budget |
| B4 | Import **copies**; a per-import option sends originals to the Recycle Bin after commit | always copy; move by default |
| B5 | pHash near-matches are **held in Import review**; the batch never blocks | import and flag; modal per file |
| B6 | M1 search = **system predicates + `name:`**; the parser is built so M2 only adds tags | filters panel; full parser with tags |
| B7 | Pixel hash is **strict, "as displayed"** (EXIF rotation applied, colour profile counted) | raw pixels |
| B8 | Data access: **hand-written ADO.NET** over Microsoft.Data.Sqlite with small helpers | Dapper.AOT (DapperAOT#148: on .NET 10 interceptors are ignored and NativeAOT crashes); own source generator (may be added later) |
| B9 | pHash = 64-bit DCT pHash; near-match when Hamming distance ≤ 8 (setting) | — |
| B10 | Grid plays **preview loops** for animations and videos (setting, default on); "Make a thumbnail…" for videos and animations (user addition) | — |
| B11 | Trash lives at `<files root>/.trash/` (same volume, atomic rename) | `<Library>/trash` |

## 2. Components

The M0 projects `Core`, `Data`, `Media` are empty shells; M1 fills them. Dependency rules
stay as enforced by `ArchitectureTests` (`App → {Data, Media, …} → Core`).

| Project | M1 contents |
|---|---|
| **Core** | Domain types (`FileRecord`, `Sha256`, `Md5`, `PixelHash`, `PHash`, `ImportOutcome`), `LibraryLayout` (path = files root + `xx/` + sha256 hex + `.ext`), `IFileStore` (Windows path rules on every OS, retry with backoff on sharing violations), job scheduler (bounded `Channel`s per domain, progress, cancellation, resume from `jobs`), search AST + parser, interfaces: `ILibraryRepository`, `ISearchEngine`, `IHasher`, `IImageAnalyzer`, `IVideoProbe`, `IThumbnailStore`, `ISyncFolderDetector`, `IRecycleBin`, `IClock`. |
| **Data** | `SqliteConnectionFactory` (WAL, one writer fed by a write queue, reader pool), migration runner, repositories, query → SQL compiler, keyset id streaming, `thumbs.db` store. Small helpers: typed parameter binding, `GetInt64OrNull`-style readers, one row reader per type. |
| **Media** | Magic-byte type sniffing; streaming copy with SHA-256 + MD5 in one pass; NetVips analysis (decode, pixel hash, pHash, thumbnails, preview loops); ffprobe/ffmpeg runner (timeouts, kill process tree). |
| **App** | Create/open library, settings, import entry points, grid bound to search, inspector (file info), Jobs, Import review, Library check, "Make a thumbnail…" dialog, sync-folder banner. |
| **Tests** | New `Curio.Core.Tests`, `Curio.Data.Tests`, `Curio.Media.Tests`; existing `Curio.App.Tests`. |

Windows-only services (`IRecycleBin` via `IFileOperation`, `ISyncFolderDetector` Cloud
Files layer, Windows animation setting) have Linux fallbacks or fakes (§2 of the frame).

## 3. Library folder and lifecycle

Layout as in frame §5, with these M1 specifics:

- **Create / open.** First run shows *Create library* / *Open library*. The last library
  path is kept in `%LOCALAPPDATA%\Curio\settings.json` (app-level, source-generated
  JSON). Per-library settings live in `library.db` (`settings` table).
- **Lock.** `library.lock` is opened with `FileShare.None` and held while the library is
  open. The OS releases it if the app crashes, so it never goes stale. A second instance
  shows "This library is already open".
- **Backups.** `VACUUM INTO` a temp file in the library folder (never a sync folder), then
  move it to `library-YYYYMMDD-HHMMSS.db` in the backup folder: an atomic rename on the
  same volume, otherwise a copy to a temp name followed by a rename (a sync client may
  briefly see the temp file, but the final file is always complete). Taken before every
  migration on a non-empty DB, and daily (newest backup older than 24 h). The newest 7 are
  kept. `thumbs.db` is never backed up (disposable).
- **Start-up order (ST-M1-8).** Before the first grid paint: lock, open the DBs, run
  pending migrations (blocking, with a progress screen). The daily backup, `quick_check`
  and the library check start as low-priority jobs about 5 s after first paint and yield
  to imports and searches.
- **Locations.** Files root (default `<Library>/files`) and backup folder (default
  `<Library>/backups`) are settings. Changing the backup folder affects new backups only.
  Changing the files root runs a resumable **Move files root** job: copy each file to the
  new root and verify its SHA-256, switch the setting in one transaction, then delete the
  old copies. `.staging/` and `.trash/` move with it. While the move runs (ST-M1-11), new
  imports queue (not refused), trash and restore are disabled and the library check
  pauses; before deleting anything the move re-scans the old root for late arrivals.
- **Sync-folder and network warning.** Checked on create, on open and whenever a location
  setting changes, for `library.db`/`thumbs.db` (warning: WAL is unsafe there) and for the
  files root (informational until `ts-tm3`). Detection is layered; the first hit wins:
  1. Windows Cloud Files API: `CfGetSyncRootInfoByPath` succeeds for paths under a
     registered sync root (OneDrive, Dropbox, iCloud and other Cloud Files providers).
  2. Known clients that do not register sync roots: Google Drive for desktop (its virtual
     drive and mirror folders), Yandex Disk, MEGA, read from each client's own settings.
     The exact locations are confirmed against current client versions while implementing,
     and one smoke-checklist item covers it.
  3. `GetDriveType == DRIVE_REMOTE`, UNC paths, mapped drives.
  4. Fallback: a path segment matching known folder names (`OneDrive*`, `Google Drive`,
     `My Drive`, `Dropbox`, `YandexDisk`, `Yandex.Disk`, `MEGA`, `iCloudDrive`, `pCloud*`).
  On Linux only layers 3–4 run. The result is a non-blocking banner with an explanation;
  it never prevents opening.
- **Import sources (M1).** Drag and drop onto the window, *Add files…*, *Add folder…*
  (recursive; skips hidden and system entries; does not follow junctions or symbolic
  links), and Ctrl+V of copied files. URL import arrives in M4.

## 4. Schema (`library.db`, migration 0001)

All tables are `STRICT`. Times are UTC Unix milliseconds. Hashes are raw bytes (hex only
for display and search input).

```sql
CREATE TABLE settings (key TEXT PRIMARY KEY, value TEXT NOT NULL) STRICT;

CREATE TABLE files (
  id                 INTEGER PRIMARY KEY AUTOINCREMENT,   -- never reused: a purged file's id names no other file
  sha256             BLOB    NOT NULL CHECK (length(sha256) = 32),
  storage            TEXT    NOT NULL DEFAULT 'store' CHECK (storage IN ('store', 'linked')),
  ext                TEXT    NOT NULL,             -- canonical, lowercase, no dot
  md5                BLOB    NOT NULL CHECK (length(md5) = 16),
  size               INTEGER NOT NULL,
  mime               TEXT    NOT NULL,
  width              INTEGER, height INTEGER,
  duration_ms        INTEGER, frame_count INTEGER,
  has_audio          INTEGER CHECK (has_audio IN (0, 1)),
  phash              INTEGER,                      -- 64-bit DCT pHash (signed storage)
  pixel_hash         BLOB    CHECK (pixel_hash IS NULL OR length(pixel_hash) = 32),
  pixel_hash_decoder TEXT,
  thumb_time_ms      INTEGER,                      -- user-chosen thumbnail frame (§7.4)
  status             TEXT    NOT NULL DEFAULT 'inbox'
                             CHECK (status IN ('inbox', 'archived', 'trashed')),
  restore_status     TEXT    CHECK (restore_status IN ('inbox', 'archived')),
  trashed_at         INTEGER,
  decode_state       TEXT    NOT NULL DEFAULT 'ok'
                             CHECK (decode_state IN ('ok', 'unsupported', 'quarantined')),
  imported_at        INTEGER NOT NULL,
  modified_at        INTEGER NOT NULL,
  disk_mtime         INTEGER NOT NULL,             -- last-write time of the stored file
  motw_zone          INTEGER                       -- source's Mark of the Web zone (ST-M1-10)
) STRICT;
CREATE UNIQUE INDEX ux_files_sha256_store ON files(sha256) WHERE storage = 'store';
CREATE INDEX ix_files_md5      ON files(md5);
CREATE INDEX ix_files_pixel    ON files(pixel_hash) WHERE pixel_hash IS NOT NULL;
CREATE INDEX ix_files_imported ON files(status, imported_at DESC, id DESC);
-- Indexes for size / width / height / duration / mime sorts and predicates are chosen by
-- the M1b search benchmark bead and added in the same migration series.

CREATE TABLE file_names (
  id         INTEGER PRIMARY KEY,
  file_id    INTEGER NOT NULL REFERENCES files(id) ON DELETE CASCADE,
  name       TEXT    NOT NULL,                     -- as arrived (≤ 1024 chars); display only, never a path
  source     TEXT    NOT NULL CHECK (source IN ('import', 'download', 'site')),
  first_seen INTEGER NOT NULL,
  UNIQUE (file_id, name, source)
) STRICT;
CREATE VIRTUAL TABLE file_names_fts USING fts5(
  name, content = 'file_names', content_rowid = 'id', tokenize = 'trigram');
-- + insert/delete triggers keeping file_names_fts in sync

CREATE TABLE known_hashes (
  algo                TEXT    NOT NULL CHECK (algo IN ('sha256', 'md5', 'pixel')),
  hash                BLOB    NOT NULL,
  status              TEXT    NOT NULL CHECK (status IN
                        ('in_library', 'replaced', 'same_pixels', 'deleted', 'ignored')),
  file_id             INTEGER REFERENCES files(id) ON DELETE SET NULL,
  replaced_by_file_id INTEGER REFERENCES files(id) ON DELETE SET NULL,
  phash               INTEGER,
  do_not_reimport     INTEGER NOT NULL DEFAULT 0 CHECK (do_not_reimport IN (0, 1)),
  first_seen          INTEGER NOT NULL,
  note                TEXT,
  PRIMARY KEY (algo, hash)
) STRICT, WITHOUT ROWID;
-- Deleting a files row (purge) nulls these references (ON DELETE SET NULL); without the indexes that scans the table.
CREATE INDEX ix_known_hashes_file        ON known_hashes(file_id)             WHERE file_id IS NOT NULL;
CREATE INDEX ix_known_hashes_replaced_by ON known_hashes(replaced_by_file_id) WHERE replaced_by_file_id IS NOT NULL;

CREATE TABLE import_review (
  id            INTEGER PRIMARY KEY AUTOINCREMENT,   -- never reused: a stale review id addresses no newer item
  kind          TEXT    NOT NULL CHECK (kind IN ('near_match', 'previously_deleted', 'in_trash')),
  staged_name   TEXT    NOT NULL UNIQUE,           -- file name inside .staging/
  sha256 BLOB NOT NULL, md5 BLOB NOT NULL, size INTEGER NOT NULL,
  mime TEXT NOT NULL, ext TEXT NOT NULL,
  width INTEGER, height INTEGER, duration_ms INTEGER, frame_count INTEGER, has_audio INTEGER,
  phash INTEGER, pixel_hash BLOB, pixel_hash_decoder TEXT,
  motw_zone     INTEGER,                         -- source's Mark of the Web zone, kept through Import anyway
  decode_state  TEXT    NOT NULL DEFAULT 'ok'
                        CHECK (decode_state IN ('ok', 'unsupported', 'quarantined')),
  arrival_name  TEXT    NOT NULL,
  source_path   TEXT,                              -- informational only
  match_file_id INTEGER REFERENCES files(id) ON DELETE SET NULL,   -- near_match: the nearest file; in_trash: the trashed file
  match_hash    BLOB,                              -- sha256 of a deleted match
  distance      INTEGER,
  created_at    INTEGER NOT NULL
) STRICT;
CREATE INDEX ix_import_review_sha ON import_review(sha256);   -- a held file is not held twice
CREATE INDEX ix_import_review_match ON import_review(match_file_id) WHERE match_file_id IS NOT NULL;   -- purge: SET NULL without a scan

CREATE TABLE jobs (
  id          INTEGER PRIMARY KEY,
  type        TEXT    NOT NULL,
  payload     TEXT    NOT NULL,                    -- JSON, source-generated serializer
  state       TEXT    NOT NULL CHECK (state IN ('queued', 'running', 'done', 'failed', 'cancelled')),
  outcome     TEXT,                                -- ImportOutcome for import jobs
  priority    INTEGER NOT NULL DEFAULT 0,
  attempts    INTEGER NOT NULL DEFAULT 0,
  last_error  TEXT,
  batch_id    INTEGER,
  created_at  INTEGER NOT NULL,
  updated_at  INTEGER NOT NULL
) STRICT;
CREATE INDEX ix_jobs_state ON jobs(state, priority DESC, id);

CREATE TABLE findings (                             -- library check results (§8)
  id       INTEGER PRIMARY KEY,
  kind     TEXT    NOT NULL CHECK (kind IN ('missing', 'hash_mismatch', 'unknown_in_trash', 'check_failed', 'move_leftovers')),
  file_id  INTEGER REFERENCES files(id) ON DELETE CASCADE,
  path     TEXT,
  detail   TEXT,
  found_at INTEGER NOT NULL
) STRICT;
CREATE UNIQUE INDEX ux_findings ON findings(kind, ifnull(file_id, -1), ifnull(path, ''));
CREATE INDEX ix_findings_file ON findings(file_id) WHERE file_id IS NOT NULL;   -- purge CASCADE and per-file clears
```

Notes:
- `known_hashes` gets one row per algorithm for every stored file. An MD5 collision with a
  different SHA-256 (only possible adversarially) keeps the first row and logs the clash.
- Purging a trashed file deletes its `files` row; its `known_hashes` rows keep the pHash so
  near-match still sees deleted files.
- Finished import jobs are deleted when their batch report is dismissed; failed ones stay
  until then.
- `name:` with fewer than 3 characters falls back to `LIKE` (trigram needs 3).
- `findings` keeps one row per problem (`ux_findings`): a re-check adds no duplicate (the
  first `found_at` stays) and clears rows whose problem is gone. The library check (§8) and
  its Fix actions use it. `move_leftovers` (no file, no path, detail = the old root) says a
  files-root move kept old copies it could not prove are copied; it goes when that cleanup
  finishes.
- Importing bytes already waiting in `import_review` ends as `HeldForReview`
  (`already_held`) without a second row.

**`thumbs.db`** (own migrations, disposable):

```sql
CREATE TABLE thumbs (
  file_id     INTEGER NOT NULL,
  kind        TEXT    NOT NULL CHECK (kind IN ('t256', 't768', 'loop')),
  data        BLOB    NOT NULL,                    -- WebP (animated for 'loop')
  width       INTEGER NOT NULL, height INTEGER NOT NULL,
  source_key  TEXT    NOT NULL,                    -- sha256 hex + thumb_time_ms + generator version
  last_access INTEGER NOT NULL,
  PRIMARY KEY (file_id, kind)
) STRICT;
```

A row whose `source_key` no longer matches is stale and is regenerated.

**Connections.** `journal_mode=WAL`, `synchronous=NORMAL`, `foreign_keys=ON`,
`busy_timeout=5000`, `temp_store=MEMORY`. A power cut can lose the last commit; the staged
file is then removed by the library check (§8).

**Migrations.** Numbered embedded `NNNN_<name>.sql` per database. Each runs in its own
transaction and sets `PRAGMA user_version`. A backup is taken first when the DB is not
empty. A DB whose `user_version` is newer than the app knows is refused with a clear
message (no downgrade). Tests migrate from empty and from each earlier version's sample DB.

## 5. Import pipeline

Each file is one resumable `import` job; a drop or folder is one batch.

1. **Copy and hash.** Stream the source into `.staging/<guid>.part`, computing SHA-256 and
   MD5 in the same pass, then flush. If the source's size or last-write time changed during
   the copy, retry once, then fail with *Source changed while importing*. Then rename the
   staged file to `.staging/<sha256>.<ext>` (ST-M1-1), so a staged file can always be
   matched to its DB row or review item by name.
   **In-flight hashes (ST-M1-2).** The pipeline keeps in-flight sets of SHA-256 and pixel
   hashes. A job whose hash is already in flight waits for the first one, then resolves as
   *AlreadyInLibrary* or *SamePixels* (keeping its arrival name). A unique-index conflict
   at commit fails only that file, which is retried as a duplicate; it never fails the batch.
2. **Known SHA-256** (lookup in `known_hashes`):
   - `in_library` / `same_pixels`: add the arrival name to `file_names` of the target file,
     drop the staged copy → outcome *AlreadyInLibrary* / *SamePixels*. When the target file is
     in the Trash: analyze (step 4), keep staged, add an `import_review` row of kind `in_trash`
     (`match_file_id` = the trashed file), record nothing else → *HeldForReview* (see Build
     amendments). The hold's commit reads the target again: one restored meanwhile, or (for a
     `same_pixels` SHA-256) a live file with its pixels, takes the newcomer as above.
   - `replaced`: drop the staged copy → *OriginalExists* with a link to
     `replaced_by_file_id`.
   - `deleted` with `do_not_reimport`: keep staged, add an `import_review` row of kind
     `previously_deleted` → *HeldForReview*.
   - `ignored`: drop → *Skipped(ignored)*.
3. **Sniff and probe.** Type from magic bytes; `ext` is the canonical extension of the
   sniffed type. Unknown types keep the arrival extension, sanitized (lowercase ASCII
   alphanumerics, at most 10 characters, else `bin`), with `decode_state = unsupported`.
   Executable and script types (Windows' dangerous-extension list: `exe`, `com`, `scr`,
   `bat`, `cmd`, `ps1`, `vbs`, `js`, `jse`, `wsf`, `hta`, `lnk`, `url`, `msi`, `dll`, `cpl`,
   `reg`, …) are stored with on-disk extension `bin`; the real extension stays in the
   arrival name (ST-M1-10). The source's Mark of the Web zone (`Zone.Identifier`), if any,
   is recorded in `files.motw_zone`.
   Dimensions and frame count come from the header. Above the pixel limit (default
   268 MP **per frame**) there is no full decode: no pixel hash, and thumbnails only where
   libvips can shrink on load. Animations above the total work cap (default 2 gigapixels
   across all frames, a setting) are imported without a pixel hash (ST-M1-5).
4. **Analyze images.** Write the quarantine marker (§9.3), then (ST-M1-5):
   (a) one **streaming full decode** (libvips sequential access, EXIF orientation applied)
   feeds rows frame by frame straight into the pixel hash (§6.1), so memory stays about one
   frame per worker; (b) one **shrink-on-load** read produces the pHash (§6.2) and the
   256 px thumbnail (§7.1). libvips cannot feed one sequential stream into two sinks, and
   the shrink read is usually cheaper than a full decode. Videos: ffprobe and the
   thumbnail frame instead (§7.2).
5. **Same pixels?** If `known_hashes(pixel, h)` is `in_library`: insert the newcomer's
   SHA-256 and MD5 as `same_pixels` → that file, add the arrival name, drop the staged
   copy → *SamePixels*. When that file is in the Trash: hold the newcomer as `in_trash`
   instead, as in step 2, unless a live file has those pixels (stored after the holder was
   trashed): the oldest one takes the newcomer and, as §8's hand-over does, the pixel-hash and
   `same_pixels` rows of the trashed holder.
6. **Near-match?** Compare the pHash with every known pHash (stored files and deleted
   hashes) using an in-memory `long[]` and `BitOperations.PopCount` (~1 ms at 500k). A
   distance ≤ threshold adds an `import_review` row (kind `near_match`, nearest match and
   distance) and keeps the bytes staged → *HeldForReview*. Each analyzed pHash joins the scan
   at once, so a near-twin later in the same batch is held too (ST-M1-2). Files without a
   pHash (undecodable, over the limits, quarantined) and **low-detail** images (ST-M1-6:
   AC energy of the DCT block below a floor, tuned on a fixture set of flat, line-art and
   photo images; a setting) skip this step; exact and pixel matches still catch their copies.
7. **Commit, then rename.** Insert `files`, `file_names` and the `known_hashes` rows (SHA-256, MD5, and the pixel hash when there is one) in
   the writer's batch transaction (up to 64 files or 200 ms), then rename each staged file
   to `files/xx/<sha256>.<ext>` and record `disk_mtime`. Thumbnail rows are written to
   `thumbs.db` after the commit → *Imported*.
8. **Delete originals (optional, per import, remembered).** Send the source to the Recycle
   Bin only when the library keeps its exact bytes or identical pixels: outcomes
   *Imported*, *AlreadyInLibrary*, *SamePixels*, *HeldForReview* (bytes are staged).
   Never for *OriginalExists*, *Skipped* or *Failed*, nor for an import an `in_trash` row holds
   (also `already_held`): the library's copy is in the Trash and Discard drops the staged one.
   **Never a permanent delete (ST-M1-3):** `IFileOperation` with `FOFX_RECYCLEONDELETE` and
   no UI, which fails instead of deleting when the volume cannot recycle (removable, network,
   bin off or full). The original is then kept and the report says "kept N originals: this
   drive has no Recycle Bin". The import dialog shows this note up front for such sources.

**Import review actions.** *Import anyway* resumes the job at step 7 with the staged bytes.
*Skip* deletes the staged copy and records the SHA-256 as `ignored` (not when the library
holds those bytes by then; see Build amendments). An `in_trash` row offers *Restore now*
(restore the trashed file as §8 does, then resolve the newcomer against it as step 2 or 5
would: add the name, record other bytes as `same_pixels`, drop the staged copy; a file
purged meanwhile means Import anyway), *Discard* (drop the row and the staged copy, record
nothing) and *Later* (the row stays). No action deletes a staged copy that is the last copy
of a library file with those bytes: it becomes that file (see Build amendments). On an
`in_trash` row Import anyway restores and Skip discards. A side-by-side peek
shows the newcomer next to the match at 768 px. (The full compare UI is M7.)

**Concurrency.** Copy/hash: 2 I/O workers. Decode: one worker per core. All writes go
through the single writer. The UI thread only renders.

**Outcomes.** `Imported`, `AlreadyInLibrary`, `SamePixels`, `OriginalExists`,
`HeldForReview`, `Skipped(reason)`, `Failed(reason)`. Each batch ends with a summary toast
and a report in Jobs.

## 6. Hashes

### 6.1 Pixel hash (strict, "as displayed")

SHA-256 over this byte sequence:

1. Format tag `TSPH1`.
2. Width, height (one frame, after EXIF orientation), frame count (int32 LE each); per
   frame its delay in ms (animations).
3. Bit depth per sample (8 or 16), colour-band count after normalization (3 = RGB,
   4 = CMYK) and alpha flag (0 or 1), int32 LE each.
4. Pixels of every frame, after EXIF orientation, row-major, little-endian samples.
5. SHA-256 of the embedded ICC profile bytes, or 32 zero bytes when there is none **or
   when the profile is standard sRGB** (ST-M1-7): primaries, white point and tone curves
   match sRGB IEC 61966-2.1 within a tight tolerance, whatever its bytes. Any other profile
   (Display P3, Adobe RGB, camera profiles) counts.

Normalization so representation-only differences still match: palette → RGB(A) (libvips
does this on load); greyscale → RGB; an alpha band that is fully opaque is dropped. Bit
depth is not changed (8-bit and 16-bit versions stay different).

`pixel_hash_decoder` = `libvips/<version>/<loader>` (for example
`libvips/8.18.3/jpegload`). When the running decoder id differs from the stored one for a
lossy loader (JPEG, HEIF/AVIF, lossy WebP, JXL), a low-priority background job recomputes
the hash and updates `files` and `known_hashes`. PNG, GIF, BMP and lossless WebP/TIFF keep
theirs.

Files without a pixel hash: videos, types we cannot decode, images over the pixel limit,
quarantined files, images in float, signed or non-RGB/CMYK colour spaces (e.g. scRGB, Lab,
XYZ) or with extra channels beyond one alpha band.

Build amendment, M1a Task 9 review (2026-12-10): item 3 carries the colour-band count and
an alpha flag instead of one total band count, so CMYK and RGB with a kept alpha band no
longer collide (TSPH1 kept: no library existed yet; the layout is frozen from the first
release). Only 8/16-bit unsigned sRGB, grey or CMYK decodes are hashed; float, signed and
other colour spaces get no pixel hash instead of a lossy cast. A file is animated only when
its loader reports frame delays (GIF, WebP, JXL); a multi-page TIFF or multi-image HEIF/AVIF
(more than one page, no delays) is a still described by the page libvips opens by default (the
first page; for HEIF the primary image), which also gives its pHash, and it has **no pixel hash**:
a hash of one page would make files that differ only on a later page the same pixels (M1a final
review, 2026-12-13). An APNG (a PNG with an `acTL` chunk before its first `IDAT`) is the same case:
libvips reads only its default image, which gives its pHash, and it has no pixel hash. The check walks the
chunk headers from the file, trusting no length past its end, and treats a PNG whose chunks cannot be
walked to the first `IDAT` as one (M1a final review round 2, 2026-12-13). EXIF orientation applies to
every frame of an animation.

### 6.2 pHash

Classic DCT pHash: oriented image → greyscale → 32×32 → 2-D DCT → take the top-left 8×8
coefficients → compute their median excluding the DC term → one bit per coefficient
(above the median = 1) → 64 bits. The DCT is the plain (unnormalised) DCT-II, and coefficients that are
only rounding noise (below 1e-9 of the DC term) count as 0, so flat images hash identically on every OS. Bit `i`
(value `1 << i`, row-major over the 8×8 block, DC = bit 0) is the persistent layout. Stored as `INTEGER` (signed). Videos use the automatic thumbnail
frame, never the user's chosen one (§7.4). Near-match threshold: Hamming distance ≤ 8
(setting).

The near-match scan runs over an in-memory index of every pHash the library knows (stored
files, deleted files, and newcomers held in Import review): 16 bytes per stored-file entry (about 8 MB
at 500,000); a remembered hash without a file costs ≈ 100–120 bytes. It loads in the background when an
import starts and is dropped after 5 minutes without imports, so it costs no idle RAM (plan stress-test).

## 7. Thumbnails and video

### 7.1 Images

- `t256`: fit in 256×256, WebP quality 80, made at import from the analysis decode.
  Animated files use the first frame.
- `t768`: made on demand when tiles grow past 256 px or for the Import review peek.
  `t768` and `loop` rows share one LRU cap (default 2 GB, setting); access times are
  flushed in batches.
- A missing or stale thumbnail is regenerated from the stored file when needed.
- `t256` is never evicted: about 8–15 KB per file (≈ 0.5 GB at 50k files, ≈ 5 GB at 500k).
  Settings shows the thumbnail cache size and offers **Rebuild thumbnails** (ST-M1-11).

### 7.2 Video (custom ffmpeg)

- **Build.** A CI workflow cross-compiles ffmpeg and ffprobe for win-x64 (mingw on Linux)
  from a pinned FFmpeg release tarball (SHA-256 verified): all decoders, demuxers and
  parsers; `file` and `pipe` protocols only; encoders `png` and `rawvideo`; muxers
  `image2pipe` and `rawvideo`; filters needed for seeking and scaling (`scale`, `format`,
  `fps`, `select`, `trim`, `setpts`); dav1d for AV1; libjxl (BSD) for JPEG XL; FFmpeg ≥ 7.1
  so HEIF tile grids decode (§7.5); no network, no autodetect. LGPL
  only (no `--enable-gpl`/`--enable-nonfree`). Output is cached by a hash of the
  configuration. Target size 10–25 MB; the size check enforces the 120 MB total. The
  licence notice and the exact source and configure line ship with the app.
- **Probe.** `ffprobe -of json` (source-generated parser): duration, size, audio, frame
  count when cheap. Timeout 10 s.
- **Frame.** The automatic thumbnail frame is at 10% of the duration (first frame for clips
  under 1 s). `ffmpeg` writes PNG to stdout; libvips makes `t256`, `t768` and the pHash.
  Timeout 20 s.
- On timeout or crash the process tree is killed and the file is stored with
  `decode_state = unsupported` and a video tile.
- Linux tests use a fake runner; one integration test runs only when `ffmpeg` is on PATH.

### 7.3 Preview loops (user addition)

- `loop` = animated WebP at tile size, about 10 fps. GIF/animated WebP/APNG: the
  animation up to its first 10 s. Video: four 1-second moments at 20/40/60/80% of the
  duration (fewer for short clips). ffmpeg emits raw frames; libvips encodes the WebP.
- Made by a background job after import, below thumbnail priority; stored under the LRU
  cap and regenerated on demand.
- Grid playback: only visible tiles; each tile keeps its current frame and decodes the next
  off the UI thread on one shared timer (SkiaSharp `SKCodec` frame decoding); tiles that play
  keep playing while the grid scrolls, and a tile that has been in view for 300 ms gets its loop
  although the grid still moves (a fling starts nothing for the tiles that rush past). Still
  thumbnails of tiles in view come first: loops wait for them, not for those of the rows
  realized around the view. While the grid moves only stored loops are read; one that is still to be
  made is made once the grid rests. Playback pauses when the window is minimized.
- Setting **Keep playing while scrolling** (on by default, for a PC that stutters): off, the
  playing tiles hold the frame they show, nothing is decoded and no new loop is read, and 200 ms
  after the last scroll they go on from that frame. It has no effect with *Play in grid* Off.
- Setting **Play in grid**: Off / GIFs only / GIFs and videos. Default *GIFs and videos*,
  or *Off* when Windows "Animation effects" is off.
- Budget: decoded preview frames ≤ 64 MB (tested). The architecture spec's idle-RAM
  budget (< 150 MB) is measured with playback off.

### 7.4 Make a thumbnail (user addition)

- Videos and animations: right-click → **Make a thumbnail…** opens a dialog with a time
  slider (frame steps for animations) and a live preview. **Use this frame** stores
  `files.thumb_time_ms` and regenerates `t256`/`t768`; **Reset to automatic** clears it.
- The pHash stays on the automatic frame so copies of one video still match.
- The M3 viewer later adds a "use current frame" button on the same service.

### 7.5 Image decode fallback (plan stress-test, `ts-8et`)

- The bundled libvips (NetVips.Native 8.18.8) has no BMP or JPEG XL reader, and its HEIF
  reader may lack the HEVC decoder that HEIC (iPhone photos) needs. M1a Task 1 records
  which formats really decode on Linux and on Windows NativeAOT in `docs/media-formats.md`.
- M1b: a sniffed image that libvips reports as unsupported is decoded with ffmpeg instead.
  One RGBA frame, with EXIF orientation / display matrix applied, feeds the pixel hash
  (decoder id `ffmpeg/<version>/<decoder>`), the pHash and the thumbnails. A pixel-hash
  recompute runs when the ffmpeg version changes, as for libvips (§6.1).
- Until M1b, such files are stored with `decode_state = unsupported` (SHA-256 and MD5 only).

### 7.6 SVG (user decision in the plan stress-test)

- Sniffed in M1a: after an optional BOM, whitespace, XML declaration, comments and doctype,
  the first element is `<svg` → `image/svg+xml`, ext `svg`, kind *vector*. M1a stores and
  names it; M1b renders it.
- Rendered with libvips' SVG reader **from memory only** (source/buffer variants). The
  file-path variant stays blocked (§9.3), so an SVG cannot reference other files on disk.
- One render at a fixed size (longest side 1,024 px, transparency on white), under the
  decode memory gate and quarantine marker, feeds the pHash and `t256`/`t768`.
- No pixel hash: the picture depends on render size and installed fonts. Exact copies are
  caught by SHA-256.

## 8. Trash and library check

- **Trash.** Del sets `status = trashed` (remembering `restore_status`, setting
  `trashed_at`) in the DB, then moves the file to `<files root>/.trash/<sha256>.<ext>`.
  Restore reverses both. A purge job removes files trashed longer than N days (default 30)
  and their `files` rows, and marks their hashes `deleted`; `do_not_reimport` is set when
  "Remember deleted files" is on (default on). Trashed files appear only in the Trash view.
  The user can also delete from the Trash at once, the selected files or all of them
  (`2026-12-27-trash-delete-design.md`).
- **Startup check (incremental, background slices).**
  - `.staging/` first (ST-M1-1): a `<sha256>.<ext>` whose `files` row exists but whose store
    file is missing is renamed into place (finishing a commit interrupted by a crash). An
    entry is deleted only once no DB row, running job or `import_review` row needs it.
  - Each shard `files/xx/`: compare the directory with the DB. A stored file without a row
    is re-imported through the pipeline (its name is its hash, so this is safe). A row
    without a file is reported as missing. A file whose size or last-write time differs
    from the DB is rehashed; a mismatch is reported.
  - Nothing is deleted automatically except unreferenced staging entries.
- **Check library (on demand).** Re-verifies the SHA-256 of every stored file as a job with
  progress; results go to the Library check panel.

## 9. Errors, crash safety, security

### 9.1 Errors
- Typed import outcomes (§5); failures carry a localized reason.
- Disk full: the import queue pauses with a banner; staged files are kept; resume retries.
  Before each copy the pipeline checks free space: below the file's size plus a 256 MB
  reserve (or below 256 MB beside `library.db`) the queue pauses before copying.
- Sharing violations: `IFileStore` retries with backoff, then fails the job (retryable).
- After start-up (§3), `PRAGMA quick_check` runs in the background; on failure a banner offers to
  restore the newest backup (the current DB is kept beside it, renamed).

### 9.2 Write order
Frame §7 (ST-3) unchanged: staging → flush → commit → atomic rename; delete = mark in DB,
then move. Tests stop the real code dead at named crash points after each step (a
test-only hook, a no-op in the app), reopen the library and assert that start-up repair
and the library check leave it consistent.

### 9.3 Untrusted files
- Header-first limits (§5 step 3); libvips operation cache disabled and per-decode memory
  capped.
- Reader allowlist (plan stress-test): operations libvips marks untrusted are blocked, and
  every loader except JPEG, PNG, GIF, WebP, TIFF, HEIF, JPEG XL and SVG-from-memory is
  blocked. The loader libvips picks must match the sniffed type, else the file is
  `unsupported`. The quarantine marker is written before the header probe.
- Quarantine: each decode worker writes the staged name or file id to
  `<Library>/.decoding/<worker>` before native decoding and clears it after. A process
  crash leaves the page cache intact, so no fsync is needed. On start, any non-empty
  marker marks that item `quarantined` (stored without decode-based hashes or thumbnail).
- ffmpeg/ffprobe: started by full path from the app folder (never PATH), SHA-256 checked at
  startup, arguments passed as an argument list (no shell), inputs prefixed `file:` and
  `-protocol_whitelist file,pipe`.
- Arrival names are display-only; store paths derive from hashes only; all paths follow
  Windows rules on every OS. Names are stored as they arrived (capped at 1,024 characters);
  the display layer strips C0/C1 control and bidi-formatting characters (U+202A–U+202E,
  U+2066–U+2069, U+200E/F) and shows the real extension separately (ST-M1-10).
- Executable and script types are stored as `.bin` (§5 step 3). **Rule for M3:** "Open
  with" never launches them (reveal in Explorer only). **Rule for M2/M3:** export and
  open-externally re-apply the recorded `motw_zone` so SmartScreen and Office still warn.
- ffmpeg CI build supply chain: every source tarball (FFmpeg, dav1d, zlib) and the build
  image are pinned by SHA-256; the workflow has read-only permissions and no secrets; the
  app verifies the resulting exe hashes.

## 10. UI (M1b)

- **Shell.** Sidebar: Inbox, All files, Trash (Folders and others stay placeholders).
  Centre: search bar over the grid. Right: inspector with file info (type, dimensions,
  size, duration, dates, every arrival name, and every known hash of the file with its
  status). Status bar: file count and job
  activity.
- **Grid.** Search streams matching ids in keyset chunks (first chunk paints at once; the
  full id list is about 4 MB at 500k files), so the scrollbar and End are exact. Tile data
  and thumbnails load for the visible range; decoded thumbnails are cached in memory
  (LRU, default 128 MB). A new search reaches the grid as a reset and scrolls to the top
  (fixes `ts-ahp.1`). Badges: video duration, animation, type for undecodable files.
  Sorts: imported (default, newest first), size, resolution, duration; ascending or
  descending.
- **Panels.** Jobs (progress, cancel, batch reports), Import review (newcomer beside its
  match, Skip / Import anyway / peek), Library check (findings).
- **Settings.** Files root, backup folder, trash days, remember deleted files, near-match
  threshold, pixel limit, thumbnail cache cap, Play in grid, Keep playing while scrolling.
- All text in `Strings.resx`; colours, sizes and spacing from `Themes/Tokens.axaml`;
  compiled bindings only.

## 11. Search

- **Grammar (Core).** Terms separated by spaces are ANDed; `-term` negates; `( a | b )` is
  OR. Predicates: `type:image|video|animation|<format>`, `width:` / `height:` with
  `= < > <= >=`, `size:` (`kb`, `mb`, `gb`), `duration:` (`s`, `m`, `h`),
  `inbox`, `archived`, `trashed`, `imported:` (date `YYYY-MM-DD` or relative `7d`, `3m`),
  `md5:<hex>`, `sha256:<hex>`, `pixel:<hex>`, `name:<text>` or `name:"text with spaces"`.
- **Hash predicates resolve through `known_hashes` (ST-M1-9):** the file itself
  (`in_library`), the kept copy (`same_pixels`) or the original (`replaced`). A `deleted`
  hash matches nothing, and the search bar says "You deleted this file on <date>".
- A bare word shows the hint "Tag search arrives in M2; use name: to search file names" and
  matches nothing, so its meaning does not change when tags arrive. An unknown predicate
  or bad value marks its chip with an error, never an empty result.
- **Compiler (Data).** AST → parameterized SQL (values are never concatenated) → keyset
  stream of ids in the chosen sort with `(sort_key, id)` as the seek key.

## 12. Testing and budgets

- TDD per bead. Media fixtures are generated in tests with libvips (rotated JPEG, PNG with
  and without ICC profile, opaque RGBA vs RGB, palette PNG, 16-bit PNG, animated GIF);
  a few tiny videos are checked in. Pixel-hash and pHash golden values are pinned.
- Data: temp-file DBs; migrations from empty and from each earlier version.
- Write-order fault injection (§9.2); quarantine simulation (marker left behind).
- App: headless view-model tests and PNG snapshots for grid tiles, Import review, the
  thumbnail dialog and the sync banner.
- **Benchmarks** (`Category=Performance`, synthetic 500k-file library): first page of a
  predicate query < 30 ms; full id list < 200 ms; cold start to first grid paint < 1.0 s
  (measured on a library that is due for a backup);
  idle RAM < 150 MB with playback off; preview frames ≤ 64 MB; import throughput
  reported (no budget yet). Results recorded in `docs/benchmarks/m1-library.md`.
- Windows CI: full suite, NativeAOT publish (NetVips included), size check with ffmpeg.
- **NetVips AOT proof first (ST-M1-4):** the first Media bead of M1a adds a decode-and-hash
  call that the Windows CI job publishes with NativeAOT and runs on a sample image. If it
  fails, the fallback (SkiaSharp for JPEG/PNG/WebP/GIF; AVIF/HEIF/JXL unsupported until
  fixed) needs the user's approval before work continues.

## 13. Phase content (for the plan)

- **M1a:** NetVips NativeAOT proof (first Media bead); test projects; Core types and `LibraryLayout`; `IFileStore`; connection factory
  + writer queue; migrations + backups; lock; settings; job scheduler; copy+hash;
  sniffing; NetVips analysis (pixel hash, pHash, decode limits, quarantine) without
  thumbnails; import pipeline and outcomes; `known_hashes`; Import review data and
  actions; delete originals (`IRecycleBin`); trash; library check; Move files root;
  sync-folder detector.
- **M1b:** ffmpeg CI build; video probe and frame; thumbnails and
  `thumbs.db`; create/open library UI; import UI; grid wired to search (incl. `ts-ahp.1`);
  search parser and compiler; inspector; Jobs, Import review and Library check panels;
  settings UI; benchmarks; Windows smoke M1; then preview loops, grid playback, Make a
  thumbnail, the image decode fallback via ffmpeg (§7.5), and SVG rendering (§7.6).

## 14. Out of scope for M1

Tags, URLs, folders, relations, archive action and bulk edit (M2); viewer and video
playback (M3); URL import (M4); compare UI (M7); linked folders (M11); files root inside a
sync folder (`ts-tm3`).

## 15. Settings defaults

| Setting | Default |
|---|---|
| Files root | `<Library>/files` |
| Backup folder | `<Library>/backups` (keep 7) |
| Trash purge | 30 days |
| Remember deleted files | on |
| Near-match threshold | Hamming ≤ 8 |
| Low-detail floor | 0.02 on the scale unnormalised DCT AC energy / (32·255): 0 = flat, photos ≈ 1.5–2.5, valid 0–16 |
| Pixel limit | 268 MP |
| Thumbnail cache cap (`t768` + loops) | 2 GB |
| In-memory thumbnail cache | 128 MB |
| Play in grid | GIFs and videos (Off if Windows animations are off) |
| Keep playing while scrolling | on |
| Delete originals after import | off (remembered per user) |

## 16. Changes to the architecture spec

- §3: Dapper.AOT vs hand-written ADO decided: hand-written (B8).
- §3/§13: M1 bundles a minimal custom LGPL ffmpeg/ffprobe (B2, B3); M3 still decides
  whether libmpv shares one FFmpeg.
- §5 [D], approved in this brainstorm: trash at `<files root>/.trash/` (B11); `thumbs.db`
  also holds preview loops; `.decoding/` quarantine markers in the library root.
- §6: `files` gains `ext`, `thumb_time_ms`, `restore_status`, `trashed_at`, `motw_zone`;
  `import_review` table; the M11 columns (`linked_root_id`, `rel_path`) arrive with M11.
- §7: idle-RAM budget measured with grid playback off; preview frames have their own
  64 MB cap.
- §13 M1 items resolved here: data access (B8), DDL (§4), pHash variant and threshold
  (§6.2), pixel-hash details (§6.1).

## Stress Test Results: M1 library core (`ts-stk`)

### Resolved Decisions
- **ST-M1-1 Crash between commit and rename:** staged files are renamed to
  `.staging/<sha256>.<ext>` after hashing; the startup check finishes interrupted renames
  before reporting anything missing; staging cleanup deletes only unreferenced entries.
- **ST-M1-2 Duplicates within one import:** in-flight SHA-256 and pixel-hash sets; later
  twins resolve as duplicates; analyzed pHashes join the near-match scan at once; a
  unique-index conflict fails one file, never the batch.
- **ST-M1-3 No Recycle Bin:** `FOFX_RECYCLEONDELETE` without UI; when a volume cannot
  recycle, the original is kept and reported. Never a permanent delete.
- **ST-M1-4 NetVips under NativeAOT:** proven by the first M1a Media bead on Windows CI;
  a fallback needs the user's approval.
- **ST-M1-5 Animation memory:** streaming pixel hash (one frame per worker); pixel limit
  per frame; 2-gigapixel total work cap; pHash and thumbnail from a separate
  shrink-on-load read.
- **ST-M1-6 Near-match false alarms:** low-detail images (low DCT AC energy) skip the hold.
- **ST-M1-7 sRGB vs no profile:** a standard sRGB profile hashes like no profile.
- **ST-M1-8 Cold start:** only lock, open and migrations precede first paint; backup,
  `quick_check` and library check start later at low priority; backups are written outside
  sync folders first.
- **ST-M1-9 Hash search:** `md5:`/`sha256:`/`pixel:` resolve through `known_hashes`.
- **ST-M1-10 Untrusted names and types:** display strips control and bidi characters;
  executable and script types stored as `.bin`; Mark of the Web zone recorded and
  re-applied on export/open (M2/M3 rules); pinned ffmpeg build supply chain.
- **ST-M1-11 (reflexion) Files-root move and thumbnail size:** conflicting work pauses
  during a move, with a final re-scan; `t256` stays uncapped, with size shown and a rebuild
  action.

### Changes Made
- §3 backups and start-up order, files-root move; §5 steps 1, 3, 4, 6, 8; §6.1 item 5;
  §4 `motw_zone`, name cap; §7.1 thumbnail size note; §8 staging repair; §9.3 names,
  executables, MOTW, supply chain; §11 hash predicates; §12 AOT proof and cold-start
  measurement; §13 AOT proof moved to M1a.

### Plan stress-test (`ts-8et`) changes
- §4 `findings` table and `ix_import_review_sha`; §6.2 index memory; §7.2 FFmpeg ≥ 7.1
  plus libjxl; §7.5 decode fallback for BMP, HEIC and JPEG XL; §7.6 SVG; §9.1 free-space
  check; §9.2 crash points; §9.3 reader allowlist. Details are in the M1a plan's Stress
  Test Results.

### Build amendments (M1a)
- §4 `import_review` gains `motw_zone` and `decode_state` so a held file keeps its
  Mark-of-the-Web zone through Import anyway (M1a Task 12 review, 2026-12-10).
- §5 Skip does not mark the SHA-256 `ignored` when the library already holds those bytes
  (stored meanwhile); it only drops the held copy (M1a Task 14 review, 2026-12-11).
- §4 `files.id` is AUTOINCREMENT (purge must not let a new file reuse an id) and
  `known_hashes` gets partial indexes on `file_id` and `replaced_by_file_id` (FK SET NULL on
  purge) (M1a Task 15 review, 2026-12-11).
- §4 partial indexes `ix_import_review_match` on `import_review(match_file_id)` and
  `ix_findings_file` on `findings(file_id)`, so deleting a `files` row (purge) reaches held near
  matches and findings without a scan; a missing files root can leave a finding per file
  (M1a Task 16, 2026-12-11).
- §8 Start-up repair keeps an unreferenced staged copy while any import job is queued or running
  (jobs do not record the bytes they staged yet), and the check holds a stored file without a row
  whose SHA-256 the library let go (`deleted`, `ignored`, `replaced`) in Import review as
  `previously_deleted` instead of storing it again (M1a Task 16, 2026-12-11). The hold leaves the
  `known_hashes` row as it is, so `replaced` bytes keep their `replaced_by_file_id` there, but the
  review item does not carry the link (Import anyway stores them as a new file). A stored file
  without a row whose SHA-256 is `same_pixels` is adopted as a file of its own: its SHA-256 and MD5
  become `in_library` for it, and the pixel-hash row stays with its holder (M1a Task 16 review,
  2026-12-11).
- §3 Each backup first deletes what crashed backups left: every file in `.backup-tmp` and the
  `library-<stamp>[-N].db.partial` cross-volume copies in the backup folder; finished backups and
  other files there stay (M1a Task 16 review, 2026-12-11).
- §5 a re-import whose bytes or pixels match a trashed file is held in Import review as `in_trash`
  (Restore now / Discard / Later) instead of resolving automatically; Discard records nothing (user
  decision, M1a build thread, 2026-12-11).
- §5 An `in_trash` hold is analysed first like a `previously_deleted` one, records no arrival name and
  no hash rows, and keeps the original even with "delete originals" (also for a repeat that the hold
  catches as `already_held`). Restore now restores the file by the §8 rules under the maintenance
  gate and adds the name (other bytes with its pixels become `same_pixels`); a file restored meanwhile
  is not restored again but takes the newcomer the same way, and one purged meanwhile means Import
  anyway (the purge sets `match_hash` on the row, as for a near match). Import anyway on an `in_trash`
  row, or on held bytes stored meanwhile and trashed since, restores; Skip on an `in_trash` row
  discards (M1a ts-ahp.14, 2026-12-11).
- §4 `import_review.id` is AUTOINCREMENT too: a review action holding a stale id finds its item gone
  instead of acting on a newer one (M1a ts-ahp.14 review, 2026-12-11).
- §5 An `in_trash` hold's commit reads its match again. A match restored meanwhile is a live match:
  the newcomer resolves as step 2 or 5 would, and its original follows the usual rules. A match by
  pixels (other bytes) whose trashed holder has a live twin (stored after the trash, e.g. by Import
  anyway, which skips step 5) resolves against the oldest twin, which takes the pixel-hash and
  `same_pixels` rows as the §8 hand-over does; a copy of a trashed file's own bytes is held even
  then. Restore now, Discard, Skip and Import anyway never delete a held copy that is the last copy
  of a library file with those bytes, under any extension: it is moved where that file's status says,
  under the file's extension, or stays for start-up repair while a files-root move holds the library
  (M1a ts-ahp.14 review, 2026-12-11).

- §3/§4 Files-root move (M1a Task 17 review, 2026-12-11): settings saves never change the files root
  (only the move does; a save keeps the stored one), and a backup folder inside an unfinished move's
  target or old root is refused. The cleanup deletes an old copy only when its bytes are verified
  (size and SHA-256) under the files root the DB has committed, never in that root itself, unless the
  file is named after bytes the library has purged (known_hashes `deleted`, no row or review item holds
  them; same rule as the library check's trash sweep). A move target may not be or hold the default
  backup folder (`<Library>/backups`) either, even while a custom one is set. Old copies it
  cannot account for stay, and `findings` gains kind `move_leftovers` (no file, no path, detail = the
  old root) until that cleanup finishes; a new move is refused while one is pending. An unfinished
  (not yet switched) move can be abandoned: only the target's copies whose old-root twins verify go.
- §5 step 8 (M1a final review, 2026-12-13): an original goes to the Recycle Bin only while the library file the import
  resolved against has a good copy where its row says. If that file is trashed by then, the original is kept
  (`KeptLibraryCopyInTrash`). If its row is gone, its file is missing from the store (and this import's copy could not
  take its place), or an open `hash_mismatch` finding covers it, the original is kept too (`KeptLibraryCopyMissing`).
  An original whose size or last-write time changed after it was copied is kept (`KeptSourceChanged`). A re-import
  whose very bytes match a live file with a missing stored file puts its staged copy in place, under the row's
  extension, instead of dropping it. The step 5/7 commit reads a live match again: a match trashed or purged between
  the decision and the commit is handled as a match found in the Trash (an `in_trash` hold, or the restored /
  live-twin rules).
- §4 MD5 rows (M1a final review, 2026-12-13): recording an MD5 never re-points a row that names other bytes. The
  first row is kept and the clash is traced (an MD5 collision) when the MD5 is already `in_library` for a file with
  another SHA-256, or `same_pixels` for a file that these bytes' SHA-256 is not `same_pixels` for. Otherwise the row is
  written as before. The MD5 row is written before the SHA-256 row.
- §3/§8 Unreachable files root (M1a final review, 2026-12-13): a files-root move refuses an old root that cannot be
  reached (it lists neither `.staging` nor `.trash`: `move_files_root.unreachable`) or whose library folders (the shard
  folders, `.staging`, `.trash`) are, or hold, links or other reparse points, to files or to folders
  (`move_files_root.linked_files`). The file listing skips reparse points and follows a listed folder that is one, so
  the move checks for them itself. Folder listings throw for an existing folder that cannot be read, instead of
  returning it empty. When the files root cannot be reached or listed, the library check records one `check_failed`
  finding on the root (`files_root_unreachable`), not per-file findings, and leaves its folders' existing findings
  alone. A shard, `.trash` or `.staging` that cannot be listed is likewise one `check_failed` on the
  folder, and the findings inside it stay. A look for one file in such a folder finds nothing, so a row is reported
  missing (or its bytes `staged_under_another_extension`) only when every folder its file was looked for in lists: its
  own, `.trash` and `.staging`. Import review items are reported missing only while `.staging` lists.
- §8 Start-up repair (M1a final review, 2026-12-13) deletes only exact copy temp names (`<32 hex>.part`). A held or
  committed copy stored as `<sha256>.part` goes through the same row and review checks as any staged copy.
- §5 step 3 / §9.3 decode memory (M1a final review, 2026-12-13; the estimate and the cap from round 2's
  measurements with libvips 8.18.8): every decode takes the decode memory gate (budget 1 GiB) first, weighted by an
  estimate of its peak, and holds the lease across the pixel-hash and pHash reads. No decode skips it: even one that
  streams (a baseline JPEG, a non-interlaced PNG at orientation 1) holds about a thousand rows of the full width in
  libvips' line caches and the pHash thumbnail pipeline, so a 1,000,000 × 64 16-bit PNG needed 4.2 GB. The estimate is
  1,280 rows of width × bands × bytes per sample (up to about 1,170 measured, whatever the height), plus what the
  decoder keeps besides, counted in frames of width × height × bands × bytes per sample: nothing for a baseline JPEG or
  a non-interlaced PNG; 3 frames for a progressive (multi-scan) JPEG (libjpeg keeps every coefficient); 1 for an
  interlaced PNG or a TIFF (a strip or tile may be the whole frame); 8 bytes a pixel for GIF; 16 for WebP, 24 for an
  animated one; 6 frames for HEIF/AVIF, JPEG XL (not measured: the bundled libvips has no JPEG XL) and any other loader;
  and 1 frame more for an EXIF rotation. Not counted: a per-worker constant (up to about 64 MB measured) and file-backed
  pages (the mapped input, libvips' temporary files). A decode whose estimate is over the gate's whole budget does not
  run: the image gets no pixel hash and no pHash, as over the pixel limit. That is, for example, a 16-bit RGBA PNG wider
  than about 104,800 px, an 8-bit RGB one wider than about 279,600 px, a still WebP over about 65 MP, an 8-bit AVIF over
  about 58 MP, or a progressive JPEG over about 115 MP. libvips runs one worker thread (it sizes its line caches by its
  thread count, and the import already runs one analysis per core), and the pixel hash fetches at most 1 MiB at a time.
  Over the pixel limit, the pHash comes only from a shrink-on-load read that does not hold the full-size image, a
  baseline JPEG or WebP, and only within the budget. A progressive JPEG gets none: libjpeg buffers every coefficient of
  the claimed size.
- §9.3 SVG (M1a final review, 2026-12-13): M1a keeps every variant of libvips' SVG reader blocked (libvips rates it
  untrusted, and M1a renders no SVG). M1b unblocks the source/buffer variants for §7.6's in-memory render once the user
  gives the go-ahead.
- §5 step 8 / ST-M1-3 Recycle Bin settings (M1a final review, 2026-12-13): `SHQueryRecycleBinW` still answers for a
  volume whose bin is turned off or too small for the file, and the shell would then delete permanently. So before
  recycling, the original is kept ("no Recycle Bin") when the Recycle Bin is turned off for its volume, or when the
  file is larger than the bin. The bin is off when the Group Policy "Do not move deleted files to the Recycle Bin"
  (`NoRecycleFiles`, non-zero) is set, or when this user's settings for the volume (HKCU
  `Software\Microsoft\Windows\CurrentVersion\Explorer\BitBucket\Volume\{volume GUID}`) have `NukeOnDelete` on.
  Policies are read from `Software\Microsoft\Windows\CurrentVersion\Policies\Explorer` in HKLM, else HKCU, and a
  policy counts before the volume's own setting. A `NoRecycleFiles` of 0 restricts nothing. The bin's size is the
  Group Policy "Maximum allowed Recycle Bin size" (`RecycleBinSize`, a percent of the volume, counted in whole MB and
  rounded down). Without that policy it is the volume's `MaxCapacity` (MB). Without either, it is 5% of the volume's
  total size, a lower bound for Windows' default on every version we target. A value that is not a DWORD counts as
  absent. The two cases have different guards. For a bin that is turned off, the progress sink's guard also cancels the delete
  (Windows CI). A file too big for the bin is kept only by this settings check, because the shell announces that
  delete to the sink as a recycle and then deletes the file permanently (Windows CI). So whenever the size question cannot
  be answered, the original is kept (verdict "size unknown", round 4): the file's size cannot be read, no capacity can
  be determined (a size policy, or no `MaxCapacity`, with the volume size unreadable; the policy replaces `MaxCapacity`, so no fallback to it), or a settings or policy key cannot be read.
  Only the "is the bin turned off" question is left to the sink when its inputs are unknown. A volume whose bin is turned off
  also answers "cannot recycle" up front, for the import dialog's note.
- §7.3 tiles keep playing while the grid scrolls instead of showing `t256` (user feedback from
  the Windows check, 2026-12-23).
- §7.3 a tile that stays in view for 300 ms gets its loop during a scroll too (until then no loop
  was read before the grid had rested for 200 ms; user report from the Windows check of the new
  look, bead ts-8lt.32).
- §7.3 during a scroll only stored loops are read: making one (ffmpeg) waits until the grid rests
  (a scroll otherwise started, ended and started again the making of the same file, bead ts-8lt.32).
- §7.3 that is now a setting, **Keep playing while scrolling**, on by default, so that a low-end
  PC can turn it off (user request, 2026-12-23).
- §7 A reading of new files that is left out because a tile is selected or the grid is scrolled
  runs once nothing is selected and the grid is at its top; a click beside the tiles or Esc in
  the grid clears the selection (user report from the Windows check, 2026-12-23).

### Deferred / Parking Lot
- Thresholds (near-match distance, low-detail floor) are tuned on fixtures during M1a and
  remain settings.
- Exact locations of Google Drive / Yandex Disk / MEGA settings are confirmed while
  implementing, with a Windows smoke item.

### Confidence Assessment
- Overall: **High** for storage, schema, import and hashing; **Medium** for the custom
  ffmpeg CI build (new toolchain work) and grid preview playback against the RAM budget.
- Areas of concern: NetVips under NativeAOT until ST-M1-4 passes; ffmpeg build time and
  size until the first CI run.

