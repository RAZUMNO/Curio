-- M2a tags (spec 2026-12-21-m2-tags-organization-design.md §4). All times are UTC Unix ms.
ALTER TABLE files ADD COLUMN rating    INTEGER CHECK (rating BETWEEN 0 AND 3);   -- 0 general, 1 sensitive, 2 questionable, 3 explicit; NULL: not rated
ALTER TABLE files ADD COLUMN tag_count INTEGER NOT NULL DEFAULT 0;               -- distinct tags given to the file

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
  UNIQUE (group_id, name)
) STRICT;
CREATE INDEX ix_tags_name  ON tags(name);
CREATE INDEX ix_tags_count ON tags(file_count DESC, name);   -- suggestions for a start that many names have
CREATE INDEX ix_tags_length ON tags(length(name), name);     -- the names that a mistyped one is compared with
CREATE INDEX ix_tags_used  ON tags(last_used DESC) WHERE last_used IS NOT NULL;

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

CREATE INDEX ix_files_rating    ON files(rating) WHERE rating IS NOT NULL;
CREATE INDEX ix_files_tag_count ON files(tag_count);

CREATE TRIGGER files_status_tag_counts AFTER UPDATE OF status ON files
WHEN (old.status = 'trashed') <> (new.status = 'trashed') AND new.tag_count > 0 BEGIN
  UPDATE tags SET file_count = file_count + iif(new.status = 'trashed', -1, 1)
   WHERE id IN (SELECT tag_id FROM file_tags WHERE file_id = new.id);
END;
CREATE TRIGGER files_delete_tag_counts BEFORE DELETE ON files
WHEN old.status <> 'trashed' AND old.tag_count > 0 BEGIN
  UPDATE tags SET file_count = file_count - 1 WHERE id IN (SELECT tag_id FROM file_tags WHERE file_id = old.id);
END;

-- "Check library" lists the tag counts it repaired: a finding of its own kind.
CREATE TABLE findings_new (
  id       INTEGER PRIMARY KEY,
  kind     TEXT    NOT NULL CHECK (kind IN ('missing', 'hash_mismatch', 'unknown_in_trash', 'check_failed', 'move_leftovers', 'tag_counts')),
  file_id  INTEGER REFERENCES files(id) ON DELETE CASCADE,
  path     TEXT,
  detail   TEXT,
  found_at INTEGER NOT NULL
) STRICT;
INSERT INTO findings_new SELECT id, kind, file_id, path, detail, found_at FROM findings;
DROP TABLE findings;
ALTER TABLE findings_new RENAME TO findings;
CREATE UNIQUE INDEX ux_findings ON findings(kind, ifnull(file_id, -1), ifnull(path, ''));
CREATE INDEX ix_findings_file ON findings(file_id) WHERE file_id IS NOT NULL;
