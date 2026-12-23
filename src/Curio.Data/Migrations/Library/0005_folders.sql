-- M2b folders, smart folders and export (spec 2026-12-21-m2-tags-organization-design.md §4). All times are UTC Unix ms.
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

ALTER TABLE import_review ADD COLUMN folder_target TEXT;   -- JSON, see spec §7.3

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
