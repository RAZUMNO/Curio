-- M1b search: when a remembered hash last changed status (for "deleted on …" notices), and one index per sort key.
ALTER TABLE known_hashes ADD COLUMN status_changed_at INTEGER;   -- UTC Unix ms; NULL for rows written before this migration

-- Inbox and Trash views (status = ?): one index per sort key; ix_files_imported (0001) serves Imported.
-- SQLite scans an index backwards for the opposite direction (ORDER BY k DESC, id DESC), so one direction is enough.
-- The sort expressions are written exactly as SqlCompiler.SortExpression writes them, or SQLite will not use the index.
CREATE INDEX ix_files_status_size     ON files(status, size, id);
CREATE INDEX ix_files_status_res      ON files(status, coalesce(width * height, -1), id);
CREATE INDEX ix_files_status_duration ON files(status, coalesce(duration_ms, -1), id);

-- All view (status <> 'trashed'): partial indexes. The view's WHERE text must stay exactly `status <> 'trashed'`.
CREATE INDEX ix_files_live_imported ON files(imported_at, id)                  WHERE status <> 'trashed';
CREATE INDEX ix_files_live_size     ON files(size, id)                         WHERE status <> 'trashed';
CREATE INDEX ix_files_live_res      ON files(coalesce(width * height, -1), id) WHERE status <> 'trashed';
CREATE INDEX ix_files_live_duration ON files(coalesce(duration_ms, -1), id)    WHERE status <> 'trashed';
