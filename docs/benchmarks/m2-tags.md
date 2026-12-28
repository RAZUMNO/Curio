# M2a tag benchmarks

Budgets from the M2 spec (`2026-12-21-m2-tags-organization-design.md` §11) on 500,000 files, 100,000 tags and 15 million
tag rows. Measured on 2026-12-22 on the code of `4ca2704` with the benchmarks of `ts-uee.22` (test code only on top).
Suggestions, the far end, tagging, the Trash and idle memory were measured again on `4dd38b2` (the fixes of
`ts-uee.14` and `ts-uee.21`, two new indexes in migration 0004).

## Summary

| Measure | Budget | Result (median) | |
|---|---|---|---|
| First page, common tag + rare `width:` condition | < 40 ms | 16–25 ms (all 8 sorts) | met |
| First page, three common tags; common + medium + rare; parent of 200 children + two tags; two parents + one tag | < 30 ms | 0.3–5 ms (all 8 sorts) | met |
| Far end, 1,000 and 10,000 matches | < 30 ms | 0.9–1.2 ms; 15–21 ms | met |
| Far end, **50,000 matches** | < 30 ms | **36–53 ms** (4 runs) | **missed** |
| Far end, 60,000 and 100,000 matches | < 100 ms | 43–60 ms | met |
| Suggestions per keystroke (`b`, `bl`, `blu`, `blue`, `少女`) | < 10 ms | 0.4–0.7 ms | met |
| One tag added to 10,000 files; undone | < 1 s | 602–656 ms; 535–567 ms (worst run 1.23 s) | met |
| Library built by the generator | < 3 min | 70–73 s | met |
| Migration 0004, 500,000 files | < 5 s | 1.79 s | met |
| Idle memory: **at most 20 MB over M1b** | 188 MB (M1b) | **205 MB** (final code; 221–224 with the 16 MB warm-up) | met (+17 MB) |
| Cold start to first grid paint | < 1.0 s | 338 ms | met |

**This is not the target machine:** a 4-core Linux cloud container (Intel Xeon @ 2.30 GHz, Ubuntu 24.04, kernel 6.18,
container disk), .NET SDK 10.0.405, Release, one benchmark at a time. Timings vary by about ±30% between runs.

## Method

- **Library:** the M1 synthetic library (`SyntheticLibrary.cs`) with `tags: true` (`SyntheticTags`): every file has exactly
  30 tags; 10% are rated; named tags of fixed size (`common1` 200,000, `common2` 150,000, `common3` 125,000, `mid`
  100,000, `medium` 20,000, `rare` 300, `everywhere` 500,000, `spreadN` at random and `farN` on the oldest N files); a
  parent of 200 children and one of 20; the rest skewed (Zipf-Mandelbrot), the most used on 119,954 files. `library.db` is
  **1,089 MB** (616 MB without tags). Generated names lean towards `b` (about 1 in 6 starts with it), which is hard on the
  short prefixes; the table below gives the counts.
- **Search and suggestions:** `TagBudgetTests` (`Category=Performance`), sets loaded, one warming run, then the median of 9,
  All view; the far end is measured newest first. A keystroke is what the tag box does: the suggestion list and, when no tag
  has that name, the search for a close one.
- **App:** as in `m1-library.md` (NativeAOT `linux-x64` on Xvfb, `VmRSS` 90 s after start), with `CURIO_BENCH_TAGS=1` for
  the tagged library. M1b (`539a8ec`) was built and measured again the same day.

```bash
dotnet test tests/Curio.Data.Tests -c Release --filter "FullyQualifiedName~TagBudget" --logger "console;verbosity=detailed"
dotnet publish src/Curio.App -c Release -r linux-x64 -o /tmp/curio-aot
CURIO_BENCH_TAGS=1 CURIO_BENCH_APP=/tmp/curio-aot/Curio dotnet test tests/Curio.App.Tests -c Release \
  --filter "FullyQualifiedName~First_grid_paint_of_the_app|FullyQualifiedName~Idle_working_set" --logger "console;verbosity=detailed"
```

## The three search constants

First page, newest first, median ms. "List" and "walk" force one form (the walk never giving up); "as set" uses the constants.

| Matches | List, spread | Walk, spread | List, far end | Walk, far end | As set, spread | As set, far end |
|---|---|---|---|---|---|---|
| 1,000 | 1.8 | 46 | 1.1 | 67 | 2.3 | 0.5 |
| 5,000 | 8.6 | 9.4 | 3.9 | 70 | 9.6 | 3.0 |
| 10,000 | 17 | 3.6 | 5.3 | 55 | 3.6 | 13 |
| 20,000 | 30 | 2.0 | 14 | 65 | 1.8 | 32 |
| 50,000 | 64 | 0.8 | 32 | 55 | 0.9 | 38 |
| 60,000 | 76 | 1.0 | 47 | 61 | 1.0 | 50 |
| 100,000 | 95 | 0.5 | 63 | 57 | 0.9 | 57 |

**Kept: `ListUpTo` 5,000, `GiveUpUpTo` 50,000, `GiveUpAfter` 60,000.** List and walk cross at about 5,000 spread matches;
above 50,000 the list is no better at the far end. No value fixes the 50,000 far-end case: the list alone takes 27–32 ms
there, and the walk tried first adds 2–10 ms. Trials with `GiveUpAfter` 10,000–30,000 gave 27–43 ms and made spread sets of
10,000–20,000 slower (up to 35 ms); `ListUpTo` 50,000 would meet it and make a spread set of 50,000 take 60 ms instead of
1 ms. The spec's fallback (cached id arrays per sort) is for above 50,000 passing 100 ms, which did not happen.

## Suggestions

| Typed | Names that start so | List | Whole keystroke | Whole keystroke before |
|---|---|---|---|---|
| `b` | 17,458 | 0.34 ms | 0.54 ms | 17 ms |
| `bl` | 12,470 | 0.31 ms | 0.42 ms | 11 ms |
| `blu` | 7,482 | 0.26 ms | 0.47 ms | 15 ms |
| `blue` | 2,494 | 0.27 ms | 0.54 ms | 8.7 ms |
| `少女` | 250 | 0.52 ms | 0.66 ms | 0.5 ms |

- A start (or a group) that more than 1,000 tags have is walked by file count (`ix_tags_count`) and stops at ten;
  fewer are found by name and sorted as before.
- The close name (`TagSuggest.ClosestAsync`) reads only names of about the typed length (`ix_tags_length`) that share
  enough characters with it.
- **Outside the budget's rows,** a long name that no tag has still costs more: about 13 ms at 9–10 characters (most names
  are of about that length) and about 30 ms from 11, where the trigram search for the closest name reads very long
  lists. It runs off the UI thread. (One run of a scratch benchmark on the same library.)
- **Price of `ix_tags_count`:** every change of a tag's file count updates it, which shows where one file changes up to
  30 counts: see the Trash rows below.

## Reported, no budget

| Measure | Median |
|---|---|
| `mid width:99999` (common tag, nothing matches) | 16–24 ms |
| First use of a tag, cold disk: 50,000 files / 500,000 files | 14–19 ms / 115–142 ms |
| First search after one tag was added to `common1` (200,000 files) | 47–49 ms |
| Merge a tag of 200,000 files into one of 150,000 / undo | 2.7–2.9 s / 5.4–6.7 s |
| Delete a tag of 200,000 files / undo | 2.3–2.4 s / 4.9 s |
| Ids of the Tags page, 100,000 tags: by name / by last use | 12 ms / 72–140 ms |
| 1,000 files to the Trash (one by one): tagged / same code without tags | 1.31–1.60 s (3 runs) / 0.68 s |
| Restoring them: tagged / without tags | 1.30–1.48 s / 0.57 s |
| The same two, tagged, without `ix_tags_count` | 0.96–0.97 s; 0.92–0.93 s (2 runs) |

**Again with tags ordered by number (`ts-uee.54`, migration 0007, 2026-12-23),** before and after on the same day and
machine: a keystroke in the suggestions 0.71–0.87 → 0.63–0.93 ms; ids of the Tags page by name 11.4 → 10.4 ms, by last use
156 → 109 ms; merge 2.9 → 2.7 s and its undo 7.2 → 6.9 s; delete 2.7 → 2.6 s and its undo 5.6 → 5.3 s; 1,000 files to the
Trash, tagged 1.68 → 1.76 s, restored 1.59 → 1.67 s (without tags 0.83 → 0.72 s: the runs spread this much). `library.db`
grew from 1,089 to 1,102 MB. Migration 0007 takes 0.57 s for 100,000 tags.

## App: start-up and idle memory

Same day, same method. Times are medians of 5 starts.

| Build and library | Cold start / warm | Idle working set (private) |
|---|---|---|
| M1b, no tags | 292 / 230 ms | 192 MB (85) |
| M2a, no tags | 330 / 247 ms | 191 MB (85) |
| M2a, tagged | 338 / 272 ms | 232, 215, 219 MB (117, 108, 113) |
| M1b as recorded in `m1-library.md` | 287 / 259 ms | 188 MB (83) |

M2a adds nothing on a library without tags. With 15 million tag rows it added 23–40 MB over today's M1b, nearly all private
memory.

**Again on `4dd38b2`,** where the match recount no longer stores sets in the cache: 223, 224, 224, 221 MB from the
benchmark and 217, 219 MB from the same run by script. The recount was not the cause. Switching the start-up steps off one
at a time (scratch build, one run each) shows that the warm-up is:

| Start-up steps | Working set (private) | Managed heap after maintenance |
|---|---|---|
| all | 219 MB (113) | 34 MB |
| without match counts | 218 MB (110) | 34 MB |
| without warm-up | 195 MB (88) | 15 MB |
| without both | 187 MB (81) | 14 MB |

With the warm-up limit (`LibraryHost.WarmUpBytes`, 16 MB, a (C) choice of the spec) set otherwise in a scratch build:
16 MB 217 MB, **8 MB 202 and 204 MB** (inside the budget: +14 to +16 over 188), 4 MB 206 MB. The limit is 8 MB
since then; the merged code (`4c49150`) measures **205 MB** (102 private) after 60 and 90 s, and 299 ms cold and 228 ms warm to
the first grid paint. The working set peaks at 496 MB (M1b: 446 MB).

## M1 search budgets, run again

On the library without tags: the first page of `type:image width:>1000` passes (0.2–15 ms). The full id list of All was
149–214 ms warm, over 200 ms in some sorts; M1b's own code, run the same hour, gave 155–218 ms, so this is the container
and not M2a.

## Open

- The far end with 50,000 matches (bead ts-uee.28).
- **Windows:** start-up, idle memory and every timing here are Linux numbers; the NativeAOT build has to be measured on the
  user's PC.
  One timing is measured there (2026-12-28, 16 cores, 5e637c1): a tag added to 10,000 files 859 ms (worst 1,565 of 9),
  undone 847 ms (worst 1,058); budget 1 s.

---

# M2b benchmarks: folders, smart folders and export

Budgets on 500,000 files with 2,000 folders and 600,000 memberships. Measured on 2026-12-23 on the code of `edfa641` with
the benchmarks of `ts-uee.48` (test code only on top), on the same machine as above (a Linux cloud container, not the
target PC), .NET SDK 10.0.405, Release, nothing else building.

## Summary

| Measure | Budget | Result (median) | |
|---|---|---|---|
| First page, folder with 20,000 files below it (40 subfolders), sets loaded | < 30 ms | 2.2–3.2 ms (all 8 sorts) | met |
| The same with two tags | < 30 ms | 4.8–5.8 ms (all 8 sorts) | met |
| The same, cold (nothing in memory): alone / with two tags | reported | 22 / 249 ms | |
| "My order", first page of a folder with 100,000 files | < 30 ms | 1.2 ms (with two tags 8.8 ms) | met |
| 10,000 files added to a folder; undone | < 1 s | 78 ms; 37 ms | met |
| A tag renamed that 200 smart folders name; undone | < 200 ms | 6 ms (worst 63 ms); 1.3 ms | met |
| A folder with 50 folders and 50,000 memberships deleted; undone | < 2 s | 0.30 s; 0.56 s | met |
| Import of 2,000 small text files into a folder against without one | at most 10 % slower | 9.5, 8.5, 6.7 % (3 runs of 15 pairs) | met, little room |
| Export of 100,000 files planned: `{name}` / a tag pattern with text files | < 10 s | 1.1 s / 5.0 s | met |
| Idle memory growth from the tree of 2,000 folders | < 5 MB | **about +8 MB** | **missed** |

## Method

- **Library:** the tagged library above plus `SyntheticFolders`: `big` (100,000 files, its own order shuffled), `below`
  (40 folders with 500 different files each), `removed` (49 folders, 50,000 memberships), `empty`, and 1,906 more folders
  (40 at the top, the rest below them) sharing 430,000 memberships. 70 s to generate.
- **Data benchmarks:** `FolderBudgetTests`, one warming run and then the median of 9 for searches (first page, 512 ids,
  All view); 5 for cold (database pages dropped, a new index); 9 for adding, renaming and deleting; 3 for planning.
- **Import:** `FolderImportBudgetTests`, 2,000 text files into a fresh library, with and without the target `Pictures/2026`,
  in turns; the median of 15 each. Text files make the import itself as small as it gets, so this is the worst case of
  the ratio. Runs of 7 pairs gave 6.3 % and 12.6 %: a run varies by ±15 %.
- **App:** NativeAOT `linux-x64` on Xvfb, `VmRSS` 90 s after start, library without tags.

```bash
dotnet test tests/Curio.Data.Tests -c Release --filter "Category=Performance&FullyQualifiedName~Folder" --logger "console;verbosity=detailed"
dotnet publish src/Curio.App -c Release -r linux-x64 -o /tmp/curio-aot
CURIO_BENCH_FOLDERS=1 CURIO_BENCH_APP=/tmp/curio-aot/Curio dotnet test tests/Curio.App.Tests -c Release \
  --filter "FullyQualifiedName~Idle_working_set" --logger "console;verbosity=detailed"
```

## Causes and limits

- **Import, little room:** putting a file into a two-level folder costs about 50 µs inside the commit (measured apart:
  47–70 µs): a lookup per level and the insert, each command prepared again for every file. A whole text-file import is
  about 0.5 ms.
- **Cold with two tags:** nearly all of it is reading the file sets of the two tags (200,000 and 150,000 files) from disk,
  as for a tag search (first use of a large tag above).
- **Idle memory** (`VmRSS`, MB):

  | Library | Runs | Median |
  |---|---|---|
  | no folders | 192, 196, 189, 196, 188 | 192 |
  | 2,000 folders, no memberships | 204, 197, 200 | 200 |
  | 2,000 folders, 600,000 memberships | 202, 193, 201, 204 | 201.5 |

  The memberships add nothing. The tree itself is 780 KB (managed heap, `Memory_of_the_folder_tree`), and the sidebar makes
  rows only for visible folders (44 top-level here), so **what the other megabytes are is not established**. Runs of the
  same build spread over 8–11 MB, so the difference of 8–9 MB is only roughly known. No fix was made. The 150 MB idle
  budget of the app is missed on Linux with or without folders (see `m1-library.md`).
- **Windows:** every number here is a Linux number.
