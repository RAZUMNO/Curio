-- The library database as it starts. It keeps the number of the last of the seven steps it replaces (spec
-- 2026-12-27-auto-update-design.md §7.6), so libraries of that number exist: NEVER EDIT THIS FILE. A change of the format
-- is a new script, 0008_….
-- All times are UTC Unix ms.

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
  motw_zone          INTEGER,                      -- source's Mark of the Web zone (ST-M1-10)
  rating             INTEGER CHECK (rating BETWEEN 0 AND 3),   -- 0 general, 1 sensitive, 2 questionable, 3 explicit; NULL: not rated
  tag_count          INTEGER NOT NULL DEFAULT 0    -- distinct tags given to the file
) STRICT;
CREATE UNIQUE INDEX ux_files_sha256_store ON files(sha256) WHERE storage = 'store';
CREATE INDEX ix_files_md5   ON files(md5);
CREATE INDEX ix_files_pixel ON files(pixel_hash) WHERE pixel_hash IS NOT NULL;

-- One index per sort key and view. The key and the id come first; behind them are the columns the search predicates test
-- (type, width, height, size, duration) and the status, so a predicate is checked in the index and the file's row is never
-- fetched: a first page that rejects 150,000 small pictures before it finds 512 wide ones then takes 10 ms, not 100 (M1b
-- benchmark, docs/benchmarks/m1-library.md). SQLite scans an index backwards for the opposite direction
-- (ORDER BY k DESC, id DESC), so one direction is enough. The sort expressions are written exactly as
-- SqlCompiler.SortExpression writes them, or SQLite will not use the index.
-- Inbox and Trash views (status = ?).
CREATE INDEX ix_files_imported        ON files(status, imported_at DESC, id DESC, width, height, size, duration_ms, mime, ext, frame_count);
CREATE INDEX ix_files_status_size     ON files(status, size, id, width, height, duration_ms, mime, ext, frame_count);
CREATE INDEX ix_files_status_res      ON files(status, coalesce(width * height, -1), id, width, height, size, duration_ms, mime, ext, frame_count);
CREATE INDEX ix_files_status_duration ON files(status, coalesce(duration_ms, -1), id, width, height, size, duration_ms, mime, ext, frame_count);

-- All view (status <> 'trashed'): partial indexes. The view's WHERE text must stay exactly `status <> 'trashed'`.
CREATE INDEX ix_files_live_imported ON files(imported_at, id, status, width, height, size, duration_ms, mime, ext, frame_count)                  WHERE status <> 'trashed';
CREATE INDEX ix_files_live_size     ON files(size, id, status, width, height, duration_ms, mime, ext, frame_count)                              WHERE status <> 'trashed';
CREATE INDEX ix_files_live_res      ON files(coalesce(width * height, -1), id, status, width, height, size, duration_ms, mime, ext, frame_count) WHERE status <> 'trashed';
CREATE INDEX ix_files_live_duration ON files(coalesce(duration_ms, -1), id, status, width, height, size, duration_ms, mime, ext, frame_count)    WHERE status <> 'trashed';

-- sha256 search: ux_files_sha256_store covers storage = 'store' only; this one covers the linked files, so that `sha256:`
-- seeks in every view (SqlCompiler.OwnHashIds asks for each storage value by its constant).
CREATE INDEX ix_files_sha256_linked ON files(sha256) WHERE storage = 'linked';

CREATE INDEX ix_files_rating    ON files(rating) WHERE rating IS NOT NULL;
CREATE INDEX ix_files_tag_count ON files(tag_count);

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
CREATE TRIGGER file_names_ai AFTER INSERT ON file_names BEGIN
  INSERT INTO file_names_fts(rowid, name) VALUES (new.id, new.name);
END;
CREATE TRIGGER file_names_ad AFTER DELETE ON file_names BEGIN
  INSERT INTO file_names_fts(file_names_fts, rowid, name) VALUES ('delete', old.id, old.name);
END;
CREATE TRIGGER file_names_au AFTER UPDATE ON file_names BEGIN
  INSERT INTO file_names_fts(file_names_fts, rowid, name) VALUES ('delete', old.id, old.name);
  INSERT INTO file_names_fts(rowid, name) VALUES (new.id, new.name);
END;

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
  status_changed_at   INTEGER,                     -- for "deleted on …" notices; NULL in rows an early test version wrote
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
  created_at    INTEGER NOT NULL,
  folder_target TEXT                               -- JSON, see spec 2026-12-21-m2-tags-organization-design.md §7.3
) STRICT;
CREATE INDEX ix_import_review_sha ON import_review(sha256);   -- a held file is not held twice
-- Purge deletes files rows: their held near matches lose the match (SET NULL, and the purge's UPDATE) without a scan.
CREATE INDEX ix_import_review_match ON import_review(match_file_id) WHERE match_file_id IS NOT NULL;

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
-- The Jobs panel counts and lists a batch up to ten times a second (JobStore.CountBatchAsync, ListBatchAsync).
CREATE INDEX ix_jobs_batch ON jobs(batch_id, state);

-- Decode crashes found at start-up (spec §9.3): the library file name <sha256>.<ext> of bytes whose decode a crashed
-- process left a marker for (QuarantineStore). Imports and adoptions of those bytes store them without decoding.
CREATE TABLE quarantined (
  name     TEXT    PRIMARY KEY,
  found_at INTEGER NOT NULL
) STRICT;

-- Tags (spec 2026-12-21-m2-tags-organization-design.md §4).
CREATE TABLE tag_groups (
  id       INTEGER PRIMARY KEY,
  name     TEXT    NOT NULL UNIQUE,      -- canonical; '' is general
  display  TEXT    NOT NULL,
  color    TEXT    NOT NULL,             -- palette token name (TagPalette), never a raw colour
  position INTEGER NOT NULL,
  built_in INTEGER NOT NULL DEFAULT 0 CHECK (built_in IN (0, 1))
) STRICT;
INSERT INTO tag_groups(id, name, display, color, position, built_in) VALUES
  (1, '',          'general',   'blue',   0, 1),
  (2, 'artist',    'artist',    'red',    1, 1),
  (3, 'character', 'character', 'green',  2, 1),
  (4, 'series',    'series',    'purple', 3, 1),
  (5, 'meta',      'meta',      'amber',  4, 1);

CREATE TABLE tags (
  id          INTEGER PRIMARY KEY AUTOINCREMENT,
  group_id    INTEGER NOT NULL REFERENCES tag_groups(id),
  name        TEXT    NOT NULL,
  display     TEXT    NOT NULL,
  file_count  INTEGER NOT NULL DEFAULT 0,
  match_count INTEGER,
  last_used   INTEGER,
  created_at  INTEGER NOT NULL,
  sort_key    TEXT    NOT NULL DEFAULT '',   -- TagName.SortKey: numbers in names sort as numbers (zz2, zz3, zz19)
  UNIQUE (group_id, name)
) STRICT;
CREATE INDEX ix_tags_name   ON tags(name);
CREATE INDEX ix_tags_length ON tags(length(name), name);     -- the names that a mistyped one is compared with
CREATE INDEX ix_tags_used   ON tags(last_used DESC) WHERE last_used IS NOT NULL;
-- Tags are ordered by sort_key, ties by name.
CREATE INDEX ix_tags_sort       ON tags(sort_key, name);
CREATE INDEX ix_tags_group_sort ON tags(group_id, sort_key, name);   -- the Tags page limited to one group
CREATE INDEX ix_tags_count      ON tags(file_count DESC, sort_key, name);   -- suggestions for a start that many names have

CREATE VIRTUAL TABLE tags_fts USING fts5(name, content = 'tags', content_rowid = 'id', tokenize = 'trigram');
CREATE TRIGGER tags_ai AFTER INSERT ON tags BEGIN
  INSERT INTO tags_fts(rowid, name) VALUES (new.id, new.name);
END;
CREATE TRIGGER tags_ad AFTER DELETE ON tags BEGIN
  INSERT INTO tags_fts(tags_fts, rowid, name) VALUES ('delete', old.id, old.name);
END;
CREATE TRIGGER tags_au AFTER UPDATE OF name ON tags BEGIN
  INSERT INTO tags_fts(tags_fts, rowid, name) VALUES ('delete', old.id, old.name);
  INSERT INTO tags_fts(rowid, name) VALUES (new.id, new.name);
END;

CREATE TABLE tag_origins (id INTEGER PRIMARY KEY, name TEXT NOT NULL UNIQUE) STRICT;
INSERT INTO tag_origins(id, name) VALUES (1, 'manual'), (2, 'ai');

CREATE TABLE file_tags (
  tag_id    INTEGER NOT NULL REFERENCES tags(id)  ON DELETE CASCADE,
  file_id   INTEGER NOT NULL REFERENCES files(id) ON DELETE CASCADE,
  origin_id INTEGER NOT NULL REFERENCES tag_origins(id),
  added_at  INTEGER NOT NULL,
  PRIMARY KEY (tag_id, file_id, origin_id)
) STRICT, WITHOUT ROWID;
CREATE INDEX ix_file_tags_file ON file_tags(file_id, tag_id);

CREATE TABLE tag_rejections (
  file_id     INTEGER NOT NULL REFERENCES files(id) ON DELETE CASCADE,
  tag_id      INTEGER NOT NULL REFERENCES tags(id)  ON DELETE CASCADE,
  rejected_at INTEGER NOT NULL,
  PRIMARY KEY (file_id, tag_id)
) STRICT, WITHOUT ROWID;
CREATE INDEX ix_tag_rejections_tag ON tag_rejections(tag_id);

CREATE TABLE tag_aliases (
  tag_id     INTEGER PRIMARY KEY REFERENCES tags(id) ON DELETE CASCADE,
  target_id  INTEGER NOT NULL REFERENCES tags(id) ON DELETE CASCADE,
  source     TEXT    NOT NULL DEFAULT 'manual',
  created_at INTEGER NOT NULL,
  CHECK (tag_id <> target_id)
) STRICT;
CREATE INDEX ix_tag_aliases_target ON tag_aliases(target_id);

CREATE TABLE tag_parents (
  child_id   INTEGER NOT NULL REFERENCES tags(id) ON DELETE CASCADE,
  parent_id  INTEGER NOT NULL REFERENCES tags(id) ON DELETE CASCADE,
  source     TEXT    NOT NULL DEFAULT 'manual',
  created_at INTEGER NOT NULL,
  PRIMARY KEY (child_id, parent_id),
  CHECK (child_id <> parent_id)
) STRICT, WITHOUT ROWID;
CREATE INDEX ix_tag_parents_parent ON tag_parents(parent_id);

CREATE TRIGGER files_status_tag_counts AFTER UPDATE OF status ON files
WHEN (old.status = 'trashed') <> (new.status = 'trashed') AND new.tag_count > 0 BEGIN
  UPDATE tags SET file_count = file_count + iif(new.status = 'trashed', -1, 1)
   WHERE id IN (SELECT tag_id FROM file_tags WHERE file_id = new.id);
END;
CREATE TRIGGER files_delete_tag_counts BEFORE DELETE ON files
WHEN old.status <> 'trashed' AND old.tag_count > 0 BEGIN
  UPDATE tags SET file_count = file_count - 1 WHERE id IN (SELECT tag_id FROM file_tags WHERE file_id = old.id);
END;

CREATE TABLE findings (                             -- library check results (spec §8)
  id       INTEGER PRIMARY KEY,
  kind     TEXT    NOT NULL CHECK (kind IN ('missing', 'hash_mismatch', 'unknown_in_trash', 'check_failed', 'move_leftovers', 'tag_counts')),
  file_id  INTEGER REFERENCES files(id) ON DELETE CASCADE,
  path     TEXT,
  detail   TEXT,
  found_at INTEGER NOT NULL
) STRICT;
CREATE UNIQUE INDEX ux_findings ON findings(kind, ifnull(file_id, -1), ifnull(path, ''));
-- Purge deletes files rows (CASCADE) and a re-check clears a file's findings: by file without a scan (a missing files
-- root can leave a finding for every file).
CREATE INDEX ix_findings_file ON findings(file_id) WHERE file_id IS NOT NULL;

-- Folders, smart folders and export (spec 2026-12-21-m2-tags-organization-design.md §4).
CREATE TABLE folders (
  id         INTEGER PRIMARY KEY AUTOINCREMENT,
  kind       TEXT    NOT NULL CHECK (kind IN ('manual', 'smart')),
  parent_id  INTEGER REFERENCES folders(id) ON DELETE CASCADE,
  name       TEXT    NOT NULL,           -- no '/', 1 to 200 characters
  name_key   TEXT    NOT NULL,           -- NFKC, invariant lowercase: unique among siblings
  position   INTEGER NOT NULL,
  query      TEXT, view TEXT, sort_key TEXT, descending INTEGER CHECK (descending IN (0, 1)),
  created_at INTEGER NOT NULL,
  CHECK ((kind = 'smart') = (query IS NOT NULL)),
  CHECK (kind = 'manual' OR parent_id IS NULL)
) STRICT;
CREATE UNIQUE INDEX ux_folders_sibling ON folders(kind, ifnull(parent_id, 0), name_key);
CREATE INDEX ix_folders_parent ON folders(parent_id);

CREATE TABLE folder_files (
  folder_id INTEGER NOT NULL REFERENCES folders(id) ON DELETE CASCADE,
  file_id   INTEGER NOT NULL REFERENCES files(id)   ON DELETE CASCADE,
  position  INTEGER NOT NULL,            -- gaps of 1024; the folder is renumbered when a gap is used up
  added_at  INTEGER NOT NULL,
  PRIMARY KEY (folder_id, file_id)
) STRICT, WITHOUT ROWID;
CREATE INDEX ix_folder_files_file  ON folder_files(file_id);
CREATE INDEX ix_folder_files_order ON folder_files(folder_id, position, file_id);

CREATE TABLE export_items (
  job_id    INTEGER NOT NULL REFERENCES jobs(id) ON DELETE CASCADE,
  seq       INTEGER NOT NULL,
  file_id   INTEGER NOT NULL,            -- no reference: a purged file is reported, not dropped silently
  rel_path  TEXT    NOT NULL,            -- planned name below the target folder
  done      TEXT,                        -- NULL, or the outcome
  text_file TEXT,                        -- what became of the text file
  detail    TEXT,                        -- the name used instead, or the reason of a failure
  PRIMARY KEY (job_id, seq)
) STRICT, WITHOUT ROWID;

-- Places a folder left by a rename or a move, so that imports asked for before it still find the folder (spec §7.3).
CREATE TABLE folder_moves (
  id        INTEGER PRIMARY KEY AUTOINCREMENT,
  parent_id INTEGER NOT NULL,   -- 0: at the top. No references: a deleted folder can come back by undo
  name_key  TEXT    NOT NULL,
  folder_id INTEGER NOT NULL
) STRICT;
CREATE INDEX ix_folder_moves_place ON folder_moves(parent_id, name_key, id);
