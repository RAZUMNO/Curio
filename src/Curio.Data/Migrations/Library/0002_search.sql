-- M1b search: when a remembered hash last changed status (for "deleted on …" notices), one index per sort key, and the job batches' index.
ALTER TABLE known_hashes ADD COLUMN status_changed_at INTEGER;   -- UTC Unix ms; NULL for rows written before this migration

-- One index per sort key and view. The key and the id come first; behind them are the columns the search predicates test
-- (type, width, height, size, duration) and the status, so a predicate is checked in the index and the file's row is never
-- fetched: a first page that rejects 150,000 small pictures before it finds 512 wide ones then takes 10 ms, not 100 (M1b
-- benchmark, docs/benchmarks/m1-library.md). SQLite scans an index backwards for the opposite direction
-- (ORDER BY k DESC, id DESC), so one direction is enough. The sort expressions are written exactly as
-- SqlCompiler.SortExpression writes them, or SQLite will not use the index.
-- Inbox and Trash views (status = ?). ix_files_imported of 0001 is made again with the columns behind.
DROP INDEX ix_files_imported;
CREATE INDEX ix_files_imported        ON files(status, imported_at DESC, id DESC, width, height, size, duration_ms, mime, ext, frame_count);
CREATE INDEX ix_files_status_size     ON files(status, size, id, width, height, duration_ms, mime, ext, frame_count);
CREATE INDEX ix_files_status_res      ON files(status, coalesce(width * height, -1), id, width, height, size, duration_ms, mime, ext, frame_count);
CREATE INDEX ix_files_status_duration ON files(status, coalesce(duration_ms, -1), id, width, height, size, duration_ms, mime, ext, frame_count);

-- All view (status <> 'trashed'): partial indexes. The view's WHERE text must stay exactly `status <> 'trashed'`.
CREATE INDEX ix_files_live_imported ON files(imported_at, id, status, width, height, size, duration_ms, mime, ext, frame_count)                  WHERE status <> 'trashed';
CREATE INDEX ix_files_live_size     ON files(size, id, status, width, height, duration_ms, mime, ext, frame_count)                              WHERE status <> 'trashed';
CREATE INDEX ix_files_live_res      ON files(coalesce(width * height, -1), id, status, width, height, size, duration_ms, mime, ext, frame_count) WHERE status <> 'trashed';
CREATE INDEX ix_files_live_duration ON files(coalesce(duration_ms, -1), id, status, width, height, size, duration_ms, mime, ext, frame_count)    WHERE status <> 'trashed';

-- sha256 search: ux_files_sha256_store (0001) covers storage = 'store' only; this one covers the linked files, so that
-- `sha256:` seeks in every view (SqlCompiler.OwnHashIds asks for each storage value by its constant).
CREATE INDEX ix_files_sha256_linked ON files(sha256) WHERE storage = 'linked';

-- The Jobs panel counts and lists a batch up to ten times a second (JobStore.CountBatchAsync, ListBatchAsync).
CREATE INDEX ix_jobs_batch ON jobs(batch_id, state);
