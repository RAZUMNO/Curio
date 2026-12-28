# Delete from the Trash: Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development to implement this plan task-by-task. The steps live here and nowhere else. Progress goes into `.superpowers/sdd/2026-12-27-trash-delete/progress.md`, committed with each finished task; do not tick the boxes here. Leftovers go to `docs/backlog.md` as `B-<n>`.

> **Build process (RAZUMNO, project instructions):** all implementation on Sonnet at Medium. Tasks 1 and 2 delete files, so they are risky: each gets a quick single-pass Opus review at Low right after. Tasks 3 and 4 are easy: no per-task review. Code searches, test runs and mechanical edits on Haiku (redo on Sonnet if it fails once). The final review of the whole branch, which also covers Tasks 3 and 4, runs on Opus at High, at most two rounds. If the project instructions change, they win.

**Goal:** In the Trash view the user can delete the selected files, or everything, for good, and gets the disk space back at once.

**Architecture:** `TrashService` gets a list of what is trashed and a delete for files from such a list; the delete and the 30-day clean-up share one batch method, so only one code path removes files. `TileCommands` asks, then runs the delete batch by batch in the queue that trash and restore already use. The views get two buttons, a menu entry and the Delete key.

**Tech Stack:** .NET SDK 10.0.405 · Avalonia 12.2.1 · CommunityToolkit.Mvvm · xunit.v3. Nothing new.

**Spec:** `.internal/specs/2026-12-27-trash-delete-design.md` (approved by RAZUMNO, 2026-12-27). The clean-up's own rules: `.internal/specs/2026-12-10-m1-library-core-design.md` §8.

**Start:** only in a fresh clone of the **new** `RAZUMNO/Curio`, after the auto-update thread says it is ready. Never push from a clone made before the move. First commit: this plan and the spec. Written against main 5c0e09d; where plan and code disagree, the code wins and the report says so.

**Gate:** `dotnet --version` prints 10.0.405; `dotnet test --filter "Category!=Performance"` passes on the starting commit.

**Claude's calls in this plan (RAZUMNO can overrule):**
- Files go in batches of 200. Each batch is complete in itself, so closing Curio or an error in the middle leaves no half-deleted file.
- Empty Trash counts what is in the Trash when it is pressed. Files still on their way there are not included.
- A file that was restored, or restored and trashed again, after the question was shown is not deleted.
- Files deleted this way leave the Undo of the Del that trashed them; an Undo with nothing left goes away.

## Global Constraints

- Global Constraints of `.internal/plans/2026-12-23-mda-new-curio-look.md` hold (warnings as errors, AOT, no `NoWarn`/`#pragma`, bound SQL, no slow work on the UI thread, strings in `Strings.resx`, tokens and style classes only).
- No database script (no `0008`), no new setting, no new package.
- Nothing is deleted without a confirmed question whose default button is Cancel (`cancelByDefault: true, danger: true`).
- The existing tests of `PurgeAsync` pass unchanged: they are the proof that the shared code still does what the clean-up did.
- Commit messages: `feat(td-1): …`. Docs-only commits end with `[skip ci]`.

## Review Focus

1. **The files drive is unplugged between the question and the answer:** nothing is forgotten, the message says the folder is not available (Task 1: `Delete_without_the_files_folder_changes_nothing`; Task 2: `An_unplugged_folder_is_told`).
2. **A file is open in another program:** its row goes, the message says that its space is not free yet, and it is not counted as freed (Task 1: `A_locked_file_is_reported_as_left`).
3. **Restore pressed while the question is open, or Del on more files:** neither is deleted by that answer (Task 1: `Restored_or_trashed_again_meanwhile_stays`; Task 2: `Files_trashed_while_the_question_is_open_stay`).
4. **Delete held down or pressed twice:** one question, and Enter on it cancels (Task 2: `A_second_press_asks_nothing_more`).
5. **A search hides part of the Trash:** the Empty Trash question says so (Task 2: `Empty_says_that_the_search_hides_files`).

---

### Task 1: Delete chosen files from the Trash (risky: Opus Low review after)

**Files:**
- Modify: `src/Curio.Data/Maintenance/TrashService.cs`
- Create: `src/Curio.Data/Maintenance/TrashDeletion.cs` (the two records)
- Test: `tests/Curio.Data.Tests/TrashDeleteTests.cs`

**Interfaces, produces:**
```csharp
/// A trashed file as the user was asked about it. TrashedAt: -1 when the row has none.
public sealed record TrashedFile(long Id, long TrashedAt, long Size);

/// Deleted: the rows that went. Missing: kept, their stored copy was not found. Left: how many of the deleted
/// still have a file on disk. FreedBytes: sizes of the files really removed.
public sealed record TrashDeletion(IReadOnlyList<long> Deleted, IReadOnlyList<long> Missing, int Left, long FreedBytes);

// TrashService
public IReadOnlyList<TrashedFile> List(IReadOnlyCollection<long>? ids = null);   // null: the whole Trash; ordered by id; unknown and live ids are left out
public Task<TrashDeletion> DeleteAsync(IReadOnlyList<TrashedFile> files, CancellationToken ct = default);   // one transaction for all given; the caller makes batches
```

**Design:**
- Take the body of `PurgeAsync`'s loop, from the first `ProveFilesRoot` to `DeleteThumbnailsAsync`, into one private method that both callers use. It returns null when the folder could not be proven. `PurgeAsync` keeps its cutoff query, loop, return value and `ExclusiveWaiting` rule.
- `PurgeBatch` drops the cutoff condition: it re-reads each row with `status='trashed' AND coalesce(trashed_at,-1) = $at`, with the `trashed_at` that was read before (`PurgedFile` carries it). For the clean-up this is at least as strict as before.
- `RemovePurgedFiles` tells per file: removed something, could not (the `catch`), or nothing to remove / bytes taken by a new row. `Left` counts the second kind; `FreedBytes` sums `Size` of the first.
- `DeleteAsync` order of checks: `RestorePending` → `RestorePendingException`; `RequireFilesRoot()`; the gate or `LibraryBusyException`; folder not proven → `FilesRootUnavailableException`. `ct` is looked at only before the transaction: a committed batch is always finished.
- `do_not_reimport` from `Settings.RememberDeleted`, as in the clean-up.

- [ ] **Step 1: Write the failing tests** in `TrashDeleteTests` (use `PipelineFixture`, `CrashAt`/`HookAt` and the stores in `FaultyFileStores.cs` as `TrashServiceTests` does; move private helpers you need to a shared internal class rather than copying them):
  - `List_gives_only_trashed_files_with_their_sizes`: 3 files, 2 trashed; `List()` has those 2 ids and `Size` = file length; `List([live, trashed, 999])` has one.
  - `Delete_removes_only_the_given_files`: 3 trashed, delete 2 on the same day: `Deleted` = those 2, `Missing` empty, `Left` 0, `FreedBytes` = sum of the 2 sizes; rows, `.trash` files and thumbnails of the 2 gone, the third untouched; `known_hashes` of the 2 `deleted`.
  - `Remember_deleted_files_counts_here_too` (theory true/false): `do_not_reimport` is 1/0, and importing the same bytes again gives `HeldForReview`/`Imported` as after `PurgeAsync`.
  - `Restored_or_trashed_again_meanwhile_stays`: list 2; restore one; restore the other, advance the clock by 1 ms and trash it again; delete gives nothing in `Deleted`, both rows and files are there.
  - `Delete_without_the_files_folder_changes_nothing`: folder gone → `FilesRootUnavailableException`, rows still `trashed`; also when it goes between the look and the proof (`AfterFileChecksForTests`).
  - `A_missing_stored_copy_is_kept_when_the_folder_shows_no_file_of_ours`, and `…_is_forgotten_when_it_does` with `FreedBytes` 0.
  - `A_locked_file_is_reported_as_left`: `Files.Delete` throws `IOException` for one of 2: both in `Deleted`, `Left` 1, `FreedBytes` = the other's size; a library check afterwards removes the leftover.
  - `Delete_is_refused_while_a_restore_is_pending` and `Busy_library_refuses_delete`.
  - `Cancelled_before_the_commit_deletes_nothing`.
  - `A_crash_after_the_commit_is_finished_by_the_check`: `CrashPoint.PurgeAfterCommit`; after a reopen and check the `.trash` file is gone.
- [ ] **Step 2:** `dotnet test tests/Curio.Data.Tests --filter "FullyQualifiedName~TrashDeleteTests"` → does not compile / FAIL.
- [ ] **Step 3: Implement** as above.
- [ ] **Step 4:** the same filter, then `--filter "FullyQualifiedName~Trash|FullyQualifiedName~CrashSafety|FullyQualifiedName~FilesRoot"` → PASS, with `TrashServiceTests` unchanged except for moved helpers.
- [ ] **Step 5: Commit** `feat(td-1): delete chosen files from the Trash`, then the Opus Low review and its fixes.

### Task 2: The two commands (risky: Opus Low review after)

**Files:**
- Modify: `src/Curio.App/ViewModels/TileCommands.cs` (make it `partial`), `src/Curio.App/ViewModels/GridViewModel.cs`, `src/Curio.App/Services/UndoHistory.cs`, `src/Curio.App/Resources/Strings.resx`
- Create: `src/Curio.App/ViewModels/TileCommands.Delete.cs`
- Test: `tests/Curio.App.Tests/TileDeleteTests.cs`, `tests/Curio.App.Tests/UndoHistoryTests.cs` (or where its tests are)

**Interfaces, consumes:** Task 1's `List`, `DeleteAsync`, records. **Produces:**
```csharp
// TileCommands
public ICommand DeleteForeverCommand { get; }   // can run: Trash view, something selected
public ICommand EmptyTrashCommand { get; }      // can run: Trash view, and not (FoundNothing with EmptyReason.TrashEmpty)
public Task DeleteSelectedAsync();
public Task EmptyTrashAsync();
internal int DeleteBatchSize { get; init; }     // 200
// GridViewModel
internal bool IsFiltered { get; }               // the search that ran has terms (the `filtered` of SetFoundNothing)
internal void Deleted(IReadOnlyCollection<long> ids);   // adds them to _trashed and _restored: no running stream brings them back
// UndoHistory
internal IReadOnlyList<IUndoStep> Steps { get; }
internal void Remove(IUndoStep step);           // raises Dropped, withdraws its offer, raises Changed; nothing when it is not there
```

**Design:**
- One flow for both: refuse without the files folder (`Refused()`); read `List(ids)` on a worker; ask; then queue behind `_work`. While it reads or asks, a second press does nothing. `CloseAsync` also waits for the reading; after a close nothing is asked or deleted.
- Selected ids are taken when the command runs. Ids in `_busy` are left out, again when the answer comes.
- The worker calls `DeleteAsync` per batch, checks `_closing` between batches, and adds up the results. An exception ends the loop and keeps what the batches before it did.
- Afterwards, on the UI: `Deleted(ids)`, tiles out through `RemoveAndRefocus`, ids out of every `TrashStep` in `Steps` (empty step → `Remove`) and out of `_held`, one toast.
- `ActivityText` shows `StatusDeleting` for more than 100 files.

**Strings** (`{0:N0}` counts, sizes from `InspectorViewModel.Size`; the key `EmptyTrash` exists already and is the text of the empty page):

| Key | Text |
|---|---|
| `GridDeleteForever` | Delete permanently |
| `GridEmptyTrash` | Empty Trash |
| `DeleteForeverTitle` | Delete permanently? |
| `EmptyTrashTitle` | Empty the Trash? |
| `DeleteForeverOne` | 1 file will be deleted for good. This frees {0} and can't be undone. |
| `DeleteForeverMany` | {0:N0} files will be deleted for good. This frees {1} and can't be undone. |
| `EmptyTrashHidden` | This includes files that your search is not showing. |
| `StatusDeleting` | Deleting {0:N0} of {1:N0}… |
| `ToastDeletedOne` | Deleted 1 file for good. {0} freed. |
| `ToastDeletedMany` | Deleted {0:N0} files for good. {1} freed. |
| `ToastDeleteLeftOne` | 1 file is still on the disk, because another program may be using it. Curio removes it when it next checks the library. |
| `ToastDeleteLeftMany` | {0:N0} files are still on the disk, because another program may be using them. Curio removes them when it next checks the library. |
| `ToastDeleteMissingOne` | 1 file was not deleted, because its stored copy could not be found. |
| `ToastDeleteMissingMany` | {0:N0} files were not deleted, because their stored copies could not be found. |
| `ToastDeleteNothing` | Nothing was deleted: the files are no longer in the Trash. |
| `ToastDeleteRestorePending` | Nothing was deleted: Curio has not yet looked at all of the files since the backup was restored. Press Check library first. |
| `ToastDeleteFailed` | Not all files were deleted: {0} |

The toast joins the sentences that apply with a space, deleted first. `LibraryBusyException` → `ToastLibraryBusy`. `FilesRootUnavailableException` → `ToastFilesUnavailable` when nothing was deleted before it, else `ToastDeletedMany` and `ToastDeleteFailed`. The buttons of both questions say `GridDeleteForever` and `GridEmptyTrash`. Empty Trash with nothing in it shows `EmptyTrash` and asks nothing.

- [ ] **Step 1: Write the failing tests** in `TileDeleteTests` (set-up as in `TileCommandsTests`, but with real stored files: rows without files count as missing):
  - `Delete_asks_and_deletes_the_selection`: 3 trashed, 2 selected: question title, exact `DeleteForeverMany` text, `LastCancelByDefault` and `LastDanger` true; then 1 tile, 1 row, toast `ToastDeletedMany`.
  - `Cancel_deletes_nothing`, `Outside_the_Trash_neither_command_runs`.
  - `Empty_deletes_everything_also_what_the_search_hides`, `Empty_says_that_the_search_hides_files`, `Empty_does_not_say_so_without_a_search`, `Empty_is_off_in_an_empty_Trash`.
  - `Files_trashed_while_the_question_is_open_stay` (`FakeDialogService.Confirm` trashes one more before it answers true).
  - `A_second_press_asks_nothing_more`: `Confirm` held open; 2 presses, 1 question.
  - `An_unplugged_folder_is_told`, `A_pending_restore_is_told`, `A_busy_library_is_told`.
  - `Closing_stops_between_batches`: `DeleteBatchSize` 1, 3 files, closed during the first: 2 rows left, and their files.
  - `An_error_in_the_second_batch_keeps_the_first`: its tiles are gone, the toast has the reason.
  - `Deleted_files_leave_the_undo_of_their_del`: Del 3, delete 1 of them, Ctrl+Z restores 2 and says nothing about missing files; delete all 3 → `CanUndo` false and the offer withdrawn.
  - `An_undo_asked_before_the_delete_wins`: Undo queued, then Delete: files are back in the Inbox, `ToastDeleteNothing`.
  - `A_large_delete_says_how_far_it_is` (over 100 files).
- [ ] **Step 2:** `dotnet test tests/Curio.App.Tests --filter "FullyQualifiedName~TileDeleteTests"` → FAIL.
- [ ] **Step 3: Implement** as above.
- [ ] **Step 4:** the same filter, then `--filter "FullyQualifiedName~TileCommands|FullyQualifiedName~Undo|FullyQualifiedName~Grid|FullyQualifiedName~Localization"` → PASS.
- [ ] **Step 5: Commit** `feat(td-2): Delete permanently and Empty Trash`, then the Opus Low review and its fixes.

### Task 3: Buttons, menu and key (easy)

**Files:**
- Modify: `src/Curio.App/ViewModels/TitleViewModel.cs`, `src/Curio.App/Views/TitleRow.axaml`, `ResultsGrid.axaml`, `ResultsGrid.axaml.cs`, `Sidebar.axaml`
- Test: `TitleRowTests.cs`, `SidebarTests.cs`, `TileDeleteTests.cs`, snapshots in `PageSnapshotTests.cs`

**Consumes:** Task 2's commands and strings.

- `PageButtons.Restore` becomes `PageButtons.Trash`; it shows all three buttons: Restore (`RestoreButton`), Delete permanently (`DeleteForeverButton`), Empty Trash (`EmptyTrashButton`), in this order, class `quiet`.
- Context menu after Restore: `DeleteForeverMenuItem`, `InputGesture="Delete"`, only in the Trash view.
- `ResultsGrid.OnKeyDown`: Delete without modifiers is `DeleteForeverCommand` when `IsTrashView`, else `TrashCommand`.
- Sidebar: `TrashKeys` becomes a column like `FileKeys` with two rows: Ctrl+R Restore, Del Delete permanently. `FileKeys` still hides by `TrashKeys.IsVisible`. Correct the comment above it.

- [ ] **Step 1: Write the failing tests:** `The_title_row_offers_three_buttons_in_the_Trash` (absent elsewhere; only Empty Trash enabled without a selection; Empty Trash disabled when the Trash is empty); `The_keys_change_in_the_Trash` now expects `["Ctrl+R", "Restore", "Del", "Delete permanently"]`; `Del_key_deletes_for_good_in_the_Trash_and_trashes_elsewhere` (key press in the window; one question in the Trash, none in the Inbox); `The_menu_offers_it_only_in_the_Trash`; snapshots `td-trash-dark`, `td-trash-light` at 1440×900 and `td-trash-narrow` at the smallest window size.
- [ ] **Step 2:** `dotnet test tests/Curio.App.Tests --filter "FullyQualifiedName~TitleRow|FullyQualifiedName~Sidebar|FullyQualifiedName~TileDelete|FullyQualifiedName~PageSnapshot"` → FAIL.
- [ ] **Step 3: Implement.**
- [ ] **Step 4:** the same filter plus `KeyboardOrder|LayoutRoom|Header` → PASS. Read the three pictures: nothing cut off or wrapped badly, also in the narrow window.
- [ ] **Step 5: Commit** `feat(td-3): the Trash's buttons, menu and key`.

### Task 4: Documents, full test run, final review (easy)

**Files:** create `docs/windows-smoke/TD.md`; modify M1 spec §8 (one sentence: the user can also delete from the Trash at once, see the new spec), `docs/backlog.md` (leftovers).

- [ ] **Step 1:** `TD.md`, 10 minutes, on a **copy** of a library: delete one file and see its size come free in the drive's properties; open a video in another program and delete it, read the message, close the program, press Check library, see the file gone from `.trash`; Empty Trash with a search on; Cancel by Enter; Delete key in the Inbox and in the Trash; Undo after a delete.
- [ ] **Step 2:** `dotnet test --filter "Category!=Performance"` → all pass; `dotnet publish` of the app as CI does → no AOT warning.
- [ ] **Step 3: Commit** `docs(td-4): … [skip ci]`. Final review of the whole branch: Opus at High, at most two rounds; put-off findings into `docs/backlog.md`.
- [ ] **Step 4:** pull request, with the pictures from Task 3 and the note that nothing has run on Windows.
