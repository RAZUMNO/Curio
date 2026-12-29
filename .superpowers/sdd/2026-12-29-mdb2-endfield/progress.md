# SDD ledger — plan: .internal/plans/2026-12-29-mdb2-endfield.md

- Approved: RAZUMNO, decision card, 2026-12-29 15:18 UTC ("Google Sans, game font on request"). Branch `claude/project-thread-5dv5yr`.
- Process (project instructions win over the skill): Task 6 is risky (network, files): Sonnet Medium, one quick Opus Low pass.
  All others are easy: Sonnet Medium, no per-task review. Searches, test runs, mechanical edits: Haiku. Batch reviews Opus Low
  after Tasks 3 and 7 and before the pull request.

## Pre-flight scan

| Tasks | Shared | Found |
|---|---|---|
| 1, 2, 3, 4 | stand-ins for header, preview frame, painter | each replaced in its task; Task 7 proves none is left |
| 1, all | `OnAccentFillBrush` | 1 adds it to all packs; later tasks only use it |
| 1, 6 | font list of the pack | 6 puts a family before it, for text and headings; 1 gives the list as tokens, as the other packs |
| 1, 7 | `ThemeEntry.Picture` (`endfield.webp`) | 1 needs a file, 8 makes the final one: ruling 1 |
| 2, 5 | `RadarField` | 2 makes both parts, 5 uses `Page` |
| 3, 5 | `ContourLines` | 3 makes it, but 1 needs height lines on the main button: ruling 2 |
| 5, 6 | Settings rows' look | 6 comes after 5 and uses its rows |
| 6, 7 | the game's font | 7 compares with it loaded, both fonts must fit |
| 7, 8 | theme pictures | made again in 8 from the finished look |
| each task | its own text | no task contradicts itself |

## Rulings

- Ruling 1: Task 1 makes `endfield.webp` with the `ThemePictures` test from what there is; Task 8 makes it again — no address may
  point at nothing — costs nothing if wrong.
- Ruling 2: Task 1 creates `ContourLines.cs` and `endfield-contour.png`; Task 3 only uses them — the main button needs them first —
  costs nothing if wrong.
- Ruling 3: HarmonyOS Sans comes from OpenHarmony's resources (release `OpenHarmony-v5.0.0-Release`), not from Huawei's page as the
  card's text had it — that page has a 62 MB archive without a licence inside and its terms forbid programs to fetch — costs a
  changed address if wrong. To be told to the user.

## Progress

