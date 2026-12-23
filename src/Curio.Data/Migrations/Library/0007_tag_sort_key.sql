-- Numbers in tag names sort as numbers (zz2, zz3, zz19): tags are ordered by sort_key (TagName.SortKey), ties by name.
ALTER TABLE tags ADD COLUMN sort_key TEXT NOT NULL DEFAULT '';
DROP INDEX ix_tags_count;
-- @code
CREATE INDEX ix_tags_sort  ON tags(sort_key, name);
CREATE INDEX ix_tags_group_sort ON tags(group_id, sort_key, name);   -- the Tags page limited to one group
CREATE INDEX ix_tags_count ON tags(file_count DESC, sort_key, name);   -- suggestions for a start that many names have
