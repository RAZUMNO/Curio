# M2a tag benchmarks

Budgets from the M2 spec (`2026-12-21-m2-tags-organization-design.md` §11) on 500,000 files, 100,000 tags and 15 million
tag rows. Measured on 2026-12-22 on the code of `4ca2704` with the benchmarks of `ts-uee.22` (test code only on top).

## Summary

| Measure | Budget | Result (median) | |
|---|---|---|---|
| First page, common tag + rare `width:` condition | < 40 ms | 16–25 ms (all 8 sorts) | met |
| First page, three common tags; common + medium + rare; parent of 200 children + two tags; two parents + one tag | < 30 ms | 0.3–5 ms (all 8 sorts) | met |
| Far end, 1,000 and 10,000 matches | < 30 ms | 0.9–1.2 ms; 15–21 ms | met |
| Far end, **50,000 matches** | < 30 ms | **36–53 ms** (3 runs) | **missed** |
| Far end, 60,000 and 100,000 matches | < 100 ms | 43–60 ms | met |
| Suggestions per keystroke: **`b`, `bl`, `blu`** | < 10 ms | **17–20, 11–13, 12–15 ms** | **missed** |
| Suggestions: `blue`, `少女` | < 10 ms | 8.7–10.1 ms; 0.3–1.0 ms | `blue` at the limit |
| One tag added to 10,000 files; undone | < 1 s | 602 ms; 535–545 ms (worst run 1.16 s) | met |
| Library built by the generator | < 3 min | 70–73 s | met |
| Migration 0004, 500,000 files | < 5 s | 1.79 s | met |
| Idle memory: **at most 20 MB over M1b** | 188 MB (M1b) | **219 MB** (215–232, 3 runs) | **missed (+31 MB)** |
| Cold start to first grid paint | < 1.0 s | 338 ms | met |

**This is not the target machine:** a 4-core Linux cloud container (Intel Xeon @ 2.30 GHz, Ubuntu 24.04, kernel 6.18,
container disk), .NET SDK 10.0.405, Release, one benchmark at a time. Timings vary by about ±30% between runs.

## Method

- **Library:** the M1 synthetic library (`SyntheticLibrary.cs`) with `tags: true` (`SyntheticTags`): every file has exactly
  30 tags; 10% are rated; named tags of fixed size (`common1` 200,000, `common2` 150,000, `common3` 125,000, `mid`
  100,000, `medium` 20,000, `rare` 300, `everywhere` 500,000, `spreadN` at random and `farN` on the oldest N files); a
  parent of 200 children and one of 20; the rest skewed (Zipf-Mandelbrot), the most used on 119,954 files. `library.db` is
  **1,084 MB** (616 MB without tags). Generated names lean towards `b` (about 1 in 6 starts with it), which is hard on the
  short prefixes; the table below gives the counts.
- **Search and suggestions:** `TagBudgetTests` (`Category=Performance`), sets loaded, one warming run, then the median of 9,
  All view; the far end is measured newest first. A keystroke is what the tag box does: the suggestion list and, when no tag
  has that name, the search for a close one.
- **App:** as in `m1-library.md` (NativeAOT `linux-x64` on Xvfb, `VmRSS` 90 s after start), with `CURIO_BENCH_TAGS=1` for
  the tagged library. M1b (`539a8ec`) was built and measured again the same day.

```bash
dotnet test tests/Curio.Data.Tests -c Release --filter "FullyQualifiedName~TagBudget" --logger "console;verbosity=detailed"
dotnet publish src/Curio.App -c Release -r linux-x64 -o /tmp/curio-aot
CURIO_BENCH_TAGS=1 CURIO_BENCH_APP=/tmp/curio-aot/Curio.App dotnet test tests/Curio.App.Tests -c Release \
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

| Typed | Names that start so | List | Whole keystroke |
|---|---|---|---|
| `b` | 17,458 | 17 ms | 17 ms |
| `bl` | 12,470 | 11 ms | 11 ms |
| `blu` | 7,482 | 7.6 ms | 15 ms |
| `blue` | 2,494 | 2.3 ms | 8.7 ms |
| `少女` | 250 | 0.4 ms | 0.5 ms |

The list's time grows with the names that start with the text (all are sorted by file count). From three characters, a text
that no tag is named adds the search for a close name (`TagSuggest.ClosestAsync`, about 6–7 ms: it compares all names of
about that length).

## Reported, no budget

| Measure | Median |
|---|---|
| `mid width:99999` (common tag, nothing matches) | 16–24 ms |
| First use of a tag, cold disk: 50,000 files / 500,000 files | 14–19 ms / 115–142 ms |
| First search after one tag was added to `common1` (200,000 files) | 47–49 ms |
| Merge a tag of 200,000 files into one of 150,000 / undo | 2.7–2.9 s / 5.4–6.7 s |
| Delete a tag of 200,000 files / undo | 2.3–2.4 s / 4.9 s |
| Ids of the Tags page, 100,000 tags: by name / by last use | 12 ms / 72–140 ms |
| 1,000 files to the Trash (one by one): tagged / same code without tags | 1.13–1.27 s / 0.68 s |
| Restoring them: tagged / without tags | 1.06–1.10 s / 0.57 s |

## App: start-up and idle memory

Same day, same method. Times are medians of 5 starts.

| Build and library | Cold start / warm | Idle working set (private) |
|---|---|---|
| M1b, no tags | 292 / 230 ms | 192 MB (85) |
| M2a, no tags | 330 / 247 ms | 191 MB (85) |
| M2a, tagged | 338 / 272 ms | 232, 215, 219 MB (117, 108, 113) |
| M1b as recorded in `m1-library.md` | 287 / 259 ms | 188 MB (83) |

M2a adds nothing on a library without tags. With 15 million tag rows it adds 23–40 MB over today's M1b, nearly all private
memory. The start-up steps that are new are the index warm-up (up to 16 MB of sets) and the match counts; the split between
them was not measured.

## M1 search budgets, run again

On the library without tags: the first page of `type:image width:>1000` passes (0.2–15 ms). The full id list of All was
149–214 ms warm, over 200 ms in some sorts; M1b's own code, run the same hour, gave 155–218 ms, so this is the container
and not M2a.

## Open

- The three misses above: the 50,000 far end, short-prefix suggestions, idle memory with many tags.
- **Windows:** start-up, idle memory and every timing here are Linux numbers; the NativeAOT build has to be measured on the
  user's PC.
