# Delete from the Trash: design

Status: approved by RAZUMNO, 2026-12-27. Written against main 5c0e09d. Plan: `.internal/plans/2026-12-27-trash-delete.md`.

## Why
Trashed files keep their full size on disk until they are 30 days old (setting), and Curio offers only Restore.
RAZUMNO wants to free that space when they choose.

## What the user sees (Trash view only)
- **Delete permanently**, for the selected files: title-row button beside Restore, right-click menu, Delete key.
- **Empty Trash**: title-row button. It means the whole Trash, also files an active search hides. Off when the Trash is empty.
- Both ask first, with the count and size, e.g. "Delete 12 files permanently? This frees about 48 MB and can't be undone."
  Cancel is the default button. The Empty Trash question says so when a search is hiding some of the files.
- Large requests show progress; a message at the end says how many files were deleted and how much space was freed.
- The key list in the sidebar shows Delete in the Trash too.

## Rules
- Same outcome as the automatic clean-up: file, database row and thumbnails go; "Remember deleted files" applies as it does there.
- The files are fixed when the question is shown: what is trashed later is not deleted by that answer. A file restored
  meanwhile stays.
- No undo. Deleted files leave the undo steps of earlier Dels; the existing "no longer there" handling covers the rest.
- Refused with the existing messages when the files folder is missing or a files-folder move runs. Also refused while a
  restored backup is not yet reconciled (the clean-up stands still then too).
- Only files whose bytes could be removed count as freed. A file that is locked at the delete is left to the library check,
  as today, and the closing message says so. One that was locked already when it was trashed, so that it still lies in the
  store, and cannot be moved now either, is not deleted: it stays in the Trash and the message says so (else the library
  check would take it in again).
- A file whose stored copy can't be found is kept in the list and reported, unless the files folder is proven to be the
  library's (the clean-up's rule: an unplugged or wrong folder must never make Curio forget files).
- Closing the library stops after the current batch.

## How
- `TrashService`: the batch loop of `PurgeAsync` is shared by a new call that takes ids instead of a cutoff, with all its
  safety checks (folder proof, re-read in the transaction, `TrashMoves`). `RemovePurgedFiles` reports what it freed.
- `TileCommands`: two commands beside Trash and Restore, in the same work queue. Confirmation through
  `IDialogService.ConfirmAsync(cancelByDefault: true, danger: true)`.
- No database change (no script 0008), no new setting.

## Approaches
1. Share the purge code (chosen): one tested path deletes files.
2. A separate delete path: simpler to call, but repeats the safety checks and can drift. Rejected.
3. Set the trash period to 0 and run the clean-up: cannot delete a selection. Rejected.

## Not included
Showing the Trash's size in the sidebar; skipping the Trash (Shift+Delete already removes from a folder); purging while
Curio stays open for days.

## Tests
Data: only given ids go, restored and live files stay, remember on/off, locked file, missing folder, pending restore, more than
one batch, cancel, crash after commit. App: both commands, question text, cancel deletes nothing, files trashed after the
question stay, undo after a delete, Delete key by view, snapshots. File deletion is a risky task: Opus review after it.
