# M2 Tags & organization (design spec)

- **Date:** 2026-12-21 · **Status:** approved by the user (brainstorm `ts-793`) and stress-tested
  (`ts-6lt`, results at the end)
- **Epic:** `ts-uee` (M2). Frame: the architecture spec
  (`.internal/specs/2026-12-09-curio-architecture-design.md`), §6–§9 and §12 row M2. §15 lists
  every change this spec makes to the frame (applied 2026-12-22).
- **Checked against the merged M1b** (`539a8ec`) on 2026-12-22. §14 lists what that changed; the
  sections below already include it.
- **Delivery:** one spec, a plan in **two phases**, one PR per phase (as in M1).
  - **M2a – tags:** schema, rules, tag index, tag search, suggestions, tagging one file or
    many, rating, archive, undo, Tags page.
  - **M2b – organize:** folders, smart folders, folder import, export.
  - The user runs a short Windows checklist **after each phase**: `docs/windows-smoke/M2a.md`
    and `docs/windows-smoke/M2b.md`. Feedback on tagging from the first is handled before M2b
    builds on it (ST-M2-2).

## 1. Decisions

Taken by the user in this brainstorm:

| # | Decision | Rejected |
|---|---|---|
| T1 | Tag rules (synonyms, parents) apply **live, when reading**. Files keep only the tags they were given; deleting a rule undoes it completely. There are no per-file exceptions | writing implied tags into each file |
| T2 | A file leaves the Inbox **only when the user archives it** | archiving on the first tag |
| T3 | "Add folder" **recreates the folder tree** as Curio folders (can be turned off per import) | mapping folder names to tags; keeping nothing |
| T4 | Export never changes a file's bytes; an **optional text file** beside each copy holds its tags and rating | tags written inside the copy; file name only |
| T5 | **Rating is a property** of the file with one value or none, not a tag | a `rating:` tag group |
| T6 | Renaming or merging a tag **drops the old name** and updates smart folders that used it; "Keep the old name as a synonym" is a tick box, off by default | keeping the old name by default |
| T7 | The Ctrl+K command palette is **not in M2**; proposed for M10 | — |
| T8 | Besides the 7 newest backups, Curio keeps **4 weekly** ones (ST-M2-1) | only the 7 newest |
| T9 | The user tries M2 on Windows **after each phase** (ST-M2-2) | once, after M2b |

Claude's own calls are marked **(C)** where they appear, so the user can overrule them in review.

## 2. Components

Dependency rules stay as `ArchitectureTests` enforces them (`App → {Data, Media, …} → Core`).

| Project | M2 contents |
|---|---|
| **Core** | `TagName` (canonical form, group prefix), `TagGraph` (immutable snapshot of the rules: resolve, ancestors, expand), `FileSet` (immutable set of file ids), search AST and parser additions, `QueryRewriter` (rename inside a saved search text), `NamePattern` (export names) |
| **Data** | `TagService` (the only writer of tag tables), `TagIndex` (file sets per tag, cached), `TagSuggest`, `FolderService`, `ExportPlanner` and the export job, `SearchEngine`/`SqlCompiler` additions |
| **Media** | `MarkOfTheWeb.WriteZone`; verified copy out of the store |
| **App** | tag box, tag panel in the inspector, Tags page, folder tree, smart folders, export dialog, `UndoHistory` |

Each unit is testable alone: `TagGraph`, `FileSet`, `NamePattern`, `QueryRewriter` and the
parser are pure; `TagIndex` and `TagService` need only a database file.

## 3. Tags

### 3.1 Groups and names

- A **group** is what the frame calls a namespace. Built in: general (no prefix), `artist`,
  `character`, `series`, `meta`. The user can add groups. Each has a colour chosen from a
  fixed palette of muted theme tokens **(C)**, so it works in the dark and light themes.
- **Only a known group is a prefix.** `artist:wlop` is the tag `wlop` in the group artist;
  `re:zero` is a general tag whose name contains a colon. The split is at the first colon.
- A group may not take the name of a search word (`type`, `width`, `rating`, `folder`,
  `tag`, `tags`, …). Adding a group `re` while the general tag `re:zero` exists asks to
  move such tags into it. Declining adds no group **(C)**, because `re:zero` could then no longer
  be typed.
- Deleting a group moves its tags to general; a tag whose name exists there is merged after
  a confirmation. Built-in groups cannot be deleted.
- **Canonical form** (matching and uniqueness): NFKC → control and bidi characters removed
  (`WindowsPathRules.SanitizeForDisplay`) → invariant lowercase → each run of whitespace
  and underscores becomes one `_` → leading and trailing `_` trimmed. If only underscores
  were typed they are kept. 1 to 200 characters. Commas are allowed; the tag box needs quotes
  for them (`"a, b"`). The **display form** is what was typed
  first, sanitized; the user can change it without changing the tag.
- A tag is unique by (group, canonical form): `character:saber` and `series:saber` differ.

### 3.2 Tags on files

- Each (file, tag) row records its **origin**: `manual`, `site:<name>` (M5) or `ai`. One tag
  can have several origins on a file.
- Removing a tag removes all its origins. If one of them was not manual, the pair is kept in
  `tag_rejections`, and later site or AI writes skip it. Adding the tag by hand clears it.
  The comparison is by preferred tag: after `fgo` is removed, a site that sends
  `fate/grand_order` does not bring it back (ST-M2-3).
- **Rating** is `files.rating`: none, general, sensitive, questionable or explicit. Later
  sources (M5) may only fill an empty rating.
- `files.tag_count` counts the distinct tags given to the file; tags added by rules are not
  counted. It serves `tags:0` and `tags:<5`.

### 3.3 Rules

- **Synonym:** `fgo` → `series:fate/grand_order`. Each tag has at most one target. Chains
  resolve to the last target.
- **Parent:** `character:saber` → `series:fate`. A tag can have several parents, and parents
  can have parents.
- A rule that would close a loop is refused, and the message names the loop
  (`saber → fate → saber`). The check resolves synonyms first and covers both rule types.
- The parents of a synonym count as parents of its preferred tag for as long as the synonym
  rule exists.
- `TagGraph` is an immutable snapshot built when the library opens and replaced after each
  rule change:
  - `Resolve(tag)` → the preferred tag.
  - `Ancestors(tag)` → every parent, direct or not.
  - `Expand(tag)` → every given tag that makes a file match `tag`: the tag itself, its
    synonyms, its descendants and their synonyms.
- **Shown tags of a file** = the preferred form of every given tag, plus their ancestors.
  A tag that is there only through a rule is "added by" its nearest given tags.
- Removing a shown tag removes every given tag that resolves to it. If a rule still adds it,
  it stays, now shown as added by that rule.

### 3.4 Rename, merge, delete

- **Rename** changes the name or the group of a tag; every file follows because rows hold ids.
- Renaming to a name that exists offers a **merge** of X into Y: rows, rejections and rules
  of X move to Y (duplicates and self-references dropped), then X is deleted. A merge that
  would create a loop is refused before anything changes.
- With "Keep the old name as a synonym" ticked, a tag with the old name remains as a synonym
  of the new one.
- Smart folders that mention the old name are rewritten in the same transaction
  (`QueryRewriter`, §5.4).
- **Delete** removes the tag and its rules after a confirmation that shows the file count.
  Smart folders that used it show the unknown-tag warning.
- "Clear unused tags" lists tags with no files, no rules and no smart folder, and deletes the
  ones left ticked.

## 4. Schema

Two migrations: `0004_tags.sql` (M2a) and `0005_folders.sql` (M2b). All tables are `STRICT`; times are UTC Unix milliseconds. The
M1 rule applies: a backup is taken before the migration.

```sql
-- M2a
ALTER TABLE files ADD COLUMN rating    INTEGER CHECK (rating BETWEEN 0 AND 3);  -- 0 general … 3 explicit; NULL none
ALTER TABLE files ADD COLUMN tag_count INTEGER NOT NULL DEFAULT 0;

CREATE TABLE tag_groups (
  id       INTEGER PRIMARY KEY,
  name     TEXT    NOT NULL UNIQUE,      -- canonical; '' is general
  display  TEXT    NOT NULL,
  color    TEXT    NOT NULL,             -- palette token name, never a raw colour
  position INTEGER NOT NULL,
  built_in INTEGER NOT NULL DEFAULT 0 CHECK (built_in IN (0, 1))
) STRICT;

CREATE TABLE tags (
  id          INTEGER PRIMARY KEY AUTOINCREMENT,
  group_id    INTEGER NOT NULL REFERENCES tag_groups(id),
  name        TEXT    NOT NULL,          -- canonical
  display     TEXT    NOT NULL,
  file_count  INTEGER NOT NULL DEFAULT 0,   -- files not in the Trash that were given this tag
  match_count INTEGER,                   -- the same through rules; NULL when no rule touches the tag
  last_used   INTEGER,                   -- last time the user added it (recent tags, warm-up)
  created_at  INTEGER NOT NULL,
  UNIQUE (group_id, name),
  sort_key    TEXT    NOT NULL DEFAULT ''    -- the name with its numbers marked, to order by (0007)
) STRICT;
CREATE INDEX ix_tags_name ON tags(name);
CREATE INDEX ix_tags_sort ON tags(sort_key, name);
CREATE INDEX ix_tags_group_sort ON tags(group_id, sort_key, name);

CREATE VIRTUAL TABLE tags_fts USING fts5(
  name, content = 'tags', content_rowid = 'id', tokenize = 'trigram');
-- + insert/delete/update-of-name triggers keeping tags_fts in sync

CREATE TABLE tag_origins (id INTEGER PRIMARY KEY, name TEXT NOT NULL UNIQUE) STRICT;  -- 1 = 'manual', 2 = 'ai'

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
-- + two triggers on files that keep tags.file_count right when a file enters or leaves the Trash,
--   or is deleted while it is not in the Trash
```

```sql
-- M2b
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

ALTER TABLE import_review ADD COLUMN folder_target TEXT;   -- JSON, see §7.3

-- 0006_folder_moves.sql: the places folders left, by rename or move (§7.3).
CREATE TABLE folder_moves (
  id        INTEGER PRIMARY KEY AUTOINCREMENT,
  parent_id INTEGER NOT NULL,            -- 0: at the top. No references: a deleted folder can come back by undo
  name_key  TEXT    NOT NULL,
  folder_id INTEGER NOT NULL
) STRICT;
CREATE INDEX ix_folder_moves_place ON folder_moves(parent_id, name_key, id);

CREATE TABLE export_items (
  job_id    INTEGER NOT NULL REFERENCES jobs(id) ON DELETE CASCADE,
  seq       INTEGER NOT NULL,
  file_id   INTEGER NOT NULL,            -- no reference: a purged file is reported, not dropped silently
  rel_path  TEXT    NOT NULL,            -- planned name below the target folder
  done      TEXT,                        -- NULL, or the outcome
  PRIMARY KEY (job_id, seq)
) STRICT, WITHOUT ROWID;
```

- `file_count` and `tag_count` change in the same transaction as `file_tags`. Trash and restore
  adjust `file_count` through triggers, so no code path can forget it (measured: about 0.06 ms per
  file). "Check library" recomputes both and reports a difference.
- `rating:` and `tags:` searches read their own small indexes into a file set (§5.3). M1b's eight
  sort indexes stay as they are; carrying `tag_count` in them would rewrite eight entries for each
  tagged file **(C)**.
- `match_count` is recomputed in the background after a rule or tag change that touches it, and
  after files enter or leave the Trash, so it may lag by a few seconds. It is only shown, never
  used to find files.
- **Size:** about 27 bytes per (file, tag) row including the second index, measured. A library
  of 50,000 files with 30 tags each adds about 40 MB; 500,000 files add about 400 MB, which
  each backup also carries. With up to 11 backups (T8) that is about 0.9 GB of backups for 50,000
  files and 9 GB for 500,000.

## 5. Search

### 5.1 Grammar additions

| Text | Meaning |
|---|---|
| `saber`, `character:saber` | files that show the tag. Without a group, the name matches in every group **(C)** |
| `tag:"type:soul"` | always a tag, for names that look like a search word |
| `blue_*`, `*_eyes`, `artist:*` | any tag that fits; `*` works anywhere in the name and is an ordinary character in quotes. A bare `*` is an error |
| `tags:0`, `tags:<5` | number of tags given to the file |
| `rating:g` / `s` / `q` / `e`, `rating:general` …, `rating:none` | the file's rating |
| `folder:Fate/Saber`, `folder:none` | in that folder or below; in no folder (M2b) |

- **Brackets inside a word belong to the word.** M1's parser cuts `saber_(fate)` into a word
  and a group. In M2, `(` opens a group only at the start of a term. Inside a word, text up to
  the matching `)` is part of the word. A `)` with no open bracket in the word ends it, so
  `( saber_(fate) | rin )` works. A name that cannot be typed plainly, such as `:)` or `-_-`,
  works in quotes, and suggestions insert the quotes.
- **An unknown prefix is a tag with a colon** (`re:zero`), unless its value starts with
  `<`, `>` or `=`. Then it stays M1's "no search term with this name" error.
- The parser stays pure: it receives the group names (`SearchVocabulary`) and returns
  `TagPredicate`, `TagPatternPredicate`, `TagCountPredicate`, `RatingPredicate` and
  `FolderPredicate`. `BareWordPredicate`, which M1b accepts but matches with nothing, and its
  hint go away. `folder:` stays an unknown search term until M2b.
- **An unknown tag is a warning, not an error.** The search runs, the term matches nothing
  (so `-unknown` excludes nothing), and its chip says "No tag `saberr`. Did you mean `saber`?"
  with one click to fix it. The same applies to an unknown folder.

### 5.2 Why a tag index

The frame allows an in-memory tag index if SQL misses the budget (3-tag query under 30 ms at
500,000 files). It does. Measured on 2026-12-21 with Python's SQLite 3.55 on 4 cores, on a
synthetic library of 500,000 files and 14.7 million tag rows (first page of 512):

| Search | Best single SQL form | With file sets in memory |
|---|---|---|
| three very common tags | 6 ms | 3 ms |
| common + medium + rare | 4 ms | under 1 ms |
| parent with 200 child tags + two tags | 86 ms | 2 ms |
| two such parents + one tag | 105 ms | 4 ms |

No single SQL form is good for all of them: the form that takes 6 ms on the first row takes
over 200 ms on the second. The right column excludes loading a tag's set the first time. That
varied from 45 ms to 1.9 s for all tags of a search with a cold disk cache. These are rough
prototype numbers; the M2a benchmark (§11) replaces them.

### 5.3 `TagIndex` and `FileSet`

- `FileSet` is an immutable set of file ids: a sorted `int[]` when sparse, a bitset when
  dense. It has and, or, and-not, count and contains. It is our own type, with no new
  dependency **(C)**.
- `TagIndex` keeps one `FileSet` per given tag, loaded from `file_tags` on first use, least
  recently used first out, 64 MB cap **(C)**. A pattern such as `artist:*` is one SQL query
  whose result is cached until any tag changes. `rating:` and `tags:` terms are sets of the same
  kind, read from their indexes and dropped when a rating or tag count changes.
- **Warm-up:** after the first grid paint, at the lowest priority and yielding to imports and
  searches, it loads the most recently and most often used tags, up to 8 MB **(C)** (16 MB missed the idle-memory budget, measured 2026-12-22).
- **Folders** (M2b) use the same kind of set, published by `FolderService`.
- **Consistency:** `TagService` tells the index about each committed change, and the index drops
  the affected sets; the next search reads them again. Dropping works in any order, patching
  would not **(C)**. A load that a commit overtook is discarded and repeated. A running search keeps
  the sets it started with, so its later chunks agree with its first one.
- **Compiling.** Each largest part of the query made only of tag and folder terms becomes one
  `FileSet`. Everything else stays the SQL that M1b builds, with its sorts, views and keyset
  chunks. The set joins the SQL in one of two ways:
  - **list:** `files.id IN (SELECT value FROM json_each($ids))`: SQLite looks up each file and sorts;
  - **walk:** a function `in_set(slot, files.id)` registered on that connection, evaluated while
    SQLite walks the sort index and stops at the first 512 matches.
- **Which one (changed 2026-12-22, was: list up to 50,000).** Measured in .NET at 500,000 files
  (first page, sets loaded, median ms; "far end" = every match sits at the end of the sort):

  | Matches | List, spread | Walk, spread | List, far end | Walk, far end |
  |---|---|---|---|---|
  | 1,000 | 2 | 40 | 0.4 | 67 |
  | 5,000 | 9 | 7 | 3 | 55 |
  | 20,000 | 26 | 1 | 9 | 52 |
  | 50,000 | 43 | 0.5 | 22 | 42 |

  Up to 5,000 matches: list. From 5,000 to 50,000: walk, but the function gives up after 60,000
  rows (about 7 ms), and the list takes over. Above 50,000: walk. The M2a benchmark fixes the three
  numbers.
- **Worst case (ST-M2-4):** more than 50,000 matches, all at the far end, takes 42 to 67 ms, above the
  30 ms budget. It is rare and still quick to the eye, so up to 100 ms is accepted for this case only
  **(C)**. Only if the benchmark shows more is the fallback built: a cached array of file ids per
  view and sort, tested against the `FileSet` without SQL.
- **The function must not outlive its search.** One registered through SQLitePCLRaw stays on the
  connection after it returns to the pool, with its old set (seen 2026-12-22). So it is replaced
  with a refusing one before the connection is closed.
- **NativeAOT:** the callback works in a NativeAOT build on linux-x64 with the bundled SQLite 3.54.0
  (2026-12-22). Windows is not proven yet: the published app's self-test runs there on CI (§11).
- File ids above `int` range are refused at load with a clear error, never truncated.

### 5.4 Saved text and renames

Smart folders store the search text as typed. `QueryRewriter` uses the parser's spans to
replace exactly the terms that named the renamed tag, group or folder, and quotes the new name
when needed. Text outside those terms is untouched. A pattern (`sab*`) is never rewritten.

## 6. Tagging on screen

### 6.1 Tag box and suggestions

- `T` in the grid focuses the tag box at the top of the inspector. Esc returns to the grid.
  Single-key shortcuts act only while the grid has focus.
- **Enter adds exactly what was typed.** Down or Tab picks a suggestion first. A tag that
  does not exist yet is marked "new" in the list. A comma or a line break separates several.
- A name typed without a group means the general tag of that name. If there is none and
  exactly one other group has the name, Enter uses that tag (`saber` → `character:saber`)
  instead of creating a second one. If several groups have it, the list asks which **(C)**.
- Suggestions (10): the exact name, then names that start with the text, then names that
  contain it; by file count within each, then by name. Wherever tags are listed by name, the
  numbers in names count as numbers (`zz2`, `zz3`, `zz19`, `zz20`). A synonym shows its target:
  `fgo → fate/grand_order`. Typing `artist:wl` limits them to that group.
- Start-of-name matches use `ix_tags_name`; contains-matches use the trigram table from three
  characters on. One or two non-ASCII characters (Japanese) fall back to a `LIKE` scan.
- **Mistyped groups:** for `artits:wlop` the "new" line says "new general tag artits:wlop" and,
  when a group name is close, offers `artist:wlop` first (ST-M2-5).
- Tags with no files are suggested only when they have a rule or match exactly. Undoing the edit
  that created a tag removes the tag again if nothing else uses it.
- Recently used tags show while the box is empty, once the user goes to it (click, Tab, T). A focus that only comes back (a dialog or menu closed, the window came back) opens no list; typing or Down does.
- Alt+Left / Alt+Right move to the previous or next file and keep the focus in the box.
- Ctrl+Shift+C copies the given tags of the file as text, one per line; Ctrl+Shift+V adds
  copied tags to the selection.
- The search box uses the same suggestion list for its tag terms. Spaces separate terms there, so
  `blue eyes` means two tags. When the plain words just typed form the start of one tag, the list offers
  it (`blue_eyes`) in place of all of them, and so does the unknown-tag warning **(C)**.

### 6.2 Tag panel

- One file: tags by group in group order, each with its file count. A tag that only a rule
  adds is dimmed with "from saber" and has no remove button.
- Several files: each tag shows "all 40" or "12 of 40", with "add to all" and remove. Tags
  from rules show "from rules".
- Rating is a small picker under the tags; a mixed selection shows "mixed".
- Click a tag to search for it in the current view. When All files has more matches than the
  current view, the status bar shows "12 more in All files" as a link **(C)**. The context menu can add it to the search, exclude it,
  rename it, or add a synonym or parent.

### 6.3 Many files

- One edit is one undo step, whatever its size. Up to 5,000 (file, tag) pairs are written in one
  transaction; larger edits in chunks of 5,000 pairs with progress and Cancel, so imports are not
  held up (measured: 10,000 pairs in 0.25 s). Cancel keeps the finished part, which Ctrl+Z can still undo.
- Counts for more than 5,000 selected files load in the background.

### 6.4 Archive

- `A` archives the selection; Shift+A returns it to the Inbox. In the Inbox view, archived
  tiles leave and the focus moves to the next file, as Del does in M1b.
- Every archive step shows "Archived 3 files" with Undo in the status bar, so an accidental `A`
  is noticed (ST-M2-6).
- Neither works in the Trash view. There the tag panel is read-only **(C)**.
- Editing tags never re-runs the search: a file that no longer matches stays in the grid until the
  next search or F5, so the user keeps the place (confirmed by the user 2026-12-22).

### 6.5 Undo

- `UndoHistory` holds the steps of this session for tags, rating, archive, rename, merge,
  delete, rules and folders. M1b's undo for Trash joins it. M1b ties that undo to its toast; in
  M2 the toast's button undoes its own step, and Ctrl+Z undoes the newest step even after the toast
  is gone. Ctrl+Z while a Del is still running keeps undoing that Del.
- A step stores the exact rows it added and removed, so undo does not remove a tag the file
  already had. It applies to what still exists; files purged since are skipped and counted.
- 100 steps, 64 MB. A single step too large to keep asks first: "This can't be undone.
  Continue?" **(C)**
- Ctrl+Z in a text box undoes text there. Redo is out of scope.

### 6.6 Tags page

- A "Tags" entry in the sidebar shows every tag in the centre pane: name, group, files,
  synonyms, parents. It has a filter box, sorting, and a list for groups and their colours.
- Actions: rename, merge, change group, delete, add or remove rules, clear unused tags.
- The list is virtualized and reads pages from the database.

## 7. Folders

### 7.1 Folders

- A tree in the sidebar. A file can be in any number of folders. Deleting a folder deletes
  its subfolders and memberships, never files. Moving a folder into its own subtree is refused.
- Opening a folder shows its files and those of its subfolders. The "Include subfolders"
  switch is on by default and remembered. Trashed files are hidden but keep their membership,
  so restoring brings them back to it.
- Add files by dragging tiles onto a folder or with `F`, which opens a picker that filters as
  you type and can create a folder. Shift+Del removes the selection from the open folder, not
  from subfolders. Del still moves files to the Trash.
- **Own order:** the sort "My order" is offered for a single folder without subfolders. There,
  dragging tiles moves them. New files go to the end.
- A search while a folder is open looks only inside it; the scope is shown before the search
  box and can be cleared.

### 7.2 Smart folders

- "Save this search" stores the text, view and sort under a name. Opening one puts the text
  back in the search box and runs it, so `imported:7d` stays relative.
- Editing the text then offers "Update" and "Save as new". Smart folders form a flat list.

### 7.3 Folder import

- "Add folder" and dropped folders get the tick box **"Recreate folders in Curio"**, on by
  default; the choice is remembered. The tree starts with the chosen folder's own name. At
  each level an existing folder with the same name is reused, ignoring case.
- Importing while a Curio folder is open offers that folder as the place to put the files **(C)**.
- `ImportJobPayload` gains an optional `FolderTarget` (`ParentFolderId?`, `Path` as a list of
  names). Payloads saved by M1b have none and still work. The commit that settles the file
  creates missing folders and adds the membership, so skipped files leave no empty folders.
- The membership goes to the file the import resolves to: the stored file, the file already
  in the library, the kept file with the same pixels, or the original that replaced it.
- A held file carries the target in `import_review.folder_target`. Import anyway and Restore
  now apply it; Skip and Discard drop it. If the parent folder was deleted meanwhile, the
  path is created at the top level.
- Disk names are sanitized for display; a name that is empty after that becomes "Folder".
- An import follows a folder that is renamed or moved after it was asked for, also when it
  waits, is retried or is held in Import review, which shows the present name. Each rename and
  move writes down the place the folder left (`folder_moves`); a target carries the number of
  the latest one at the time it was made (`Since`) and looks there first. A new folder of the old
  name is only for imports asked for from then on. Two limits: when a folder is moved out of its
  parent and the parent is then deleted while the import runs, the parent and the path below it
  are made again by their names, as for any deleted folder. A folder that was at a place only for
  a while after the import was asked for is taken for the folder of that place.

## 8. Export

### 8.1 Dialog and names

- Exports a selection, or a folder with or without its subfolders (which then become real
  folders). The dialog has the target, the pattern with a live preview of the first five
  names, "Write a text file with tags" (off), and the total size against free space.
- Tokens: `{name}` (first arrival name without extension), any group name such as `{artist}`,
  `{character}` or `{series}`, `{rating}`, `{number}` (position in the current order,
  zero-padded), `{date}` (import date), `{hash}` (SHA-256), `{md5}`. `[…]` is left out when a
  token inside is empty. `/` makes a subfolder. `{{`, `}}`, `[[` and `]]` are literal.
- Several values are joined with ", ", at most three, then "+2" for the rest. Tags are the
  shown ones, so parents count. The default is `{name}`; the last pattern is remembered.
- An unknown token or an unclosed bracket is an error in the dialog, and Export is disabled.

### 8.2 Safe names

- A token's **value never makes a folder**: `/` and `\` in `fate/grand_order` become `_`.
  Only a `/` typed in the pattern does.
- Each part goes through the Windows rules on every OS: invalid characters become `_`,
  trailing dots and spaces are cut, reserved names get a leading `_`, and an empty part
  becomes `_`. `.` and `..` can therefore never appear as a part.
- A part is at most 120 characters and the full path at most 240; the name is shortened,
  never the extension. The extension is always the stored one, so types M1 stores as `.bin`
  stay `.bin`.
- The target may not be inside the library folder or the files root. Before writing, the real
  path of each subfolder must still be inside the real target, so a junction cannot lead out.

### 8.3 Running

- Export is a job (`export`): names are planned once into `export_items`, so a restart
  continues with the same names. The rows go when the report is dismissed.
- Each file is copied to a temporary name in its folder, checked against its SHA-256, given
  its Mark of the Web back if it had one, then renamed **without overwriting**.
- If the name is taken: the same bytes count as "already there"; other bytes get ` (2)`,
  ` (3)` and so on.
- A missing or damaged stored file, or one purged since planning, is reported and the rest
  continue. A full disk pauses the job as M1's imports do. Cancel keeps finished copies and
  removes the temporary one.
- Files in the Trash are never exported.

### 8.4 Text file

- `picture.txt` beside `picture.jpg`, UTF-8 without BOM. One shown tag per line in canonical
  form with its group (`artist:wlop`, `blue_eyes`), in group order, parents included. The last
  line is `rating:explicit` and so on, or absent when there is none.
- With text files on, `picture.jpg` and `picture.png` in one folder would share
  `picture.txt`, so the plan numbers the second name.
- A text file that already exists with other content is left alone and counted in the report.

## 9. Errors and safety

| Case | What happens |
|---|---|
| Rule loop, merge that makes a loop | refused with the loop named; nothing changes |
| Name empty after cleaning, or too long | message at the box; nothing is added |
| Group name taken by a search word | refused with the reason |
| Database write fails | toast with the reason; the panel reloads the true state |
| Library busy (files-root move) | tags and folders still work; export waits, as imports do |
| Unknown tag or folder in a search | warning chip, search still runs |
| Search text of a smart folder no longer valid | it opens with the error chip; nothing is deleted |

- **Backups (T8):** `BackupService.Rotate` keeps the 7 newest backups. Of the ISO weeks whose
  newest backup is not one of those 7, it also keeps the newest backup of the 4 latest. Weeks
  follow the UTC stamp in the file name. Files it does not recognize are left alone, as today.
- **Restoring an older backup:** M1b restores the newest usable one, offered when the library is
  found damaged; the next older one is offered when that does not open. M2a adds "Restore a
  backup…" to the Library menu: a list of the backups with date and size, and a warning that
  tagging and settings changed since are lost. It closes the library and uses M1b's
  `LibraryRestore` for the chosen file. The replaced database stays beside it as
  `library-replaced-<time>.db`, is never rotated away, and is listed too, so a restore can be
  reversed **(C)**. Files imported after that backup are taken in again by the start-up check, without
  their tags and names; only those the backup remembers as deleted or skipped, and leftovers from
  the Trash, wait in Import review. Nothing is deleted until the files were looked at.
- **Where things are stays current:** the restored database takes over today's files folder and backup
  folder settings, so a backup from before a move does not look for the files in the old place **(C)**.
- Every value from the user reaches SQL as a parameter. FTS and `LIKE` text is escaped as in
  M1's `SqlCompiler`.
- Tag, folder and file names shown on screen are sanitized (bidi and control characters).
- Export is the only M2 feature that writes outside the library, and it never overwrites or
  deletes a file it did not create.

## 10. UI rules

All text in `Strings.resx`, colours and sizes from `Themes/Tokens.axaml` (new: the tag group
palette for both themes, checked for text contrast of at least 4.5:1), compiled bindings only.
Group colour is never the only sign: the group heading is always shown.

## 11. Testing and budgets

- **Core:** canonical form (NFKC, Japanese, emoji, bidi, underscores only), group prefix
  cases (`re:zero`, `artist:re:zero`), `TagGraph` against a naive model with random rules,
  `FileSet` against `HashSet<int>`, parser cases from §5.1, rewriter round trips, `NamePattern`
  with hostile values (`../`, `CON`, 300 characters, trailing dots).
- **Data:** migration from every earlier version; counts after random edit sequences equal a
  recount; search results equal a naive evaluation of the same query on random libraries;
  index versus concurrent writes; undo restores the exact rows; folder import through every
  import outcome; export resume at each crash point, collisions, junction in the target;
  backup rotation over weeks with gaps, and pre-migration backups between daily ones.
- **App:** view-model tests and snapshots: `tags-one-file`, `tags-many-files`,
  `tag-suggestions`, `tags-page`, `folder-tree`, `export-dialog`.
- **Benchmarks** (`Category=Performance`; 500,000 files, 15 million tag rows):

| Measure | Budget |
|---|---|
| first page, 3-tag query and parent with 200 children, sets loaded | < 30 ms |
| suggestions per keystroke, 100,000 tags | < 10 ms |
| add one tag to 10,000 files | < 1 s |
| cold start to first grid paint | < 1.0 s, unchanged |
| idle RAM after warm-up, playback off | at most 20 MB more than before M2 **(C)**; M1b already measures 188 MB on Linux against the 150 MB budget (`ts-ahp.38`) |
| 1,000 files to the Trash, 30 tags each | reported against M1b |
| the same, all matches at the far end of the sort | < 30 ms up to 50,000 matches; < 100 ms above, else the §5.3 fallback |
| first use of a tag, cold | reported at 50,000 and 500,000 files |

- **NativeAOT:** the SQLite function callback (`in_set`) runs in the published build's
  self-test on Windows CI, in the first bead that uses it.

## 12. Phase content (for the plan)

- **M2a:** schema and tag types; `TagGraph`; `FileSet` and `TagIndex` with the AOT proof;
  `TagService` with counts and rejections; parser and compiler; suggestions; undo; tag box and
  panel; rating; bulk edits; archive; search suggestions and warnings; Tags page; weekly
  backups and "Restore a backup…" (built first, before any tag can be lost); benchmarks; Windows smoke M2a.
- **M2b:** folder schema and service; sidebar tree, picker, drag and drop, own order; folder
  scope and `folder:`; smart folders and the rewriter for them; folder import; name patterns;
  export job; export dialog; Windows smoke M2b.
- `QueryRewriter` is built in M2b with smart folders; M2a renames have nothing to rewrite.

## 13. Out of scope for M2

URLs and relations (M5, M7); site tag and rule import (M5); AI tags; importing tags from
other programs; reading `.txt` tag files on import; viewer (M3); redo; the command palette;
linked folders and mirrors (M11).

## 14. Re-check against the finished M1b (done 2026-12-22, `539a8ec`)

| Checked | Result |
|---|---|
| Backups and restore | `Rotate` keeps the 7 newest; restore is newest-first and also offered while the library is open. §9 rewritten |
| Migrations | M1b ends at 0003, so 0004 and 0005 (§4). The new columns do not touch M1b's indexes |
| Search | as assumed, except that a plain word is accepted and matches nothing. Four test files expect the M1 behaviour and change. Name and hash searches are "list-driven" there; a list join is treated like them (§5.3) |
| Trash and undo | undo is tied to the toast; §6.5 says what replaces it |
| Shortcut keys | `A`, Shift+A, `T`, `F`, Shift+Del, Alt+arrows, Ctrl+Shift+C and Ctrl+Shift+V are free |
| Inspector | an "Info" tab in the right pane; tag box and panel go at its top, above the file details |
| Import review | `folder_target` concerns M2b only; checked again when M2b is planned |
| Settings | M2a adds none |
| Benchmark library | `SyntheticLibrary` (500,000 files) is extended with tags |
| Function callback under NativeAOT | works on linux-x64 (§5.3); Windows runs in CI |

GitHub starts no CI jobs for this repository at the moment (account billing), so nothing has run on
Windows since M1b's Task 7a. M2a can be built meanwhile; its Windows checks wait for CI.

## 15. Changes to the architecture spec

Applied on 2026-12-22, together with the re-check:

- §5: `backups/` keeps 7 newest plus 4 weekly (T8).
- §6: `namespaces` → `tag_groups`; `tag_implications` → `tag_parents`; `tag_counts` → columns
  on `tags`; new `tag_rejections`, `files.rating`, `files.tag_count`; rules apply live (T1).
- §7: the in-memory tag index is needed, not optional (§5.2).
- §8: folder import recreates folders (T3).
- §9: Ctrl+K moves out of M2 (T7); rating is a file property (T5).
- §12: M2 delivers rating; M10 gains the command palette.

## Stress Test Results: M2 tags and organization (`ts-6lt`)

### Resolved Decisions
- **ST-M2-1 Tagging work is irreplaceable** (user): 4 weekly backups besides the 7 newest. Undo
  ends when Curio closes, and a merge or delete cannot be reversed after that. The review also
  found that nothing let the user pick an older backup, so M2a adds "Restore a backup…" (§9).
- **ST-M2-2 Late feedback on tagging** (user): a Windows checklist after each phase.
- **ST-M2-3 Removed site tags coming back through a synonym:** rejections compare preferred tags.
- **ST-M2-4 Index worst case:** matches clustered at the end of the sort made the row-by-row walk
  miss the budget. Threshold raised, case added to the benchmark, fallback named. (2026-12-22: a
  walk that gives up early replaces the raised threshold, §5.3.)
- **ST-M2-5 Typos in a group name** would have created general tags unnoticed: the new-tag line
  says which group it goes to and suggests the close one.
- **ST-M2-6 Single-key archive** can be hit by accident: visible message with Undo.
- **Scope of a clicked tag:** stays in the current view and says when All files has more.
- **Security:** user and site text reaches SQL only as parameters; export values cannot create
  folders or leave the target; Mark of the Web is restored; types stored as `.bin` stay `.bin`.
  Residual risk: another program could swap a target subfolder for a junction between the check and
  the write. Accepted, because it needs a hostile program already running as the user.
- **Scale:** memory is capped (64 MB sets, 64 MB undo); backups grow with the tag rows (§4).

### Changes Made
- §1 T8, T9; delivery and §12 (checklists, backups first); §3.1 commas; §3.2 rejections; §3.3
  parents of synonyms; §5.1 quoted `*`; §5.3 threshold, worst case, fallback; §6.1 group typos,
  unused tags; §6.2 scope hint; §6.4 archive message; §9 backups; §11 tests and budget; §14; §15.

### Deferred / Parking Lot
- Purging a trashed file loses its tags. Importing it again starts without them.
- Undo that survives a restart.

### Confidence Assessment
- Overall: **High** for the data model, rules and folders; **Medium** for the tag index until the
  M2a benchmark runs in .NET and the callback has run on Windows.
- Re-checked 2026-12-22 against the merged M1b (§14); the App parts now rest on real code.

## Build amendments (M2a, 2026-12-22)

Where what was built differs from the text above, and why. Numbers are Linux; nothing of M2a has run on Windows.

- §3.1: names are cleaned with `DisplayText.SanitizeName`, not `SanitizeForDisplay`: it removes a superset of characters.
- §3.1, §5.1: a full-width colon splits a group like `:`: a Japanese input method types it.
- §3.4: "Change group" is part of Rename (`group:name`; no prefix means general): one dialog instead of two.
- §3.4: Add synonym on tag X makes the typed tag a synonym of X: the panel shows only preferred tags.
- §4: 0004 also adds `ix_tags_count` and `ix_tags_length` for the suggestion budget; `ix_tags_count` slows 1,000 files to the Trash from about 0.96 s to 1.3–1.6 s.
- §4: 0004 rebuilds `findings` so that Check library can record wrong tag counts.
- §4, §6: tags are ordered by name with numbers as numbers (bead `ts-uee.54`). Migration `0007_tag_sort_key` stores `sort_key` (`TagName.SortKey`: each run of ASCII digits becomes `0`, a character for its number of significant digits, then those digits), adds `ix_tags_sort` and `ix_tags_group_sort` (without the second, the page of one large group took 120 ms, not 8) and puts `sort_key` into `ix_tags_count`. The migration fills the keys from C# in its own transaction, not by a SQL function, because of NativeAOT. Names that differ only in leading zeros go by name. The tag panel orders the shown names by the user's culture, numbers as numbers.
- §5.1: a `-` before `_` does not negate, because `-_-` is a tag; a quoted `"artist:wlop"` still means the group.
- §5.3: warm-up loads up to 8 MB, not 16: 16 MB missed the idle-memory budget.
- §5.3: the far end with 50,000 matches takes 36–53 ms against its 30 ms; no setting of the three numbers fixes it (bead `ts-uee.28`).
- §6.1: the search box's list sits under the whole search bar, so that it does not cover the chips.
- §6.1: suggestions for starts or groups with more than 1,000 tags walk by file count, to stay under 10 ms.
- §6.1: a closest name compares all names of similar length for 3 to 10 characters (trigrams miss swapped letters), and is not offered under 3.
- §6.1: a pasted tag without a group is general (no other-group lookup); a paste takes at most 200 lines of 200 characters.
- §6.2: a general tag clicked or picked for a search matches that name in every group: the grammar has no "general only".
- §6.3: editing the tags or rating of one file shows no message, so that it does not cover the panel; Ctrl+Z still works.
- §6.5: a rename, merge, delete or group change is undone only while no newer structure change stands, and a rule or added group only while no newer change builds on it: undoing out of order gave wrong results.
- §6.6: reading the Tags page's ids takes longer than the plan's 10 ms (12 ms by name, up to 140 ms by last use), off the UI thread.
- §9: a restore cut short is finished at the next open, so that a crash cannot leave the library without a database.
- §9: a library whose rules already loop opens with the rules off and a banner, instead of failing.
- §11: the NativeAOT self-test of `in_set` has run on linux-x64 only; Windows CI is not running.
- §11: idle memory with 15 million tag rows was 224 MB at 16 MB warm-up; 8 MB gave 202–204 MB in a trial build, and the merged code (`4c49150`) measures 205 MB. Not measured on Windows.
- §6.5: undoing a group delete is refused when a general tag made since starts with the group's prefix: it could no longer be typed.
- §9: the rotation never deletes the backup just made. Backups stamped later than now (a wrong clock) take none of the 7 + 4 places and are kept by the same rule among themselves, so the folder holds at most 23. A backup is due when none is stamped within 24 hours of now, before or after.
- §9: the daily backup is also made while the library stays open, after another `quick_check`; a failed one is tried again a day later.
- §8: the tag recount of "Check library" waits for searches only, not for imports, and the tab says "Counting tags…".

## Build amendments (M2b, 2026-12-23)

Where what was built differs from the text above, and why. Nothing of M2b has run on Windows.

**Choices made while planning (the user can overrule):**

- §5.1: `folder:` takes the path from the top (`folder:Fate/Saber`). A folder of that name deeper in the tree is offered by the warning. A folder really called "none" is `folder:/none`.
- §5.4: moving a folder rewrites smart folders as renaming does, because both change its path. A move within the same parent rewrites nothing.
- §5.4: when a renamed tag's old name still exists in another group, a saved bare name becomes `(old|new)`, so that it finds the same files.
- §7.1: "My order" is offered while one folder is open without its subfolders: it has none, or "Include subfolders" is off. It always runs ascending, and a search saved with it is stored as "Imported".
- §7.2: saving a search while a folder is open puts `folder:…` in front of the saved text. The term includes subfolders, even when "Include subfolders" was off.
- §7.3: a held file remembers every place it was imported to, not only the first.
- §7.3: while a folder is open the import window offers "Put into <folder>", ticked; it is not remembered.
- §8.1: exporting a folder puts its own files directly into the target; subfolders become folders there. `{number}` counts in each folder, its width fits the largest. A folder is exported in "My order", a selection in grid order.
- §8.1: `{date}` is `2026-12-22`, in local time. A picture in two exported subfolders is written into both.
- §4: `export_items` also has `text_file` and `detail`.
- §6.5: undo covers folders and smart folders. Undoing "new folder" keeps the folder when files or folders came into it meanwhile.
- §8.3: a missing export target stops the export instead of failing every file.
- §8.1: the text-file tick box always starts off; only the pattern is remembered.

**Search and folders:**

- §7.3, §4: imports follow a folder that is renamed or moved while they run (migration `0006_folder_moves`, `FolderTarget.Since`). A deleted folder that undo puts at the top, its parent being gone, counts as moved. Limits: a parent deleted after the folder was moved out of it is made again by name, and a folder that only passed through a place is followed.
- §5.4: a renamed tag whose new name another tag has too is written with its group (`artist:dog`). A grouped term whose tag moves to general becomes the bare name, which matches any group: the grammar has no "general only". A general tag that moves into a new group of its own prefix keeps its text, which already reads as that tag.
- §6.5: a removal undone out of order (under a newer move) places the files behind their old neighbours, so the order can differ from before.
- §7.1: in "My order" a reorder while the list is still loading can leave a file out until the next search; the grid searches again when the open folder changes.
- §7.1: a folder name must hold something visible; a name of only invisible characters is refused (an imported one becomes "Folder").
- §7.1: the folder picker lists the exactly typed folder first. The folders used last come first otherwise, for this session only.
- §7.1: a tile drag scrolls the grid ("My order") and the folder tree near their edges. No drag starts in the Trash view or by touch.
- §7.3: news from imports reaches the grid at the pace of import progress, not at once.
- §7.3: imports with "send originals to the Recycle Bin" now check again, right before recycling, that a held file is still held or stored (an older race).

**Export:**

- §8.2: the target is refused inside the library folder, the files folder and also the backup folder. Aliases into them (`subst`, mapped drives, `\\localhost\c$`, 8.3 names) are resolved through Windows' final paths, and any folder that carries the marks of a Curio library is refused (`.curio-library`, or `library.db` beside `thumbs.db` or a `files` folder). A network share rooted below those marks stays open.
- §8.2: a name part ending like a shell object id (`.{…}`) gets `_` for the dot; a part with nothing visible becomes `_`.
- §8.1: `{number}`, `{date}` and `{hash}` win over a user group of the same name, which then cannot be used in a pattern. There is no token for general tags.
- §8.1: folders whose names clean to the same text merge; their files are numbered apart.
- §8.3, §8.4: with text files on, a numbered name is taken only when its `.txt` is free too, so that no picture ends up beside another's tags.
- §8.3, §9: a full target disk or a missing target does not pause the export queue. That export is set aside with "Continue" and "Cancel", and the next one starts. A missing files folder still pauses all exports.
- §8.3: a file too big for the target's file system (FAT32) fails with its own reason instead of pausing for ever.
- §8.3: files trashed or purged between pressing Export and the planning are listed in the report.
- §8.3: a files-folder move waits for a running export to finish.
- §8.3: an export does not wait behind queued imports.
- Jobs panel: a "Clear finished" button was added (the plan assumed one existed).
- §8.3: another program swapping a folder for a junction between the last check and the write remains the accepted residual risk (stress test, Security).

