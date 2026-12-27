# MD-a: the new look, measurements

## The sidebar's numbers and covers (ts-8lt.7)

`LibraryCountsBenchmark` (Data, `Category=Performance`), on the folder benchmarks' library: 500,000 files (5% in the
Trash), 2,000 folders, 600,000 memberships, which is twice the folders and a fifth more memberships than the budget names.
Release build, Linux cloud container, 4 cores, database pages warm, median (worst) of 9, at commit b5b4146 plus this change.

| Reading | Median | Worst | Budget |
|---|---|---|---|
| The four places | 19 ms | 20 ms | 50 ms |
| All folders, with subfolders | 116 ms | 137 ms | 200 ms |
| All folders, without | 58 ms | 67 ms | 200 ms |
| 30 covers, with subfolders (the largest folders) | 37 ms | 44 ms | none |
| 30 covers, without | 26 ms | 28 ms | none |

Another run gave 93 ms for all folders with subfolders. A Debug build gave 196 ms: the budget is meant for Release.
No index was needed, so there is no `0008_counts.sql`.

- The memberships are stepped with the SQLite API directly. Through `SqliteDataReader` the same reading took 180 to
  220 ms, of which about 160 ms were the rows and about 10 ms the sets.
- A cover is read from the folder's rows up to 5,000 of them, and above that by walking the files newest first until one
  is in the folder. Reading the rows alone took 300 ms for the 30 covers. The walk is slow only for a large folder whose
  files are all old, where it passes every newer file.
- Smart folders are not in the table: each costs what reading its whole search result costs.

## The writer's update hook on a large write (ts-8lt.7)

`WriteHookBenchmark`: one statement updates 100,000 tags, which the hook does not count. Release build, same container,
median of 9. "Allocated" is on the writer's thread during the statement. Two runs each.

| `OnRow` | Median | Allocated |
|---|---|---|
| Reads the table's name as a string (before) | 23 and 25 ms | 3,200,240 bytes |
| Compares the name's bytes (now) | 21 and 21 ms | 240 bytes |


## The whole app, before and after (ts-8lt.19)

Before is ab96bea, after is e21c2df. Release build, the same Linux cloud container (4 cores), three runs each, one after
another; method and library as in [m1-library.md](m1-library.md). Each cell has the three runs.

| | Before | After | Limit |
|---|---|---|---|
| Grid, one page (800 px), layout only | 7.52 / 7.74 / 7.56 ms | 3.15 / 2.94 / 3.09 ms | 16 ms |
| Grid, one wheel step (120 px), layout only | 1.59 / 1.04 / 1.25 ms | 0.39 / 0.32 / 0.37 ms | 8 ms |
| Grid with thumbnails, one page | 3.02 / 3.38 / 3.03 ms | 4.60 / 4.08 / 4.35 ms | 16 ms |
| Grid with thumbnails, one wheel step | 0.70 / 0.62 / 1.12 ms | 1.03 / 1.36 / 1.01 ms | 8 ms |
| Grid with playing tiles, one page, average | 2.11 / 2.33 / 2.18 ms | 3.28 / 3.09 / 3.48 ms | 16 ms |
| App start to first pictures, cold files, median of 5 | 344 / 292 / 314 ms | 324 / 353 / 345 ms | 1 s |
| App start to first pictures, warm files, median of 5 | 246 / 236 / 250 ms | 252 / 289 / 295 ms | 1 s |
| Idle memory, 90 s after start | 196 / 195 / 201 MB | 197 / 197 / 196 MB | 5 MB more than before |
| Linux app without symbols | 71.8 MB | 71.5 MB | 3 MB more than before |

- A tile draws more than before, so a step with pictures costs about 1 ms more. The layout alone is cheaper.
- Starting takes about 30 to 45 ms longer with warm files; the counting for the header and the sidebar
  begins together with the first search. It was not measured how much of the difference is due to it.
- The idle memory test still fails against its own 150 MB limit, before and after alike (ts-ahp.38; 54 MB of it is
  this container's software renderer, Mesa with LLVM).
- `TagBudgetTests.First_page_with_every_match_at_the_far_end` misses its limit of 30 ms here on both versions alike
  (41 ms), so it is this machine and not the new look.

## Tag panel with 3,000 tags on 5,000 files (ts-8lt.12, ts-8lt.13)

`TagChipsPerformanceTests`, Release, three runs, UI thread.

| | |
|---|---|
| First chips on screen | 35 / 38 / 40 ms |
| Longest step while the rest fills in | 35 / 33 / 42 ms |
| Longest step of "Show 500 more" | 37 / 34 / 45 ms |
| One edit with 560 chips in a group | 6 / 8 / 7 ms |
| Another selection with 800 chips up | 41 to 89 ms |

Pauses of the garbage collector (up to about 320 ms in this test) are printed apart and are not in these numbers.

## The Tags page with 100,000 tags (ts-8lt.14)

`TagsPagePerformanceTests`, Release, the same container, three runs, a 1280 × 800 window. A step is the UI thread's layout and
putting in the rows read for it; the reading (on workers) and the headless software rendering are not counted.

| | Three runs | Limit |
|---|---|---|
| One page (800 px), average | 12.89 / 12.07 / 11.46 ms | 16 ms |
| One wheel step (120 px), average | 1.04 / 0.92 / 0.99 ms | 8 ms |

- A page step first took 20 to 23 ms. A plain `ListBox` empties a row that leaves the view, and its panel takes the row
  out of the window, so that every row coming into view was built anew. The list now keeps its rows and what is in them
  (`RowListBox`, on the grid's own panel).
- What is left of a page step is mostly moving some 20 rows: scrolling back and forth over rows already read took about
  13 ms with the full row and with an empty one alike (measured with the rendering counted).
