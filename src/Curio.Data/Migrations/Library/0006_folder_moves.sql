-- Places a folder left by a rename or a move, so that imports asked for before it still find the folder (spec §7.3).
CREATE TABLE folder_moves (
  id        INTEGER PRIMARY KEY AUTOINCREMENT,
  parent_id INTEGER NOT NULL,   -- 0: at the top. No references: a deleted folder can come back by undo
  name_key  TEXT    NOT NULL,
  folder_id INTEGER NOT NULL
) STRICT;
CREATE INDEX ix_folder_moves_place ON folder_moves(parent_id, name_key, id);
