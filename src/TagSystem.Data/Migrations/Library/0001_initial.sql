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

CREATE TABLE findings (                             -- library check results (spec §8)
  id       INTEGER PRIMARY KEY,
  kind     TEXT    NOT NULL CHECK (kind IN ('missing', 'hash_mismatch', 'unknown_in_trash', 'check_failed', 'move_leftovers')),
  file_id  INTEGER REFERENCES files(id) ON DELETE CASCADE,
  path     TEXT,
  detail   TEXT,
  found_at INTEGER NOT NULL
) STRICT;
CREATE UNIQUE INDEX ux_findings ON findings(kind, ifnull(file_id, -1), ifnull(path, ''));
-- Purge deletes files rows (CASCADE) and a re-check clears a file's findings: by file without a scan (a missing files
-- root can leave a finding for every file).
CREATE INDEX ix_findings_file ON findings(file_id) WHERE file_id IS NOT NULL;
