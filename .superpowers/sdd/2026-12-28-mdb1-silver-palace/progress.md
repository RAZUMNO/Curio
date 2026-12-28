# SDD ledger — plan: .internal/plans/2026-12-28-mdb1-silver-palace.md

- Approved: RAZUMNO, decision card, 2026-12-28 22:22 UTC. Branch `claude/project-thread-tr219n`, start commit 0ad18a4.
- Process (project instructions win over the skill): Task 3 is risky (order of settings writes): Sonnet Medium, one quick Opus
  Low pass. All others are easy: Sonnet Medium, no per-task review. Searches, test runs, mechanical edits: Haiku. Batch reviews
  Opus Low after Tasks 3 and 7 and before the pull request.
- Fonts are judged by their licence, not by whether a game uses them (RAZUMNO's question, 2026-12-28).

## Pre-flight scan

| Tasks | Shared | Found |
|---|---|---|
| 1, 2, 3 | `ThemeEntry` | `Picture` names files that only Task 3 makes: ruling 1 |
| 1, 2 | tokens, `FilledIcon`, `PlateShape` | names and types agree; Task 2 gives values only |
| 1, 4 | `ShowsCount`, `Count`, `CountUnit`, `Backdrop` | fits; 4 is the first real user, 1 tests with a stand-in header |
| 1, 5 | `Backdrop`, `Border#Sidebar.keys`, fills | fits |
| 2, 4, 5, 6 | stand-ins for header, preview frame, painter | each replaced in its task; Task 8 proves none is left |
| 2, 3 | `HasLight` | the list's value and the pack's must agree: tested in 3 |
| 3, 9 | theme pictures | made in 3, made again in 9 from the finished look |
| 4, 7 | `Rosette`, `StarSky`, raven | 4 makes them, 7 uses them on empty pages and the start page |
| 5, 7 | `LookChecks.Contrast`, its screens | 5 lists screens that 7 builds: ruling 2 |
| 5, 7 | `SilverFrame.cs`, `Shapes.axaml` | the dialog frame of 7 reuses 5's frame |
| 6, 8 | `GridPerformanceTests`, `WholeLook` | different files, fits |
| each task | its own text | 1: "same pixel for pixel" against new code paths: the check is there. No task contradicts itself |

## Rulings

- Ruling 1: `ThemeEntry.Picture` is added in Task 3 with the files, not in Task 1 — no address may point at nothing — costs
  nothing if wrong.
- Ruling 2: Task 5's readability test runs Silver Palace on the screens Task 5 finishes; the Tags page, the empty Trash and
  Settings join in Task 7 — they have no final look before — costs one late finding if wrong.

## Progress

