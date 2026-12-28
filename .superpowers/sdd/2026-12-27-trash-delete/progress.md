# SDD ledger — plan: .internal/plans/2026-12-27-trash-delete.md

- Approved: RAZUMNO approved the design on 2026-12-27 and was told that building starts unless they want the plan changed.
  Branch `claude/project-thread-u0oa60`, start commit 5a37d4a (main of the public repository, fresh history).
- Process (project instructions win over the skill): Tasks 1 and 2 are risky: Sonnet Medium, one quick Opus Low pass each.
  Tasks 3 and 4 are easy: Sonnet Medium, no per-task review. Searches, test runs and mechanical edits: Haiku. Final review
  Opus High, at most two rounds.
- The pull request must not be merged before release 0.1.1 is out: 0.1.0 and 0.1.1 are released from main.

## Pre-flight scan

| Tasks | Shared | Found |
|---|---|---|
| 1, 2 | `List`, `DeleteAsync`, `TrashedFile`, `TrashDeletion` | one signature each, fits; 2 makes the batches, 1 has no loop of its own |
| 2, 3 | the two commands, `GridDeleteForever`, `GridEmptyTrash`, `TileDeleteTests.cs` | 3 only adds to the test file; fits |
| 2, 3 | Delete key held down | 2 guards the reading and the question, so the key needs no guard of its own |
| 1, 4 | locked file, left to the library check | 4's smoke test does by hand what 1 tests with a store that throws; fits |
| 1 | its own text | "clean-up at least as strict as before": the cutoff is in the query, `trashed_at` is compared again in the transaction |
| 2 | its own text | after an error the text names `ToastDeletedMany` only: see the ruling |
| 3 | its own text | `FileKeys` hides by `TrashKeys.IsVisible`: the name stays on the new column |
| 4 | its own text | fits |

## Rulings

- Ruling: every "deleted" message takes its One or Many form by the count, also beside `ToastDeleteFailed`, where the plan
  names only `ToastDeletedMany` — the texts come in pairs — costs one word if wrong.

## Progress

- Baseline on 5a37d4a (no ffmpeg in artifacts): Core 972, Online 149, Data 1930 (11 skipped), App 2844 (43 skipped) pass;
  Media 984 pass, 28 skipped, 1 failed under load (`An_apng_frame_that_lasts_for_hours…`, known from MU); alone it passes.

- Task 1: built (7c844e64). Opus Low review: one Important (a drive that goes after the commit read as a clean delete, `Left` 0),
  three Minor. Fix round 1 takes the Important one and two of the Minor ones (bytes imported anew untested, repeated input).
- Ruling: a database error after the commit is handled in Task 2, not in `RemovePurgedFiles`: after any error the commands look
  up which rows are gone and count those as deleted — the clean-up keeps its behaviour — costs a less exact "freed" number.
- Task 1: complete (7c844e64, 74ad8617). Review fixes checked in the diff by the controller, no second review (project
  instructions: one quick pass). 403 pass on Trash|CrashSafety|FilesRoot.
- Task 2: built (3453fd4f). Opus Low review: no path that deletes a wrong file; two Important (the "search hides files" line
  compared counts, not ids; false messages when every file is busy), five Minor. Fix round 1 takes all but Minor 3.
- Ruling: when every file asked about is still being moved or deleted by an earlier request, a delete does nothing and says
  nothing, as Del and Restore do (first ruled: `ToastDeleteNothing` / `EmptyTrash`, which would be untrue) — costs a press
  without an answer.
- Ruling: one more text than the plan's table, `ToastDeleteNothingFailed` "Nothing was deleted: {0}", because "Not all files
  were deleted" is untrue when none was — costs one string.
- Task 2: minor (deferred): `_busy` has no count of holders: an Undo queued during a delete can lose its ids from it early, and
  a stale tile can come back until the next reading of the grid. Nothing is lost.
- Task 2: complete (3453fd4f, 0aae4f4d). 378 pass on the brief's filter, one `GridPerformanceTests` time budget failed under
  load and passed alone. An Undo asked before the delete now wins silently (follows from the first ruling above).
- Task 3: complete (e6b39caf). Pictures looked at by the controller: dark and smallest window, three buttons fit on the line.
- Task 4: complete (a402c07a). Full run on e6b39caf: Core 972, Online 149, Data 1947 (11 skipped), App 2889 (43 skipped) pass;
  Media 984 pass, 28 skipped, the known apng test failed under load and passed alone. `dotnet publish -r linux-x64`: no warning.
- Final review round 1 (Opus High, 5a37d4a0..25c5c938): no path that deletes a file nobody asked about. One Important, four
  Minor; the deferred one (now B-16) may wait. All five are fixed in one wave, then round 2 looks at that wave only.
- Ruling: a file that can't be moved into `.trash` before the delete (open in another program since its Del) is not deleted: its
  row stays, and the message says so. Before, its row went and the library check brought the file back in Review. The spec's
  "a file that is locked is left to the library check" stays for files that lie in `.trash` — costs one more message pair.
- Ruling: `ToastDeleteLeft…` no longer promises that the check removes the file, because it does not when the user vouched for
  the files folder.
- Fix wave: 2ca26d6d, 4aa6aca5. Final review round 2 (Opus High, that wave): all five addressed, ready to merge, two Minor.
  Both fixed in b1c6263f (folder proven before anything moves; the text for a file that can't be moved); B-17 added (first as B-15).
- Leftovers in the backlog: B-16 (`_busy` has no count of holders), B-17 (damaged bytes in `.trash` under the file's name).
- CI on e4471920: 1 test failed on Linux and 143 on Windows, exactly those that failed on main; none of this branch's. Main with
  its fixes (5e637c1b) taken in 2026-12-28; this branch's B-14 became B-16, because main took B-14.
- CI on a6d4f94e: all green on Linux and Windows. Release 0.1.1 is out (2026-12-28, main 4bae4bc2): the pull request need not wait
  any more. Main taken in again; this branch's B-15 became B-17, because main took B-15.
- CI on 1898fcbe (with 0.1.1): all green. RAZUMNO ran `docs/windows-smoke/TD.md` on Windows on 2026-12-28 with that build: all
  good. Main with release 0.1.2 (9dfb4fbc) taken in after that, no conflict.
