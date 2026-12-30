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

- Task 1: complete (5b09ee1, f54dbbc, easy: no review of its own; report read and galleries looked at by the controller). App tests:
  3703 pass, 10 failed and were corrected after the run (362 of the classes touched pass). Fonts 0.15 MB a weight, assets 0.98 MB,
  so 2.2 of the 3 MB with Silver Palace.
  - Ruling 4: `TextCentreTests` lets the 40 px field stand 0.85 px off at 125 % for this theme (measured 0.81; else 0.8) — costs nothing.
  - `BesideButtonPadding` moved from `Shared.axaml` into each pack; the other two keep their value.
  - Main buttons' height lines start at 55 % of the width (drawn 40 %), so that they do not run under the words.
  - Carried into Task 5: dialogs' surface `#1F2020`, yellow band, and buttons 40 px high as drawn (now 36).
- Task 2: complete (73ea170, easy: no review of its own; drawing and app laid under each other by the controller, dark, light and
  six narrow or low sizes). Whole App suite in three parts: 3740 pass, 2 failed (layout loop at 150 %) and pass since the fix.
  - Ruling 5: the search box lies at y 12 to 50, as a browser lays the board out, not 10 to 48 as the plan says.
  - "Add files" is 15 Medium (drawn 16 bold), to share a baseline with the search text; the game's own menus use medium.
  - Narrow and low arrangements are Claude's: at 1040 and 900 Add files stands beside the tools, at 900 without its words.
  - Carried into Task 3: the hover shade of Add files covers only the half under the pointer.
- Task 3: built (eaf0500, 362fff7, easy); library page dark and light compared with the drawing by the controller. App tests in three
  parts: 3869 pass, 1 failed by its own change and corrected (423 of the classes touched pass).
  - The order (tags above facts) is the app's in every theme; the drawing has the facts first.
  - Ruling 6: the names' ending is left out on the strip, up to three lines (plan), not one line (design spec §6.4) — the full name
    stands right below — costs a style if wrong.
- Checkpoint A (Opus Low over Tasks 1 to 3): no Critical, one Important (a group name takes its tag colour when the group changes
  while shown), six Minor. All seven go into fix round A (`fix-a-brief.md`).
- Task 4: complete (89d6c20, 94adb9e, easy; library page looked at by the controller). App tests 3771 pass, 4 failed and pass since
  (one by a class name, three readability cases under load). Performance alone: 1.8 ms a wheel step, 7.1 ms a page (8 and 16 allowed).
  The panes' first widths are now a pack's: 240 and 336 here, 220 and 316 in the others as before.
  - Ruling 7: tile 218 high and rows 234 apart as in the drawing, not 216 and 232 as the plan says — the plan's numbers were read
    off wrongly — costs a line. Goes into fix round A.
  - Ruling 8: the picked tile's ring keeps the 2 px gap (plan, board's own rule); landscape pictures stay whole (design spec §8).
- Fix round A: complete (9776f1f; report read by the controller). App tests in three parts: 3786 pass, 0 failed. Performance alone:
  1.5 ms a wheel step, 6.8 ms a page. It found and fixed a leak of the kit: parts that `Base.axaml` hid kept the last pack.
  - Ruling 9: Add files has its height lines at the left, as drawn; "right half" in the plan is meant for the main buttons — my own
    note to the builders was wrong. Goes into Task 5 as its first commit.
  - For the backlog (Task 8): a hidden button keeps the pack it was last drawn with; the late Check count moves the header's tools;
    four numbers of a million overlap the search box at 900 px.
- Task 5: complete (b41c846, b83fcf3, easy; dialogs, empty pages, Tags, start, Settings looked at by the controller). App tests in
  three parts: 3854 pass, 5 failed: four read the height lines as the words' ink (the test hides them now, its bounds are unchanged;
  accepted), one readability case under load again. 113 of 113 pass since.
  - Dialog and empty Trash lie on the drawing within 1 px.
  - Carried into Task 7: the start page's and Opening's column stands left in the disc: centre it, with the CURIO lettering as the
    plan says; no dots of the field behind body text; the title bar's strip on these two pages has another colour than the page;
    Opening's Cancel stands 10 px left of its bar. And the cause of the "Jobs, Review, Check" readability failure (four times now).
- Task 6: complete (bf061f7, 36ae688). First round made four faces of the variable font in memory with changed line metrics.
  - Ruling 10: the font's licence forbids changes, so Curio uses the three single-weight files of OpenHarmony 4.0 (Regular, Medium, Bold,
    0.44 MB) byte for byte; the plan's file is replaced — costs a changed address if wrong. Weight 600 is drawn by Bold.
  - App tests in three parts: 3888 pass, 60 skipped, 0 failed. Online 184. With the real font 93 pass, words within 0.5 px of the middle.
  - Quick Opus Low pass: no Critical, no Important, seven Minor; all go into Task 7's fix commit.
- Task 7, first half (e873d72, 6b9ce34, 35fc2bd; start and opening pages looked at by the controller): the seven Minor points of Task 6's
  review, the start page centred in the disc with the lettering, and the readability failure under load: the header is right, the
  test read places and picture at two moments (the Check count came between). App tests 3905 pass, 60 skipped, 0 failed.
- Task 7: complete (17d5f5b; comparison pictures looked at by the controller). Changed after the game: place icons larger (39.5 px drawn),
  heading bar and line, white segment part as high as its track, yellow outline and longer height lines on the main button, thinner
  ring and larger dots of the round screen, page gradient dithered (no bands). App tests: 3947 pass, 6 failed and pass since. WholeLook
  1 m 39 s before, 2 m 28 s after. Performance alone 1.3 and 6.9 ms.
  - Ruling 11: the page is drawn by `PageGlows.cs` with Skia's dithering, not with a noise tile — noise over a finished picture cannot
    remove a one-level step — costs one custom draw that only Windows can confirm.
  - Left different from the game: darker segment track (words must be readable), name strip 38 px (drawing), no dash and chevron on
    buttons, no colour line under the name (user), dot spacing.
  - Ruling 12: the game's edged rows have faint height lines; ours get them in fix round B (facts box, Settings rows) — flat
    surfaces were what the user found wrong in Silver Palace — costs one style if not liked.
- Checkpoint B (Opus Low over Tasks 4 to 7): no Critical, one Important (chosen rows of the Tags page hardly seen), six Minor.
- Fix round B: complete (6e4bfce; Tags page and Settings looked at by the controller). All seven, and the faint height lines of
  ruling 12. App tests 4036 pass, 60 skipped, 1 failed under load (`A_picture_that_takes_long…`, untouched code) and passes alone.
  - For the backlog (Task 8): the keyboard ring is under 3 : 1 on Curio's chosen theme card and chosen light/dark segment, and on Silver
    Palace's chosen theme card.
- Task 8: complete (280d297, 4ba107b). App tests 4039 pass, 60 skipped, 0 failed; Core 972, Data 1954, Online 184 pass; Media 984 pass, 1
  failed: `An_apng_frame_that_lasts_for_hours…`, alone too, with this container's ffmpeg 6.1.1 (code unchanged since 0.2.0; B-26).
  - Start with cold files: Curio 365 to 402 ms, Endfield 996 to 1058 ms at first, 447 to 457 ms now that software drawing composes the page once.
  - Ruling 13: the two game themes add 3.35 MiB, 0.35 over the plan's limit — what is left is fonts and code that show — reported, B-24.
- Last batch review (Opus Low, fix round B, Task 8, Review Focus, whole branch): no Critical, one Important (no test ran the page's
  drawing for graphics cards), four Minor; all fixed (2cf6432), 107 of the classes touched pass. The whole-milestone review comes with Blue
  Archive.
