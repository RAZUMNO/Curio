-- thumbs.db (spec §4): disposable, never backed up; a file that fails to open or migrate is deleted and made again.
-- ThumbnailStore turns on incremental auto-vacuum before this runs on a new file (it cannot be turned on later).
CREATE TABLE thumbs (
  file_id     INTEGER NOT NULL,
  kind        TEXT    NOT NULL CHECK (kind IN ('t256', 't768', 'loop')),
  data        BLOB    NOT NULL,                    -- WebP (animated for 'loop')
  width       INTEGER NOT NULL, height INTEGER NOT NULL,
  source_key  TEXT    NOT NULL,                    -- sha256 hex + thumb_time_ms + generator version
  last_access INTEGER NOT NULL,
  PRIMARY KEY (file_id, kind)
) STRICT;
-- Eviction takes the oldest t768 and loop rows first (t256 is never evicted).
CREATE INDEX ix_thumbs_lru ON thumbs(kind, last_access);

-- Bytes per kind, kept by triggers, so opening the library and the cache cap never scan the thumbnails
-- (about 5 GB of t256 at 500,000 files).
CREATE TABLE thumb_totals (
  kind  TEXT    PRIMARY KEY CHECK (kind IN ('t256', 't768', 'loop')),
  bytes INTEGER NOT NULL
) STRICT, WITHOUT ROWID;
INSERT INTO thumb_totals(kind, bytes) VALUES ('t256', 0), ('t768', 0), ('loop', 0);
CREATE TRIGGER thumbs_ai AFTER INSERT ON thumbs BEGIN
  UPDATE thumb_totals SET bytes = bytes + length(new.data) WHERE kind = new.kind;
END;
CREATE TRIGGER thumbs_ad AFTER DELETE ON thumbs BEGIN
  UPDATE thumb_totals SET bytes = bytes - length(old.data) WHERE kind = old.kind;
END;
CREATE TRIGGER thumbs_au AFTER UPDATE OF kind, data ON thumbs BEGIN
  UPDATE thumb_totals SET bytes = bytes - length(old.data) WHERE kind = old.kind;
  UPDATE thumb_totals SET bytes = bytes + length(new.data) WHERE kind = new.kind;
END;
