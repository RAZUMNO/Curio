# M2b Folders and Export Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use beads-superpowers:subagent-driven-development to implement this plan task-by-task. Each Task is one bead under epic `ts-uee` (ids in the table below). Steps within tasks use checkbox (`- [ ]`) syntax for human readability.

> **Build process (RAZUMNO, project instructions, 2026-12-22):** easy tasks (UI layout, wording, tests, docs) are implemented on Sonnet at Medium effort with no per-task review. Risky tasks (native code/interop, file deletion, security, concurrency) are implemented on Sonnet at Medium effort and get a quick single-pass Opus review at Low effort right after. Opus reviews at Low effort in batches at the checkpoints **after Tasks 8, 12 and 18**, covering the tasks since the last checkpoint. The final whole-milestone review runs on Opus at High effort, at most two rounds. Fix rounds count as implementation. The task list says which task is easy and which is risky. If the project instructions change, they win.

**Goal:** Files can be sorted into a tree of folders, searches can be kept as smart folders, importing a folder rebuilds its tree in Curio, and a selection or a folder can be exported as ordinary files with names built from tags.

**Architecture:** Core gets the pure parts: folder names and tree, the `folder:` term, the query rewriter, the name pattern and safe export names. Data gets migration 0005, one writer for folders (`FolderService`) that publishes the tree and folder file sets to the same `TagIndex` the search uses, folder targets in the import commits, and an export job whose names are planned once into the database. The App gets the folder tree and smart folders in the sidebar, a folder scope in the search bar, the `F` picker, tile dragging, folder choices in the import dialog, and the export dialog with its report.

**Tech Stack:** as M2a: .NET SDK 10.0.405 · Avalonia 12.2.1 · CommunityToolkit.Mvvm 8.4.2 · Microsoft.Data.Sqlite 10.0.16 · xunit.v3 3.2.2 + Avalonia.Headless.XUnit 12.2.1. No new package.

**Spec:** `.internal/specs/2026-12-21-m2-tags-organization-design.md` (§4 M2b schema, §5.1, §5.3, §5.4, §7, §8, §9, §11, §12). Frame: `.internal/specs/2026-12-09-curio-architecture-design.md`. **Epic:** `ts-uee`.

**Start:** RAZUMNO wrote "Continue building. Follow project instructions" on 2026-12-22 after merging M2a. The spec wanted the M2a feedback from Windows before M2b (T9, ST-M2-2). Windows checks cannot run before GitHub Actions is back in the new year, so M2b is built first; feedback on both halves is handled together afterwards.

**Claude's calls in this plan (the user can overrule; list them in the PR body):**
- `folder:` takes the path from the top (`folder:Fate/Saber`). A folder of that name deeper in the tree is offered by the warning chip. A folder really called "none" is written `folder:/none`.
- Moving a folder rewrites smart folders just as renaming it does, because both change its path.
- When a renamed tag's name still exists in another group, a smart folder that used the bare name gets `(old|new)`, so that it finds the same files as before.
- "My order" is offered while one folder is open without its subfolders: it has none, or "Include subfolders" is off.
- Saving a search while a folder is open puts `folder:…` in front of the saved text. "My order" is saved as "Imported".
- A file held in Import review remembers every place it was imported to, not only the first.
- While a folder is open, the import dialog offers "Put into <folder>", ticked. It is not remembered.
- Exporting a folder puts its own files directly into the target; subfolders become folders there. `{number}` counts in each folder; its width fits the largest one. A folder is exported in "My order", a selection in the order of the grid.
- `{date}` is written `2026-12-22`, in local time.
- A picture that is in two exported subfolders is written into both.
- `export_items` gets two more columns than in the spec: what became of the text file, and a detail (the name used instead, or the reason of a failure).
- Undo covers folders and smart folders. Undoing "new folder" keeps the folder when files were imported into it meanwhile.
- A missing export target (an unplugged drive) sets that export aside instead of failing every file: a toast says so, its row has Continue and Cancel, and other exports go on.
- The text-file tick box always starts off; only the pattern is remembered.

**Plan format:** lean, as in M2a: files, interfaces, acceptance criteria, named failing tests and design, with code where the design is subtle. Implementers write the rest test-first against the real APIs. Where this plan and the code disagree, the code wins and the report says so.

**KB check:** 7 bead hits, 6 memory hits, 5 read. `avalonia12-gotchas` → UI Tasks 13–18. `ts-ahp.44` (locate folder after a restore) → not touched. `ts-tm3` (cloud folder as files location) → export into a synced folder is ordinary writing, nothing to do. `ts-uee.25` (full-width stars and quotes) → stays open; `folder:` accepts every colon form through `TagName.IsColon` as the other terms do. `ts-uee.26`/`.27` (undo that stays blocked) → Task 3 never leaves a step that can never be undone.

**Windows CI:** GitHub starts no jobs for this repository at the moment (account billing). Push at every checkpoint anyway. Junctions, the Mark of the Web on exported files, dragging tiles and long paths are proven on Linux only as far as Linux has them; the PR says so.

**Gate:** `dotnet --version` prints 10.0.405; the whole suite passed on the merged M2a head (4,550 tests).

## Global Constraints

All Global Constraints of `.internal/plans/2026-12-22-m2a-tags.md` hold (SDK, warnings as errors, AOT, dependency direction, bound SQL parameters, one writer, no slow work on the UI thread, closing, strings and tokens, sanitized names, shortcuts only with the grid focused, no live network, bead ids). In addition:

- Only `FolderService` writes `folders` and `folder_files`. Exceptions, each through the static helpers in `FolderRows`: the import commits (Task 9) and the rewriting of smart folders inside `TagService`'s transactions (Task 8).
- At most 5,000 membership rows per transaction. Deleting a folder, undoing that, and renumbering one folder are the exceptions: one transaction.
- `0001`–`0004` are never edited again. M2b's schema is `0005_folders.sql`; it may be amended in place until this milestone is merged.
- Folder sets and the tree are told to the index only **after** the commit, never from inside the writer.
- **Export is the only code that writes outside the library.** It never overwrites a file and never deletes one it did not create itself in this job. Every path it writes is checked right before writing: its real folder is inside the real target and outside the library folder and the files folder.
- New string prefixes: `Folders…`, `SmartFolder…`, `Export…`; existing prefixes elsewhere.

## Shared interfaces (the contract between tasks)

Every task uses these names and signatures exactly. A task that finds one unworkable stops and reports it.

**Core (`src/Curio.Core`)**
- `Folders/FolderName.cs` (Task 1): `static class FolderName { const int MaxLength = 200; const string Fallback = "Folder"; static string? Clean(string typed); static string FromDisk(string name); static string Key(string name); }`. `Clean` = `DisplayText.SanitizeName`, trimmed; null when empty, longer than `MaxLength` UTF-16 units, or with a `/`. `FromDisk` never fails: `/` becomes `_`, too long is cut (never inside a surrogate pair), empty becomes `Fallback`. `Key` = NFKC, trimmed, invariant lowercase.
- `Folders/FolderTree.cs` (Task 1): `sealed record FolderNode(long Id, long? Parent, string Name, string Key, int Position)`; immutable `sealed class FolderTree { static FolderTree Empty { get; } FolderTree(IEnumerable<FolderNode> nodes); int Count { get; } FolderNode? Get(long id); IReadOnlyList<FolderNode> Children(long? parent); FolderNode? Find(IReadOnlyList<string> path); IReadOnlyList<long> WithDescendants(long id); IReadOnlyList<string> PathOf(long id); bool IsInside(long id, long ancestor); IReadOnlyList<FolderNode> Named(string name); }`. `Children` in `Position`, then `Id` order. `Find` compares keys, from the top. `IsInside(x, x)` is true.
- `Folders/FolderTarget.cs` (Task 1): `sealed record FolderTarget(long? ParentFolderId, IReadOnlyList<string> Path)`, compared by content; an empty `Path` with a parent means the parent itself; both missing is not a target.
- `Search/SearchAst.cs` (Task 5): `sealed record FolderPredicate(IReadOnlyList<string>? Path) : Predicate` (names as typed, compared by their keys; null = `folder:none`); `sealed record FolderIdPredicate(long Folder, bool WithSubfolders) : Predicate` (never from the parser); `ParseResult` gains `IReadOnlyList<FolderTerm> Folders` with `sealed record FolderTerm(int Chip, int Start, int Length, IReadOnlyList<string> Path)` (span without the minus, `folder:` included).
- `Search/SearchRequest` (Task 6): `SearchRequest(SearchNode? Query, LibraryView View, SortOrder Sort, FolderScope? Folder = null)` with `sealed record FolderScope(long Folder, bool WithSubfolders)`; `SortKey.FolderOrder` (last value; only with a scope that has no subfolders, always ascending).
- `Search/SearchText.cs` (Task 5; moved from the App): `static class SearchText { static string QuoteTag(TagRef tag); static string QuoteFolder(IReadOnlyList<string> path); }` (`QuoteFolder` returns the whole term, `folder:Fate/Saber` or `folder:"My pictures/2024"`).
- `Search/QueryRewriter.cs` (Task 7): `static class QueryRewriter { static string Tags(string text, SearchVocabulary before, IReadOnlyDictionary<TagRef, TagRef> renamed, Func<string, bool> nameStillUsed); static string Folder(string text, SearchVocabulary vocabulary, IReadOnlyList<string> from, IReadOnlyList<string> to); }`. Returns the same string instance when nothing changes.
- `Export/NamePattern.cs` (Task 10): `sealed class NamePattern { static NamePattern Parse(string text, IReadOnlySet<string> groups); NamePatternError? Error { get; } bool UsesTags { get; } IReadOnlyList<string> Fill(ExportValues values); }`, `sealed record NamePatternError(NamePatternProblem Problem, int Start, int Length, string Text)`, `enum NamePatternProblem { Empty, UnknownToken, UnclosedToken, UnclosedBracket, StrayBracket, NestedBracket, TooLong }`, `sealed record ExportValues(string Name, IReadOnlyDictionary<string, IReadOnlyList<string>> Tags, FileRating? Rating, string Number, string Date, string Sha256, string? Md5)`. `Fill` returns the raw parts, split at the pattern's own `/`.
- `Export/ExportNames.cs` (Task 10): `static class ExportNames { const int MaxPart = 120; const int MaxPath = 240; static string Part(string raw); static string? Join(string target, IReadOnlyList<string> folders, IReadOnlyList<string> parts, string ext); static string Numbered(string relPath, int n); }` (`Join` returns the path below the target with `/`, null when it cannot fit).

**Data (`src/Curio.Data`)**
- `Migrations/Library/0005_folders.sql` (Task 2); `tests/Curio.Data.Tests/FolderSeed.cs` (Task 2): `static long Folder(SqliteDatabase db, string name, long? parent = null)`, `static long Smart(SqliteDatabase db, string name, string query)`, `static void Put(SqliteDatabase db, long folder, params long[] files)`.
- `Tags/TagIndex` (Task 3): `SetKey.Folder(long Id)`, `SetSource.Folders`, `FolderTree Folders { get; set; }`, `void FoldersChanged(IReadOnlyCollection<long> folders)` (drops their sets and the sets of `SetSource.Folders`).
- `Folders/FolderRows.cs` (Task 3; internal static, runs inside the caller's transaction): `FolderTree Load(c, tx)`, `long Ensure(c, tx, FolderTarget target, long now, out bool created)`, `void Append(c, tx, long folder, long file, long now)`.
- `Folders/FolderService.cs` (Tasks 3, 4, 8): `static Task<FolderService> OpenAsync(SqliteDatabase db, TagIndex index, IClock clock)`; `FolderTree Tree`; `IReadOnlyList<SmartFolder> Smart`; `event Action<FoldersChanged>? Changed` (worker thread, after the index was told) with `sealed record FoldersChanged(bool Tree, bool Smart, IReadOnlyCollection<long> Files)` (`Files` = folders whose files changed).
  - Tree (Task 3): `CreateAsync(long? parent, string name, ct)`, `RenameAsync(long folder, string name, ct)`, `MoveAsync(long folder, long? parent, int index, ct)`, `DeleteAsync(long folder, ct)`; all return `sealed record FolderChange(FolderRefusal? Refusal, long? Folder, IUndoStep? Undo)` with `enum FolderRefusal { NameInvalid, NameTaken, IntoItself, Gone }`.
  - Files (Task 3): `AddFilesAsync(long folder, IReadOnlyList<long> files, IProgress<int>? progress, ct)`, `RemoveFilesAsync(long folder, IReadOnlyList<long> files, progress, ct)`; both return M2a's `EditResult`.
  - Own order (Task 4): `MoveFilesAsync(long folder, IReadOnlyList<long> files, long? before, ct)` → `EditResult`.
  - Smart (Task 8): `SaveSmartAsync(string name, SmartSearch search, ct)`, `UpdateSmartAsync(long id, SmartSearch search, ct)`, `RenameSmartAsync(long id, string name, ct)`, `MoveSmartAsync(long id, int index, ct)`, `DeleteSmartAsync(long id, ct)` → `FolderChange`; `sealed record SmartSearch(string Text, LibraryView View, SortOrder Sort)`, `sealed record SmartFolder(long Id, string Name, SmartSearch Search, int Position)`.
  - From outside (Tasks 8, 9): `void Committed(bool tree, bool smart, IReadOnlyCollection<long> files)`: another writer committed such a change; tells the index, reads the snapshots again and raises `Changed`. Returns at once.
- `Core/Undo/UndoKinds` (Task 3): `folder_created, folder_renamed, folder_moved, folder_deleted, folder_files_added, folder_files_removed, folder_order, smart_saved, smart_updated, smart_renamed, smart_moved, smart_deleted`. `UndoResult` gains `bool Kept = false` (a new folder that holds files by now stays).
- `Import` (Task 9): `ImportJobPayload(…, FolderTarget? Folder = null)`, `ImportRequest` the same; `ReviewItem.FolderTargets` (`IReadOnlyList<FolderTarget>`); `ImportServices.FoldersCommitted` (`Action<bool, IReadOnlyCollection<long>>?`, called after commits).
- `Export` (Tasks 11, 12): `sealed record ExportRequest(string Target, IReadOnlyList<long>? Files, long? Folder, bool Subfolders, string Pattern, bool TextFiles)` (either `Files` or `Folder`); `sealed class ExportPlanner(SqliteDatabase db, TagService tags, FolderService folders, TimeZoneInfo zone)` with `Task<ExportPreview> PreviewAsync(ExportRequest request, int names, ct)`, `Task PlanAsync(long jobId, ExportRequest request, ct)`; `sealed record ExportPreview(int Files, long Bytes, IReadOnlyList<string> Names)`; `static class ExportTarget { static ExportTargetProblem? Check(string target, LibraryLayout layout); }` with `enum ExportTargetProblem { Missing, NotAFolder, InsideLibrary, TooLong }`; `sealed class ExportJob { const string JobType = "export"; … }`; `static class ExportReports { Task<ExportReport> ReadAsync(SqliteDatabase db, long jobId, ct); }`, `sealed record ExportReport(int Files, int Exported, int AlreadyThere, int Renamed, int Missing, int Damaged, int InTrash, int Failed, int TextWritten, int TextLeftAlone, IReadOnlyList<ExportProblem> Problems)`.

**App (`src/Curio.App`)**
- `LibraryHost.Folders` (`FolderService`), `LibraryHost.Exports` (`ExportPlanner`), `LibraryHost.ExportAsync(ExportRequest)` (Tasks 6 and 12).
- `ViewModels/FolderTreeViewModel.cs` (Task 13), `FolderEdits.cs` (Task 13: runs folder changes with toasts and undo, as `TagEdits`/`TagActions` do), `FolderPickerViewModel.cs` (Task 14), `SmartFoldersViewModel.cs` (Task 15), `ExportViewModel.cs` (Task 17), `ExportBatchViewModel.cs` (Task 18).
- `SearchBarViewModel.Folder` (`FolderScopeViewModel?`, Task 13).
- `AppSettings`: `RecreateFolders = true`, `IncludeSubfolders = true`, `ExportPattern = "{name}"` (Tasks 13, 16, 17).

## File Structure

| File | Responsibility |
|---|---|
| `src/Curio.Core/Folders/{FolderName,FolderTree,FolderTarget}.cs` | folder names, an immutable tree, where an import puts a file |
| `src/Curio.Core/Search/{SearchText,QueryRewriter}.cs` | writing terms; renaming inside saved text |
| `src/Curio.Core/Export/{NamePattern,ExportNames}.cs` | the pattern; safe Windows names |
| `src/Curio.Core/Files/RealPaths.cs` | the real path of a folder, every link on the way resolved (moved from the App's `FolderWalker`) |
| `src/Curio.Data/Migrations/Library/0005_folders.sql` | schema |
| `src/Curio.Data/Folders/{FolderService,FolderService.Files,FolderService.Smart,FolderRows,FolderDelta,SmartRewrite}.cs` | the writer of folders, its undo steps, rewriting inside other transactions |
| `src/Curio.Data/Export/{ExportRequest,ExportPlanner,ExportTarget,ExportJob,ExportReports,TagTextFile}.cs` | planning names, copying, results |
| `src/Curio.App/ViewModels/{FolderTree,FolderPicker,SmartFolders,Export,ExportBatch}ViewModel.cs`, `FolderEdits.cs` | screens |
| `src/Curio.App/Views/{FolderTree,SmartFolders}.axaml`, `{FolderPicker,Export}Dialog.axaml` | layouts |
| `docs/windows-smoke/M2b.md`, `docs/benchmarks/m2-tags.md` | the user's checklist, results |

## Task list

| # | Task | Kind | Bead | Depends on |
|---|---|---|---|---|
| 1 | Folder names, tree and target | easy (pure, checked against a model) | ts-uee.30 | — |
| 2 | Migration 0005 and test seeding | risky (user data) | ts-uee.31 | — |
| 3 | `FolderService`: tree, files in folders, undo, index | risky (concurrency, user data) | ts-uee.32 | 1, 2 |
| 4 | Own order | risky (user data) | ts-uee.33 | 3 |
| 5 | `folder:` in the parser, `SearchText` in Core | easy | ts-uee.34 | 1 |
| 6 | Search in folders: sets, scope, "My order", host wiring | risky (concurrency) | ts-uee.35 | 3, 5 |
| 7 | `QueryRewriter` | easy (pure, round trips) | ts-uee.36 | 5 |
| 8 | Smart folders, and renames that reach them | risky (user data) | ts-uee.37 | 3, 7 |
| | **Checkpoint A: Opus Low batch review of Tasks 1–8, push** | | | |
| 9 | Folder import: pipeline and Import review | risky (concurrency, user data) | ts-uee.38 | 3 |
| 10 | `NamePattern` and safe names | risky (security) | ts-uee.39 | — |
| 11 | `ExportPlanner` | easy | ts-uee.40 | 3, 10 |
| 12 | Export job | risky (writes outside the library, security) | ts-uee.41 | 11 |
| | **Checkpoint B: Opus Low batch review of Tasks 9–12, push** | | | |
| 13 | Folder tree and folder scope | easy | ts-uee.42 | 6 |
| 14 | Files into folders: `F`, Shift+Del, dragging, own order | easy | ts-uee.43 | 4, 13 |
| 15 | Smart folders in the sidebar | easy | ts-uee.44 | 8, 13 |
| 16 | Folder choices in the import dialog | easy | ts-uee.45 | 9, 13 |
| 17 | Export dialog | easy | ts-uee.46 | 12, 13 |
| 18 | Exports in the Jobs panel | easy | ts-uee.47 | 12 |
| | **Checkpoint C: Opus Low batch review of Tasks 13–18, push** | | | |
| 19 | Benchmarks | easy | ts-uee.48 | 6, 9 |
| 20 | Windows checklist M2b, README, docs | easy | ts-uee.49 | all |
| | **Final whole-milestone review: Opus High, at most two rounds** | | | |

---

### Task 1: Folder names, tree and target (`ts-uee.30`)

**Files:**
- Create: `src/Curio.Core/Folders/{FolderName,FolderTree,FolderTarget}.cs`
- Test: `tests/Curio.Core.Tests/{FolderNameTests,FolderTreeTests}.cs`

**Interfaces:** Consumes `DisplayText.SanitizeName`. Produces the Core `Folders/` names in Shared interfaces.

**Acceptance Criteria:**
- `Clean`, `FromDisk` and `Key` behave as in Shared interfaces. `Key` is the same for `Fate`, `FATE` and `Ｆａｔｅ`. `Key(FromDisk(x))` never contains `/` as typed text but may after NFKC (`／`); path comparison goes part by part, so that never splits a name.
- `FolderTree` answers as a naive model does, for 2,000 random trees. It builds from nodes in any order; a node whose parent is missing, or that sits in a loop, is left out and never hangs (a damaged database must still open).
- A tree 5,000 levels deep works without a stack overflow.
- `FolderTarget` is equal by content, and `record` hashing agrees.

**As built:** `Clean`, `FromDisk` and `Key` replace lone surrogates and noncharacters; a name with nothing visible is no name (`FromDisk` gives "Folder"), and `Key` ignores zero-width characters outside emoji. `FolderTarget` with no parent and an empty path throws.

**Design:** children lists and a key lookup `(parent, key) → id` are built once in the constructor; `WithDescendants` walks with an explicit stack and returns the folder first.

- [ ] **Step 1: Write the failing tests**: `Clean_refuses` (theory: empty, spaces, `a/b`, 201 characters), `FromDisk_never_fails` (theory, incl. a surrogate pair at the cut and bidi characters only → `Folder`), `Key_ignores_case_and_width`, `Tree_matches_a_naive_model` (fixed seed), `Orphans_and_loops_are_left_out`, `Deep_trees_work`, `Find_compares_part_by_part`, `Targets_compare_by_content`.
- [ ] **Step 2: Run** `dotnet test tests/Curio.Core.Tests --filter "FullyQualifiedName~Folder"` → FAIL.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run** the same → PASS.
- [ ] **Step 5: Commit** `feat(ts-uee.30): folder names, tree and import target`.

---

### Task 2: Migration 0005 and test seeding (`ts-uee.31`)

**Files:**
- Create: `src/Curio.Data/Migrations/Library/0005_folders.sql`, `tests/Curio.Data.Tests/FolderSeed.cs`, `tests/Curio.Data.Tests/FolderSchemaTests.cs`
- Modify: the migration tests that name the newest version

**Acceptance Criteria:**
- The tables, checks and indexes of spec §4 (M2b) exist exactly, plus `export_items.text_file TEXT` and `export_items.detail TEXT`.
- A library of every earlier version (1–4), filled with rows, opens at version 5 with its rows unchanged and a backup taken before.
- Two smart folders, or two folders with one parent, cannot have the same key; a smart folder and a folder can. A smart folder without a query, and a folder with one, are refused.
- Deleting a folder row deletes its subtree and memberships and no file. Deleting a file row deletes its memberships. Deleting a job deletes its export rows.
- Rows of `import_review` from before have `folder_target` NULL.

**As built:** as planned. The upgrade theory stayed in `TagSchemaTests`, as `Upgrades_from_every_earlier_version`.

**Design:** copy the SQL of the spec's §4 M2b block. `export_items`: `job_id INTEGER NOT NULL REFERENCES jobs(id) ON DELETE CASCADE, seq INTEGER NOT NULL, file_id INTEGER NOT NULL, rel_path TEXT NOT NULL, done TEXT, text_file TEXT, detail TEXT, PRIMARY KEY (job_id, seq)`, `STRICT, WITHOUT ROWID`. Check that foreign keys are on in the tests' connections as in the App's.

- [ ] **Step 1: Write the failing tests**: `Upgrades_from_every_earlier_version` (extend the existing theory), `Sibling_names_are_unique_per_kind_and_parent`, `Kind_and_query_belong_together`, `Deleting_a_folder_takes_its_subtree_and_no_file`, `Deleting_a_file_or_job_takes_its_rows`.
- [ ] **Step 2: Run** `dotnet test tests/Curio.Data.Tests --filter "FullyQualifiedName~FolderSchema|FullyQualifiedName~Migrat"` → FAIL.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run** the same → PASS.
- [ ] **Step 5: Commit** `feat(ts-uee.31): schema for folders, smart folders and export`.

---

### Task 3: `FolderService`: tree, files in folders, undo, index (`ts-uee.32`)

**Files:**
- Create: `src/Curio.Data/Folders/{FolderService,FolderService.Files,FolderRows,FolderDelta}.cs`
- Modify: `src/Curio.Data/Tags/TagIndex.cs`, `src/Curio.Core/Undo/IUndoStep.cs`
- Test: `tests/Curio.Data.Tests/{FolderServiceTests,FolderUndoTests,TagIndexTests}.cs`

**Interfaces:** Consumes Tasks 1, 2, `EditResult`, `IUndoStep`. Produces everything of `FolderService` in Shared interfaces except own order and smart folders, `FolderRows`, `SetKey.Folder`, `TagIndex.Folders`/`FoldersChanged`, the undo kinds.

**Acceptance Criteria:**
- Create, rename, move and delete work as spec §7.1 says and refuse with the right `FolderRefusal`. Renaming `fate` to `Fate` works. Moving a folder into itself or below itself is `IntoItself`; to a parent that has a folder of that name, `NameTaken`. `index` is the place among the new siblings; positions of siblings stay dense and in order.
- Adding files skips those already in the folder and those that no longer exist; new ones go to the end in the given order. Trashed files can be added and keep their membership. Removing touches only this folder. Both run in transactions of at most 5,000 rows, report progress, can be cancelled between them, and give one undo step for what was done.
- Undo puts back the exact rows: a deleted tree comes back with its ids, positions, times and memberships. Files purged meanwhile are counted in `Gone`.
- Undo never leaves a step that can never be undone: undoing "created" removes the folder when it is empty, and otherwise keeps it and returns `Kept`; a folder that is gone counts as `Gone`; a parent that is gone puts the folder at the top; a sibling name taken meanwhile gives `NameTaken` and changes nothing.
- After every commit: first the index is told, then `Tree` is the new tree, then `Changed` is raised. A search that starts after `Changed` sees the change. A snapshot read later is never replaced by one read earlier.
- `TagIndex` caches folder sets under the same cap and drops only the sets of changed folders; the consistency tests of M2a (load overtaken by a change, last try on the writer) hold for folder sets too.
- Two services' edits (`TagService`, `FolderService`) running at the same time do not wait for each other beyond the writer queue, and closing waits for a running undo and cancels the rest, as `TagService.DisposeAsync` does.

**As built:** undo lives in `FolderService.Undo.cs`. `Committed` reads on the writer, so a late reload cannot replace a newer tree; a failed read is made up for by the next one. `FoldersChanged` also has `Elsewhere` for changes made by another writer. `FolderRows.Ensure` returns 0 for a target that is only a deleted parent.

**Design:**
- Follow `TagService`: own `_gate`, `_closing`, `UntilClosed`, worker threads, `Raise` with guarded listeners. Share code where it is the same (for example the guarded raise), without changing `TagService`'s behaviour.
- `TagIndex`: replace `_tagChanged` by a dictionary over `SetKey` (tags and folders), `_sourceChanged` by the length of the enum. `SetKey.Folder` loads `SELECT file_id FROM folder_files WHERE folder_id = $v ORDER BY file_id`.
- `FolderRows.Ensure` creates the missing part of the path below the parent, or at the top when the parent is gone or null, reusing siblings by key; `created` says whether a folder was made. `Append` inserts with `position = max + 1024` and does nothing for an existing membership.
- `FolderDelta` holds the old and new rows of changed folders, created and deleted folder rows, and membership rows (`folder, file, position, added_at`), 40 bytes each in `Bytes`. A structure step is one transaction; a files step is undone in chunks, repeatably. Undo of rename and move applies the old value only where the row still has the step's new value; otherwise that folder is left as it is.
- `Committed` queues one reload; several calls while it runs cause one more, not one each. It reads the snapshot on a worker and publishes under a lock with a rising number.

- [ ] **Step 1: Write the failing tests**, one or more per criterion: `Create_rename_move_delete`, `Refusals` (theory), `Moving_keeps_siblings_in_order`, `Adding_appends_in_order_and_skips_known_files`, `Large_edits_run_in_chunks_and_can_be_cancelled`, `Deleted_tree_comes_back_exactly`, `Undo_of_new_folder_keeps_it_when_files_came_in`, `Undo_when_the_name_is_taken_changes_nothing`, `Undo_when_the_parent_is_gone_goes_to_the_top`, `Index_then_tree_then_event`, `Folder_sets_are_dropped_one_by_one`, `Late_snapshot_never_wins`, `Closing_finishes_an_undo_and_cancels_edits`, `Random_edits_and_undos_match_a_model` (fixed seed, 300 runs).
- [ ] **Step 2: Run** `dotnet test tests/Curio.Data.Tests --filter "FullyQualifiedName~Folder|FullyQualifiedName~TagIndex"` → FAIL.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run** the same → PASS.
- [ ] **Step 5: Commit** `feat(ts-uee.32): FolderService with exact undo`.

---

### Task 4: Own order (`ts-uee.33`)

**Files:**
- Modify: `src/Curio.Data/Folders/{FolderService.Files,FolderRows,FolderDelta}.cs`
- Test: `tests/Curio.Data.Tests/FolderOrderTests.cs`

**Acceptance Criteria:**
- `MoveFilesAsync(folder, files, before)` puts the files, in their present order in the folder, right before `before` (null: at the end). Files not in the folder are ignored; a `before` that is itself moved means the next one that is not; a `before` that is gone means the end.
- The order of all other files never changes. When the gap is too small, the folder is renumbered in steps of 1024 in the same transaction.
- Undo puts each file back behind the file it followed before, or at the start, whatever was renumbered in between. When that file is gone, it goes behind the nearest earlier one that is still there.
- Moving files to where they are changes nothing and gives no undo step.

**As built:** a gap too small numbers the folder in its final order in one statement. A move's undo writes the old places back exactly when the folder's rows are still as it left them (a hash of them), else places by neighbours; a removal keeps neighbours and an order stamp for the same purpose. Undone out of order, the order can differ from before.

**Design:** read the folder's `(position, file_id)` in order; work out the free gap `(lo, hi)`; `n` files fit when `hi - lo > n`: spread them evenly; at the end use `last + 1024 * i`. Otherwise renumber in one statement with `row_number()`, then place. The step keeps, per moved file, up to 8 earlier neighbours (ids) that were not moved, and undo uses the first that is still there; undo runs through the same placement code.

- [ ] **Step 1: Write the failing tests**: `Moves_to_start_middle_and_end`, `Keeps_the_order_among_moved_files`, `Renumbers_when_the_gap_is_used_up` (move into the same gap 50 times), `Undo_restores_the_order_after_a_renumbering`, `Undo_when_the_neighbour_is_gone`, `Same_place_is_no_change`, `Random_moves_match_a_list` (fixed seed).
- [ ] **Step 2: Run** `--filter "FullyQualifiedName~FolderOrder"` → FAIL.
- [ ] **Step 3: Implement.** - [ ] **Step 4: Run** the same → PASS.
- [ ] **Step 5: Commit** `feat(ts-uee.33): own order of files in a folder`.

---

### Task 5: `folder:` in the parser, `SearchText` in Core (`ts-uee.34`)

**Files:**
- Modify: `src/Curio.Core/Search/{SearchAst,SearchParser,SearchErrors}.cs`, `src/Curio.App/ViewModels/SearchBarViewModel.cs` (error text only), users of `SearchText`
- Move: `src/Curio.App/ViewModels/SearchText.cs` → `src/Curio.Core/Search/SearchText.cs` (public)
- Test: `tests/Curio.Core.Tests/{SearchParserTests,SearchTextTests}.cs`

**Acceptance Criteria:**
- `folder:Fate/Saber`, `folder:"My pictures/2024"`, `-folder:fate`, `folder:none`, `folder:/none` parse as Shared interfaces and Claude's calls say. A leading `/` is dropped, a trailing one too; empty parts between slashes are an error (`folder:a//b`), as is `folder:` alone. Operators (`folder:<5`) are errors. Stars are ordinary characters.
- `FolderTerm.Path` keeps the names as typed; two predicates that differ only in case or width are equal.
- `url:` stays an unknown term.
- `QuoteFolder` output parses back to the same path for hostile names (spaces, quotes, backslashes, brackets, `|`, `*`, a top folder called `none`, leading `-`), alone and inside brackets.
- Until Task 6 the SQL compiler treats folder predicates as matching nothing, so every project builds.

**As built:** also `SearchErrors.BadFolder`; `folder:"none"` in quotes is `folder:none` too.

- [ ] **Step 1: Write the failing tests**: `Folder_terms` (theory), `Folder_errors` (theory), `Folder_spans`, `Folder_predicates_compare_by_key`, `QuoteFolder_reads_back` (theory plus 1,000 random names with fixed seed).
- [ ] **Step 2: Run** `dotnet test tests/Curio.Core.Tests --filter "FullyQualifiedName~Search"` → FAIL.
- [ ] **Step 3: Implement.** - [ ] **Step 4: Run** the same → PASS.
- [ ] **Step 5: Commit** `feat(ts-uee.34): folder: in searches`.

---

### Task 6: Search in folders: sets, scope, "My order", host wiring (`ts-uee.35`)

**Files:**
- Modify: `src/Curio.Core/Search/{ISearchEngine,SearchAst}.cs`, `src/Curio.Data/Search/{SetPlan,SqlCompiler,SearchEngine}.cs`, `src/Curio.App/Services/LibraryHost.cs`
- Test: `tests/Curio.Data.Tests/{SearchFolderTests,SearchStreamTests}.cs`, `tests/Curio.App.Tests/LibraryHostTests.cs`

**Acceptance Criteria:**
- `folder:path` finds the files of that folder and those below, `folder:none` those in no folder, an unknown path nothing (so `-folder:unknown` excludes nothing). They combine with every other term, compared with a naive model over random libraries and queries.
- A `FolderScope` narrows any query, also an empty one, with or without subfolders. A scope whose folder is gone finds nothing.
- `SortKey.FolderOrder` streams the folder in `(position, file_id)` order in chunks, with the view and the query applied, each file once and none missed. Without a scope, or with subfolders, it throws `ArgumentException`.
- A file imported without a folder appears in `folder:none` without the index being told (as for `rating:none`: the set holds the files that are in a folder).
- Files in the Trash follow the view.
- `LibraryHost.Folders` opens with the library, is disposed right after the tag service and before the session, and both publish to one `TagIndex`.

**As built:** "My order" ignores `Descending` and drops ids it already gave, so a reorder between chunks cannot list a file twice. The host wiring came with its own commit.

**Design:**
- `SetPlan.IsSetPredicate` covers both predicates. Paths are looked up in `TagIndex.Folders`, taken once per plan. Up to 200 folders are read as one set each; more as one `SetKey.Query(SetSource.Folders, "SELECT DISTINCT file_id FROM folder_files WHERE folder_id IN (SELECT value FROM json_each($v)) ORDER BY file_id", …)`. `none` is `(SELECT DISTINCT file_id FROM folder_files ORDER BY file_id, Not: true)`.
- The engine turns the scope into `AndNode([PredicateNode(FolderIdPredicate), query])` before planning.
- "My order" statement: `SELECT files.id, ff.position AS k FROM folder_files ff CROSS JOIN files ON files.id = ff.file_id WHERE ff.folder_id = $folder AND (…) ORDER BY ff.position, ff.file_id LIMIT $limit`, seeking with `(ff.position, ff.file_id) > ($k, $id)`. `CROSS JOIN` fixes the order so that `ix_folder_files_order` serves the sort (check with `EXPLAIN QUERY PLAN`: no temp b-tree). The scope's own set is then not needed.

- [ ] **Step 1: Write the failing tests**: `Folder_terms_match_a_model` (fixed seed), `Scope_narrows_every_query`, `Unknown_folder_matches_nothing`, `Many_folders_are_one_set`, `Folder_none_sees_new_imports`, `My_order_streams_in_order` (over 40,000 files, two chunks), `My_order_uses_its_index`, `My_order_needs_one_folder`, `Host_opens_and_closes_folders`.
- [ ] **Step 2: Run** `dotnet test tests/Curio.Data.Tests --filter "FullyQualifiedName~Search"` → FAIL.
- [ ] **Step 3: Implement.** - [ ] **Step 4: Run** the same and the host tests → PASS.
- [ ] **Step 5: Commit** `feat(ts-uee.35): search inside folders`.

---

### Task 7: `QueryRewriter` (`ts-uee.36`)

**Files:**
- Create: `src/Curio.Core/Search/QueryRewriter.cs`
- Test: `tests/Curio.Core.Tests/QueryRewriterTests.cs`

**Acceptance Criteria:**
- A term that names a renamed tag is replaced by the new name, quoted when needed; everything else in the text, spaces and errors included, stays character for character. Patterns (`artist:w*`) are never changed. The minus before a term stays.
- A term with a group matches that tag only. A bare name matches the tag of that name in any group: when `nameStillUsed(name)` says that another tag still has it, the term becomes `(old|new)`, else `new`. When the old bare name stood for several renamed tags, all new names are listed once.
- Several terms in one text, nested brackets and terms inside quotes work; the replacement is done from the end of the text to its start.
- Folder terms: a path that is the old one or lies below it gets the new beginning; other paths, and `folder:none`, stay.
- For random texts and renames: parsing the new text with the new groups gives the old tree with exactly those predicates replaced.
- A result longer than `SearchParser.MaxChars`, or one that breaks the term limit, leaves the text as it was.

**As built:** `Tags` has an optional `nameShared`: a new name another tag has is written `group:name`. A grouped tag that moves to general becomes the bare name, which matches any group.

- [ ] **Step 1: Write the failing tests**: `Renames` (theory of at least 20 texts), `Bare_name_still_used_keeps_both`, `Patterns_and_other_text_stay`, `Folder_paths` (theory), `Random_texts_round_trip` (fixed seed, 2,000), `Too_long_stays`.
- [ ] **Step 2: Run** `--filter "FullyQualifiedName~QueryRewriter"` → FAIL.
- [ ] **Step 3: Implement.** - [ ] **Step 4: Run** → PASS.
- [ ] **Step 5: Commit** `feat(ts-uee.36): rewrite saved searches on renames`.

---

### Task 8: Smart folders, and renames that reach them (`ts-uee.37`)

**Files:**
- Create: `src/Curio.Data/Folders/{FolderService.Smart,SmartRewrite}.cs`
- Modify: `src/Curio.Data/Folders/{FolderService,FolderDelta}.cs`, `src/Curio.Data/Tags/{TagService,TagService.Structure,TagService.Undo,TagDelta,TagRows,TagPageQueries}.cs`, `src/Curio.App/Services/LibraryHost.cs`
- Test: `tests/Curio.Data.Tests/{SmartFolderTests,SmartRewriteTests}.cs`

**Acceptance Criteria:**
- Save, update, rename, reorder and delete work with refusals as for folders and one undo step each. The text is stored as typed, the view and sort as fixed words; a word this version does not know reads as "All files" / "Imported, newest first". "My order" is stored as imported.
- Every tag change that changes a tag's name or group rewrites the smart folders that name it, in the same transaction: rename, merge without keeping the synonym, adding a group that takes tags, deleting a group. When "Keep the old name as a synonym" is ticked, nothing is rewritten. Renaming or moving a folder does the same for `folder:` terms.
- Undoing such a change restores the old text of exactly those smart folders whose text is still what the change wrote; one edited meanwhile stays.
- A failed or refused change leaves every smart folder as it was.
- "Clear unused" and its list leave out tags that a smart folder names, by name in any group or with its group; a tag only matched by a pattern is not protected. The list and the deletion agree when a smart folder is saved in between.
- After a tag change that rewrote texts, `FolderService.Smart` shows the new texts and `Changed` is raised with `Smart`.

**As built:** a save's undo keeps a smart folder changed since (`Kept`); a folder undo writes the present path when the folder did not return to the old one; a move within one parent rewrites nothing. A general tag that moves into a new group of its prefix is not rewritten.

**Design:**
- `SmartRewrite.Tags(c, tx, before, renamed)` reads all smart rows, runs the rewriter, updates changed rows and returns `(folder, old, new)` rows for the step (`TagDelta.QueriesChanged`; count them in `Bytes` and `IsEmpty`). `nameStillUsed` is one query on `tags` inside the transaction, after the rename.
- `TagService` gets `Action<bool>? SmartFoldersRewritten`, wired by the host to `FolderService.Committed(tree: false, smart: true, [])`, called after the commit and also after an undo.
- `TagRows.Unused` takes `$kept` (JSON of tag ids). The ids are worked out inside the same transaction as the delete, from the parsed smart texts.

- [ ] **Step 1: Write the failing tests**: `Save_update_rename_move_delete_and_undo`, `Unknown_words_read_as_defaults`, `Rename_rewrites_in_the_same_transaction` (a fault after the rewrite rolls both back), `Every_kind_of_change_rewrites` (theory over the five changes plus folder rename and move), `Keeping_the_synonym_rewrites_nothing`, `Undo_restores_only_untouched_texts`, `Unused_spares_tags_of_smart_folders`, `Snapshot_and_event_after_a_tag_rename`.
- [ ] **Step 2: Run** `dotnet test tests/Curio.Data.Tests --filter "FullyQualifiedName~Smart|FullyQualifiedName~TagService|FullyQualifiedName~TagPage"` → new tests FAIL.
- [ ] **Step 3: Implement.** - [ ] **Step 4: Run** → PASS, all M2a tag tests included.
- [ ] **Step 5: Commit** `feat(ts-uee.37): smart folders that follow renames`.

---

### Task 9: Folder import: pipeline and Import review (`ts-uee.38`)

**Files:**
- Modify: `src/Curio.Core/Jobs/JobJson.cs` (and `ImportJobPayload`), `src/Curio.Core/Import/*` (`ImportRequest`), `src/Curio.Data/Import/{ImportPipeline,ImportReviewRepository,ImportReviewActions,ImportServices}.cs`, `src/Curio.App/Services/LibraryHost.cs`
- Test: `tests/Curio.Data.Tests/FolderImportTests.cs`, `ImportReviewActionsTests.cs`

**Acceptance Criteria:**
- A payload without a folder (written by M1b or M2a) works as before. One with a folder puts the file there in the commit that settles it: `Imported`; `AlreadyInLibrary`; same pixels as a stored file (the stored one); an original that a better copy replaced (the replacement, when it is not in the Trash).
- Missing folders are made in that same commit; when it is rolled back, neither folder nor membership stays, and the other items of the batch are unaffected. Skipped and failed files leave no folder.
- A held file (all three kinds) keeps the target in `import_review.folder_target` as a JSON list. The same bytes imported again to another place while held add that place, each place once.
- Import anyway and Restore now apply every place, also when the file turned out to be stored already. Skip and Discard drop them.
- When the parent folder was deleted meanwhile, the path is made at the top level; a target that is only a deleted parent puts the file in no folder.
- The index, the tree and `FoldersChanged` follow after the commit, never before, and at most a few times per second during a long import.
- Files taken in again by the start-up check have no folder.

**As built:** `Import/FolderNews.cs` tells the index; the host calls `Folders.Committed` once after opening, as jobs resume before. `RecycleOriginal` now checks again that a held file is still held or stored (`hold_gone`), fixing an older race.

**Design:**
- One helper, `PlaceIn(c, tx, IEnumerable<FolderTarget>, long file, now)` → `FolderRows.Ensure` + `Append`, called at every settling place in `ImportPipeline` and `ImportReviewActions`. Commits that are skipped today because nothing changes (known original already recorded, replaced original) run when the request has a target.
- What was placed is returned from the commit closure and collected by a small `FolderNews` type that calls `ImportServices.FoldersCommitted` at once and then at most every 250 ms, with the last call never lost (also on closing).
- JSON through `JobJson` (source generated). Unreadable `folder_target` text counts as none and is traced.

- [ ] **Step 1: Write the failing tests**: `Old_payloads_still_import`, `Every_outcome_places_the_file` (theory over the outcomes above), `Skipped_and_failed_files_leave_no_folder`, `A_failed_item_takes_its_folder_with_it`, `Held_files_remember_every_place`, `Anyway_and_restore_apply_the_places`, `Skip_and_discard_drop_them`, `Deleted_parent_goes_to_the_top`, `News_comes_after_the_commit_and_is_coalesced`, `Ten_thousand_files_reuse_the_same_folders`.
- [ ] **Step 2: Run** `dotnet test tests/Curio.Data.Tests --filter "FullyQualifiedName~Import"` → new tests FAIL.
- [ ] **Step 3: Implement.** - [ ] **Step 4: Run** → PASS.
- [ ] **Step 5: Commit** `feat(ts-uee.38): imports rebuild folders`.

---

### Task 10: `NamePattern` and safe names (`ts-uee.39`)

**Files:**
- Create: `src/Curio.Core/Export/{NamePattern,ExportNames}.cs`
- Test: `tests/Curio.Core.Tests/{NamePatternTests,ExportNamesTests}.cs`

**Acceptance Criteria:**
- Tokens, `[…]`, `/` and the doubled brackets work as spec §8.1 says. Token names ignore case. `{tags}` or any other unknown name is `UnknownToken` with its place. Brackets do not nest. A pattern longer than 500 characters is `TooLong`; one of only spaces is `Empty`.
- Several values of a group are sorted by name, joined with ", ", at most three, then ` +2`. An empty token outside brackets gives nothing.
- A token's value never makes a folder: `/` and `\` in it become `_`. Only a `/` typed in the pattern does.
- `Part` follows the Windows rules on every OS (spec §8.2): invalid and control characters → `_`, trailing dots and spaces cut, reserved names (`CON`, `con.tar`, `COM¹` …) get a leading `_`, empty → `_`. Bidi and invisible characters are removed. For any input the result passes `WindowsPathRules.IsValidFileName`, and is never `.` or `..`.
- `Join` keeps every part at most 120 characters with the extension counted in the last, and the whole path at most 240, by shortening the file name, down to 8 characters; when that is not enough it returns null. Cuts never split a surrogate pair and never leave a trailing dot or space. The extension is the stored one, unchanged.
- `Numbered("a/b.jpg", 2)` is `a/b (2).jpg` and keeps the limits; it works for names with dots and without extension.

**As built:** only `Numbered(target, relPath, n)`. A part also loses a shell class id ending, and a part with nothing visible becomes `_`.

**Design:** `Fill` fills each `/`-separated part on its own. All limits count UTF-16 units. Property tests run 20,000 random strings built from hostile pieces (`..`, `\`, `:`, `CON`, `\u202E`, emoji, 300 `a`, dots, spaces).

- [ ] **Step 1: Write the failing tests**: `Tokens_and_brackets` (theory), `Errors_point_at_the_place` (theory), `Values_never_make_folders`, `More_than_three_values`, `Parts_are_valid_on_windows` (random), `Reserved_names`, `Long_names_and_paths` (theory at 119–121 and 239–241), `Numbered_names`.
- [ ] **Step 2: Run** `dotnet test tests/Curio.Core.Tests --filter "FullyQualifiedName~NamePattern|FullyQualifiedName~ExportNames"` → FAIL.
- [ ] **Step 3: Implement.** - [ ] **Step 4: Run** → PASS.
- [ ] **Step 5: Commit** `feat(ts-uee.39): export name patterns`.

---

### Task 11: `ExportPlanner` (`ts-uee.40`)

**Files:**
- Create: `src/Curio.Data/Export/{ExportRequest,ExportPlanner,TagTextFile}.cs`
- Modify: `JobJson` (the request as payload)
- Test: `tests/Curio.Data.Tests/ExportPlannerTests.cs`

**Acceptance Criteria:**
- The names, order, numbering and folders are those of spec §8.1, §8.4 and Claude's calls. Files in the Trash and files that no longer exist are left out. Empty subfolders are not made.
- Two files with the same planned name in one folder, compared without case, get ` (2)`, ` (3)` in order. With text files on, names that share a text file are numbered too, and a file whose own stored name ends in `.txt` never meets another one's text file.
- `PreviewAsync` gives the same first names as the plan for the whole request, without reading the tags of all files, the number of files and the sum of their sizes.
- `PlanAsync` writes all rows in one transaction and does nothing when the job has rows already. A request with an invalid pattern throws.
- Shown tags count (synonyms resolved, parents included), under their preferred names.
- `TagTextFile.Lines` gives the text of spec §8.4, `\n` line ends, no BOM; an unrated file without tags gives an empty text and no file is written for it.
- Planning 100,000 files keeps memory in proportion to the names (tags are read in chunks) and takes under 10 s in the tests' machine.

**As built:** a file whose path cannot fit is planned as failed (`path_too_long`); files trashed or purged since Export are listed; a deleted folder fails the job. The payload type is in Core.

**Design:** read files in chunks of 1,000 (`files`, first arrival name = lowest id in the names table, md5 from the stored column, given tags joined with groups), resolve with `TagGraph.Shown`. Collisions through one `HashSet<string>` with `StringComparer.OrdinalIgnoreCase` over the NFC form of the path. Preview numbering: the total count is needed for the width; collisions among the first five are resolved, later ones cannot change them.

- [ ] **Step 1: Write the failing tests**: `Selection_in_the_given_order`, `Folder_with_and_without_subfolders`, `A_file_in_two_subfolders_goes_to_both`, `Same_names_are_numbered`, `Text_files_never_share_a_name`, `Preview_equals_plan` (random, fixed seed), `Plan_is_made_once`, `Trash_and_missing_files_are_left_out`, `Tags_as_shown`, `Text_of_tags`.
- [ ] **Step 2: Run** `--filter "FullyQualifiedName~ExportPlanner"` → FAIL. - [ ] **Step 3: Implement.** - [ ] **Step 4: Run** → PASS.
- [ ] **Step 5: Commit** `feat(ts-uee.40): plan the names of an export`.

---

### Task 12: Export job (`ts-uee.41`)

**Files:**
- Create: `src/Curio.Data/Export/{ExportJob,ExportTarget,ExportReports}.cs`, `src/Curio.Core/Files/RealPaths.cs` (moved from `FolderWalker.Real`)
- Modify: `src/Curio.Core/Import/IImportIo.cs` and `src/Curio.Media/Files/MarkOfTheWeb.cs` (`WriteZone`), `src/Curio.Data/Library/MoveFilesRoot.cs`, `src/Curio.App/Services/{LibraryHost,FolderWalker}.cs`, `HostNoticeText.cs`, `CrashPoints`
- Test: `tests/Curio.Data.Tests/{ExportJobTests,ExportTargetTests}.cs`, `tests/Curio.Media.Tests/MarkOfTheWebTests.cs`, `tests/Curio.App.Tests/LibraryHostTests.cs`

**Acceptance Criteria:**
- Every planned file ends with one outcome in `export_items.done`: `exported`, `already_there`, `renamed` (detail = the name used), `missing`, `damaged`, `in_trash`, `gone` (purged), `failed` (detail = a reason key). The rest continue after any of them.
- The copy goes to a temporary name in the file's own folder, is flushed to disk, has the stored SHA-256, carries the zone of `files.motw_zone` when it has one and the stored file's modified time, and is then renamed without overwriting. A taken name follows spec §8.3.
- **Nothing outside the real target is ever written, nothing is overwritten, nothing is deleted that this job did not create.** Before each file the real path of its folder is checked: inside the real target, and not inside the library folder or the files folder (also when the target contains them). Folders are made one level at a time with that check at each level. A link to outside gives `failed` with `outside_target`.
- `ExportTarget.Check` refuses a target that is missing, not a folder, inside the library folder, the files folder or the backup folder (by real paths, ignoring case), or too long to hold names.
- A crash at every point (after the plan, after the copy, after the rename, after the text file) followed by a restart ends with every file once, no temporary file left, and the same names.
- A full disk pauses the export type with `disk_full`, a missing target with `export_target_missing`, a missing files folder with the reason imports use; the job stays queued and its temporary file is removed. Imports are not paused by an export's target. Banners say what to do and have "Try again".
- Cancel stops within one buffer, keeps finished copies and removes the temporary file, also when the job was waiting (paused or not yet restarted).
- The text file follows spec §8.4: written after its picture by the same way (temporary name, no overwriting); the same text counts as written; another text is left alone and counted.
- Exports run one at a time beside imports. A files-folder move holds them and lets them go on afterwards; while a move is under way none starts.
- On Windows the zone stream is written as `[ZoneTransfer]` with `ZoneId`; on other systems `WriteZone` does nothing. A target drive that cannot hold the stream (exFAT) keeps the copy and counts it as exported.
- `ExportReports.ReadAsync` gives the counts and the first 100 problems; it is quick for 100,000 rows.

**As built:** `ExportTarget.Check` also takes `IFinalPaths` and refuses aliases into the library and folders with a library's marks. A full or missing target sets only that job aside (failed with a reserved error, `Continue` queues it again) instead of pausing the type; there is no banner, but a toast says so (also at the first look after opening) and opens the Jobs tab. A file too large for the target fails with `file_too_large`. With text files on, a numbered name also needs a free `.txt`. A files-folder move waits for a running export, before it holds imports, and its window says so.

**Design:**
- Per item, `ExportJob.OneAsync`:
  1. Read the file's row and status now. In the Trash, gone → outcome.
  2. `folder = SafeFolder(realTarget, rel)`: for each part: combine, `RealPaths.Real`, check inside, create if missing, check again.
  3. If the final name exists: compare size, then SHA-256; the same → `already_there` (then the text file); else the next number from `ExportNames.Numbered`.
  4. Copy to `~curio-<token>-<seq>.part` with `CreateNew`, hashing while copying. `token` is 8 random hex digits kept in the payload, so a file of that name can only be this job's: a leftover is deleted first. Wrong hash → delete, `damaged`.
  5. Zone, modified time, check the folder's real path again, `MoveAtomic`; "exists" → step 3 with the next number, at most 1,000 times.
  6. Text file, then the outcome in one writer transaction (`done`, `detail`, `text_file`).
- On resume, `already_there` for a file this job had renamed just before the crash is right: the bytes are the same.
- Free space: `IFreeSpace.AvailableBytes(target)` before each file against its size plus the reserve imports use; `DiskFull.Is` on write errors.
- Cleaning after a cancel of a waiting job: `LibraryHost` listens to `JobScheduler.StateChanged` for cancelled exports and calls `ExportJob.SweepAsync(jobId)`, which deletes the one possible temporary file of the first row without an outcome, in its checked folder. The same at open for cancelled exports with rows left.
- `LibraryHost.ExportAsync(request)` checks the target, then enqueues one job in a batch of its own. Add the type to `FileJobTypes` and to the types `MoveFilesRoot` holds.

- [ ] **Step 1: Write the failing tests**: `Every_outcome` (theory), `Never_overwrites` (a file created between check and rename, through a file-store hook), `Links_out_of_the_target_are_refused` (symbolic link at each level, and one that appears between check and rename), `Library_inside_the_target_is_never_written`, `Target_checks` (theory), `Crash_at_every_point_then_restart` (theory over the crash points), `Disk_full_and_missing_target_pause_only_exports`, `Cancel_running_waiting_and_paused_leaves_no_temp`, `Text_files`, `Foreign_part_files_are_left_alone`, `Move_holds_exports`, `Zone_is_written_back` (Windows only; elsewhere through a fake `IMarkOfTheWeb`), `Report_counts`.
- [ ] **Step 2: Run** `dotnet test tests/Curio.Data.Tests --filter "FullyQualifiedName~Export"` → FAIL.
- [ ] **Step 3: Implement.** - [ ] **Step 4: Run** the same, the Media and host tests → PASS.
- [ ] **Step 5: Commit** `feat(ts-uee.41): export job`.

---

### Task 13: Folder tree and folder scope (`ts-uee.42`)

**Files:**
- Create: `src/Curio.App/ViewModels/{FolderTreeViewModel,FolderEdits,FolderScopeViewModel}.cs`, `src/Curio.App/Views/FolderTree.axaml(.cs)`
- Modify: `LibraryPageViewModel.cs`, `LibraryPage.axaml(.cs)`, `SearchBarViewModel.cs`, `SearchBar.axaml`, `GridViewModel.cs` (empty reason), `UndoReport.cs`, `AppSettings`, `ShellViewModel.cs` (closing), `Strings.resx`, `Tokens.axaml`
- Test: `tests/Curio.App.Tests/{FolderTreeTests,FolderScopeTests}.cs`

**Acceptance Criteria:**
- The sidebar shows "Folders" with a "New folder" button and the tree; the disabled "Folders" placeholder is gone. Folders open and close with the arrow and with Left/Right; Up/Down move; Enter opens. 10,000 folders scroll smoothly (one virtualized flat list with indentation).
- Opening a folder marks it, clears the mark of the list above, shows its files in the "All files" view and puts "in Fate" before the search box with a button that clears it. The search text stays. Choosing Library, Inbox, Trash or Tags closes the folder.
- "Include subfolders" is in the scope's menu and in the folder's menu, on by default, remembered. "My order" is in the sort list only while it is offered; opening a folder does not choose it; leaving falls back to the sort used before. With "My order" the direction picker is disabled.
- New, New subfolder, Rename (F2), Delete (Del) from the folder's menu and keys, only while the tree has the focus. Names are asked with the dialog M2a uses for tag names; refusals are shown in it. Deleting a folder that has subfolders or files asks first and says that no file is deleted; an empty one goes at once. Every change gives a toast with Undo and can be undone with Ctrl+Z.
- Dragging a folder onto another moves it there, between two moves it there in order, onto the heading to the top; a place inside itself shows "not allowed".
- When the open folder is deleted, the page goes back to the library; when it is renamed, the scope shows the new name. A folder that an import made appears without losing the selection, the scroll place or what is open.
- An unknown folder in the search box gives the warning chip "No folder `Fat`. Did you mean `Fate`?", fixed with one click: first a folder of that name anywhere, else the closest name.
- An empty folder says so and names the ways to add files.
- After closing the library nothing of the tree touches the UI.

**As built:** the name dialog is M2a's, through `ShowFolderNameAsync`. `IncludeSubfolders` is `set`, not `init`. Folder news of an import is read along with its progress.

**Design:** `FolderTreeViewModel` holds rows `(Id, Name, Depth, HasChildren, IsOpen)` rebuilt from `FolderService.Tree` on the UI thread by a diff, so unchanged rows stay the same objects. `FolderEdits` runs changes one after another and pushes steps to `UndoHistory`, like `TagActions`; the undo of large deletions follows `UndoHistory.Fits`, with the question M2a asks. The closest name uses the function of M2a's tag warning.

- [ ] **Step 1: Write the failing tests** (`[AvaloniaFact]`), one or more per criterion, and the snapshot `folder-tree` (three levels, one open, scope chip, both themes).
- [ ] **Step 2: Run** `dotnet test tests/Curio.App.Tests --filter "FullyQualifiedName~Folder"` → FAIL.
- [ ] **Step 3: Implement.** Read `artifacts/snapshots/folder-tree*.png`.
- [ ] **Step 4: Run** the same and `--filter "FullyQualifiedName~Search|FullyQualifiedName~LibraryPage"` → PASS.
- [ ] **Step 5: Commit** `feat(ts-uee.42): folder tree and search inside a folder`.

---

### Task 14: Files into folders: `F`, Shift+Del, dragging, own order (`ts-uee.43`)

**Files:**
- Create: `src/Curio.App/ViewModels/FolderPickerViewModel.cs`, `src/Curio.App/Views/FolderPickerDialog.axaml(.cs)`
- Modify: `ResultsGrid.axaml(.cs)`, `GridViewModel.cs`, `FolderTree.axaml.cs`, `FolderEdits.cs`, `IUiServices.cs`, `Strings.resx`
- Test: `tests/Curio.App.Tests/{FolderPickerTests,TileDragTests}.cs`

**Acceptance Criteria:**
- `F` in the grid, "Add to folder…" in the menu, opens the picker for the selection: a box and a list of paths, the last used first, filtered as typed by any part of the path; Enter adds, Escape leaves. When no folder has exactly that path, the last row is "Create `Fate/Saber`", which makes the missing folders and adds the files.
- Dragging a selected tile drags the whole selection; dragging one that is not selected drags that one. A label shows the number of files. Dropping on a folder adds them and says so in a toast with Undo; holding over a closed folder for 700 ms opens it. A click, a double click and range selection work as before; a drag starts after 4 pixels.
- With "My order", dropping between tiles moves them there; a line shows the place. The grid then shows the new order, keeps the selection and the scroll place. In every other sort the grid is no drop target for tiles.
- Files dragged from Explorer still import; tiles dropped on the window's import area do nothing.
- Shift+Del takes the selection out of the open folder at once, with a toast and Undo; files that are only in a subfolder stay and the toast says how many. Without an open folder it does nothing. Del still moves to the Trash.
- Tiles taken out of the open folder leave the grid; files added to the open folder appear at the next refresh, as after tag edits (a toast says "Added to Fate").
- Adding files from the Trash view is not offered.
- Nothing works on tiles the user did not see selected at that moment.

**As built:** the toast names the folder's path. A drop beside or between tiles goes to that cell, only behind the last tile is the end; the grid and the tree scroll near their edges (`Views/EdgeScroll.cs`). The exactly typed folder is the picker's first row.

**Design:** an in-process `DataFormat` that holds the ids; the drop place is worked out from the tile under the pointer and its half. `RemoveAndRefocus` handles the leaving tiles.

- [ ] **Step 1: Write the failing tests**, one or more per criterion (headless drag events for the drops), snapshot `folder-picker`.
- [ ] **Step 2: Run** `--filter "FullyQualifiedName~FolderPicker|FullyQualifiedName~TileDrag"` → FAIL. - [ ] **Step 3: Implement.** - [ ] **Step 4: Run** the same and `~Grid` → PASS.
- [ ] **Step 5: Commit** `feat(ts-uee.43): put files into folders`.

---

### Task 15: Smart folders in the sidebar (`ts-uee.44`)

**Files:**
- Create: `src/Curio.App/ViewModels/SmartFoldersViewModel.cs`, `src/Curio.App/Views/SmartFolders.axaml(.cs)`
- Modify: `LibraryPageViewModel.cs`, `LibraryPage.axaml`, `SearchBarViewModel.cs`, `SearchBar.axaml`, `Strings.resx`
- Test: `tests/Curio.App.Tests/SmartFolderPageTests.cs`

**Acceptance Criteria:**
- "Save this search" is at the search box while there is text or a scope, asks for a name, and adds the search to "Smart folders" in the sidebar. The placeholder is gone. A taken name offers "Update" in the dialog's message.
- Opening one puts back text, view and sort and runs it; the entry stays marked while the search is as saved. After a change to text, view or sort, "Update" and "Save as new" are offered; Update keeps the name.
- Saving inside a folder puts the folder in front of the text as `folder:…`; the dialog shows the whole text that is saved.
- One whose text no longer parses opens with the error chip and can be corrected and updated; nothing is lost.
- Rename (F2), delete (Del, with Undo, no question), and dragging to reorder.
- A tag rename that rewrote the open smart folder puts the new text in the box only when the user had not changed it.

**As built:** "Update" offered for a taken name is not pressed by Enter. Opening a folder closes the smart folder; changing the sidebar view keeps it open.

- [ ] **Step 1: Write the failing tests**, one or more per criterion, snapshot `smart-folders`.
- [ ] **Step 2: Run** `--filter "FullyQualifiedName~SmartFolder"` → FAIL. - [ ] **Step 3: Implement.** - [ ] **Step 4: Run** → PASS.
- [ ] **Step 5: Commit** `feat(ts-uee.44): smart folders`.

---

### Task 16: Folder choices in the import dialog (`ts-uee.45`)

**Files:**
- Modify: `ImportOptionsViewModel.cs`, `ImportOptionsDialog.axaml`, `ImportSources.cs`, `ImportCommandsViewModel.cs`, `ReviewViewModel` texts, `AppSettings`, `Strings.resx`
- Test: `tests/Curio.App.Tests/{ImportSourcesTests,ImportOptionsTests}.cs`

**Acceptance Criteria:**
- "Recreate folders in Curio" shows when at least one folder was chosen or dropped; on by default, remembered when the import is confirmed.
- With it on, `D:\Art\Fate\a.png` from the chosen folder `D:\Art` goes to `Art/Fate`; files chosen directly go to no folder. A drive root (`D:\`) gives the folder `D`. Two chosen folders of the same name share one. Without it no folder is made.
- While a folder is open, "Put into Fate" shows, ticked: loose files go into it and recreated trees below it. Unticked: as if none were open. Pasting (Ctrl+V) and dropping work the same.
- The scan of 100,000 files keeps one path list per folder, not per file.
- Import review shows "Goes to Art/Fate" for a held file with a place.
- Import into a folder that was deleted while the dialog was open follows Task 9.

**As built:** as planned.

- [ ] **Step 1: Write the failing tests**, one or more per criterion, snapshot `import-options-folders`.
- [ ] **Step 2: Run** `--filter "FullyQualifiedName~Import"` → new tests FAIL. - [ ] **Step 3: Implement.** - [ ] **Step 4: Run** → PASS.
- [ ] **Step 5: Commit** `feat(ts-uee.45): recreate folders when importing`.

---

### Task 17: Export dialog (`ts-uee.46`)

**Files:**
- Create: `src/Curio.App/ViewModels/ExportViewModel.cs`, `src/Curio.App/Views/ExportDialog.axaml(.cs)`
- Modify: `IUiServices.cs`, dialog service, `ResultsGrid.axaml`, `FolderTree.axaml`, `LibraryPage.axaml.cs`, `AppSettings`, `Strings.resx`
- Test: `tests/Curio.App.Tests/ExportDialogTests.cs`

**Acceptance Criteria:**
- "Export…" is in the grid's menu (Ctrl+E) for the selection in grid order, and in a folder's menu for the folder, there with "Include subfolders" ticked. It is not offered in the Trash.
- The dialog has the target with "Choose…", the pattern box, a list of tokens to insert at the caret (the fixed ones and the tag groups), the live preview of the first five names, the text-file tick box (off), the number of files, the total size and the free space of the target.
- The preview follows typing after 200 ms, off the UI thread; a late one is dropped. A pattern error is named under the box in words with the token (`There is no "{artst}".`), a wrong target likewise; Export is disabled then, without a target, and when the space is not enough.
- "Reset" puts back `{name}`. The pattern is remembered when Export is pressed.
- After Export the dialog closes, the Jobs panel shows the export, and a toast says that it started.
- While the library is being moved, Export says that it will start afterwards.

**As built:** `LibraryHost.ExportAsync` also says what the export waits for, and the toast says so. "Not enough space" counts the 256 MB reserve.

- [ ] **Step 1: Write the failing tests**, one or more per criterion, snapshot `export-dialog` (both themes, one with an error).
- [ ] **Step 2: Run** `--filter "FullyQualifiedName~ExportDialog"` → FAIL. - [ ] **Step 3: Implement.** - [ ] **Step 4: Run** → PASS.
- [ ] **Step 5: Commit** `feat(ts-uee.46): export dialog`.

---

### Task 18: Exports in the Jobs panel (`ts-uee.47`)

**Files:**
- Create: `src/Curio.App/ViewModels/ExportBatchViewModel.cs`
- Modify: `JobsViewModel.cs`, the Jobs panel's axaml, `Strings.resx`
- Test: `tests/Curio.App.Tests/ExportJobsTests.cs`

**Acceptance Criteria:**
- A running export shows "Exporting 120 of 3,000" with a bar, the target's name and Cancel; it survives a restart. Progress is read from `export_items`, at most twice a second.
- A finished one shows its report: exported, already there, saved under another name, missing, damaged, in the Trash, failed, text files written and left alone; only lines that are not zero. Problems list the file and the reason in words; the first 100, then "and 20 more". "Open folder" opens the target.
- One toast at the end with the counts and "Open folder"; a cancelled one says how many were finished.
- Dismissing the report deletes the batch and its rows. "Clear finished" covers exports.
- Import batches, their reports and counts are as before, also with both kinds in the list. The status text for imports never counts exports.
- Paused exports show the reason of their pause, not that of imports.

**As built:** "Clear finished" did not exist and was added. A set-aside export has "Continue" and "Cancel" on its row; the panel polls only while an export runs.

- [ ] **Step 1: Write the failing tests**, one or more per criterion, snapshot `jobs-export`.
- [ ] **Step 2: Run** `--filter "FullyQualifiedName~Jobs"` → new tests FAIL. - [ ] **Step 3: Implement.** - [ ] **Step 4: Run** → PASS.
- [ ] **Step 5: Commit** `feat(ts-uee.47): exports in the Jobs panel`.

---

### Task 19: Benchmarks (`ts-uee.48`)

**Files:** extend the M2a benchmark tests and `docs/benchmarks/m2-tags.md`.

**Acceptance Criteria:** with 500,000 files, 2,000 folders and 600,000 memberships, medians are measured and written down for: a folder with 20,000 files below it alone and with two tags (budget 30 ms with the sets loaded), the same cold, "My order" of a folder with 100,000 files (first page 30 ms), adding 10,000 files to a folder (1 s), renaming a tag with 200 smart folders (200 ms), deleting and undoing a folder with 50,000 memberships (2 s), an import commit with and without a folder target (at most 10 % slower), planning 100,000 files (10 s). Idle memory grows by less than 5 MB from the tree. A missed budget is reported with its cause, not hidden.

**As built:** all budgets met except idle memory, about +8 MB instead of under 5 (the tree itself is 780 KB, the rest is unexplained; `ts-uee.50`). An import into a folder is 6.7 to 9.5 % slower, close to its budget.

- [ ] **Step 1: Write the benchmarks.** - [ ] **Step 2: Run** `dotnet test tests/Curio.Data.Tests --filter "Category=Performance&FullyQualifiedName~Folder" --logger "console;verbosity=detailed"`. - [ ] **Step 3: Write the results.**
- [ ] **Step 4: Commit** `perf(ts-uee.48): measure folders, smart folders and export`.

---

### Task 20: Windows checklist M2b, README, docs (`ts-uee.49`)

**Files:** create `docs/windows-smoke/M2b.md`; modify `README.md`, both specs ("Build amendments", the frame's M2 parts), this plan's "As built" notes.

**Acceptance Criteria:**
- `M2b.md` follows `M2a.md` in form, takes about 30 minutes, and covers what Linux could not prove: dragging tiles onto folders and in "My order", dropping a folder from Explorer, a junction inside the export target, the Mark of the Web on an exported file (Properties → Unblock), a target path near 240 characters, export to an exFAT or FAT32 stick and pulling it out, export during an import, closing and reopening during an export.
- README's milestone table and features say what M2b brings. The M2 spec's "Build amendments" lists every point where the build differs, Claude's calls included.

- [ ] **Step 1: Write.** - [ ] **Step 2: Commit** `docs(ts-uee.49): Windows checklist M2b, README, spec amendments`.

---

## Spec coverage

| Spec | Task |
|---|---|
| §3.4 smart folders follow renames; "Clear unused" | 7, 8 |
| §4 `0005_folders.sql` | 2 |
| §5.1 `folder:`, unknown folder | 5, 6, 13 |
| §5.3 folder sets | 3, 6 |
| §5.4 rewriter | 7, 8 |
| §6.5 undo covers folders | 3, 4, 8, 13 |
| §7.1 tree, membership, subfolders, `F`, dragging, Shift+Del, own order, scope | 3, 4, 6, 13, 14 |
| §7.2 smart folders | 8, 15 |
| §7.3 folder import | 1, 9, 16 |
| §8.1 dialog and names | 10, 11, 17 |
| §8.2 safe names | 10, 12 |
| §8.3 running | 12, 18 |
| §8.4 text file | 11, 12 |
| §9 library busy, invalid saved text | 12, 15 |
| §10 UI rules | constraints, 13–18 |
| §11 tests and budgets, smoke M2b | every task, 19, 20 |
