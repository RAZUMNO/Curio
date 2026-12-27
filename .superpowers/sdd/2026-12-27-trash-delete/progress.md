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

