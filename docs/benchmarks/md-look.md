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

## MD-b: Silver Palace

Before is 0ad18a4 (Curio before the theme's plan), now is d950e72. Release build, the same Linux cloud container
(4 cores), three runs each, turn about, nothing else running. The app's numbers are of the NativeAOT `linux-x64` publish
on a 1280 x 800 virtual screen with software drawing; `CURIO_BENCH_THEME` picks the theme. Each cell has the three runs.
Steps are averages.

| | Before | Curio now | Silver Palace | Limit |
|---|---|---|---|---|
| Grid, layout only, one page | 3.36 / 3.20 / 3.12 ms | 3.66 / 3.73 / 3.50 ms | (no theme) | 16 ms |
| Grid, layout only, one wheel step | 0.39 / 0.38 / 0.57 ms | 0.56 / 0.41 / 0.56 ms | (no theme) | 8 ms |
| Thumbnails, one page | 4.49 / 4.50 / 4.32 ms | 5.17 / 4.99 / 4.57 ms | 4.41 / 4.35 / 4.38 ms | 16 ms |
| Thumbnails, one wheel step | 1.77 / 0.84 / 0.68 ms | 0.90 / 0.86 / 1.71 ms | 0.90 / 0.94 / 0.88 ms | 8 ms |
| All selected, one page | not measured | 5.55 / 5.84 / 4.64 ms | 8.74 / 8.53 / 8.89 ms | 16 ms |
| All selected, one wheel step | not measured | 1.01 / 1.00 / 1.89 ms | 2.99 / 2.51 / 2.48 ms | 8 ms |
| Playing tiles, one page | 3.85 / 3.01 / 2.85 ms | 3.29 / 3.24 / 3.21 ms | 2.84 / 3.25 / 3.89 ms | 16 ms |
| Playing tiles, one wheel step | 1.63 / 1.26 / 1.21 ms | 1.71 / 1.28 / 1.39 ms | 1.33 / 1.26 / 1.46 ms | 8 ms |
| Tiles starting to play, one page | 11.68 / 11.40 / 11.07 ms | 12.20 / 12.43 / 10.81 ms | 15.58 / 11.09 / 11.21 ms | 16 ms |
| Tiles starting to play, one wheel step | 2.35 / 2.26 / 2.10 ms | 2.62 / 2.40 / 2.62 ms | 2.46 / 2.41 / 2.25 ms | 8 ms |
| App start to first pictures, cold files, median of 5 | 327 / 336 / 375 ms | 345 / 343 / 387 ms | 478 / 488 / 504 ms | 1 s |
| App start to first pictures, warm files, median of 5 | 268 / 254 / 270 ms | 282 / 274 / 276 ms | 382 / 383 / 427 ms | 1 s |
| Idle memory, 90 s after start | 199 / 200 / 199 MB | 203 / 198 / 200 MB | 205 / 206 / 205 MB | Curio 5 MB over before, Silver Palace 25 MB over Curio |
| Linux app without symbols | 71.48 MiB | 72.71 MiB | (the same app) | 3 MiB more than before |

- All the plan's limits are met. Silver Palace takes about 6 MB more idle memory than Curio. Its pictures were at 100 %
  scaling; at 200 % they are decoded four times as large, which was not measured.
- Silver Palace starts about 100 to 140 ms later than Curio.
- The first run of Silver Palace's page of starting tiles was close to the limit (15.58 ms, 95th percentile 24.5 ms); the
  two others took as long as Curio.
- The idle memory test still fails against its own 150 MB limit, before and after alike (ts-ahp.38).
- The layout without tiles of a theme is the same code in both themes.

## MD-b: Endfield

At fffe50c (version set to 0.3.0), 2026-12-29 and 30. Release build, the same Linux cloud container (4 cores), three runs
each, one after another, Curio and Endfield turn about. Method as for Silver Palace above: the grid's numbers are headless
UI-thread time, the app's are of the NativeAOT `linux-x64` publish on a 1280 x 800 virtual screen with software drawing
(`CURIO_BENCH_THEME` picks the theme). Endfield was measured with Google Sans, without the downloaded font. Each cell has
the three runs; steps are averages.

| | Curio | Endfield | Limit |
|---|---|---|---|
| Thumbnails, one page | 5.87 / 6.79 / 6.47 ms | 6.52 / 6.63 / 7.05 ms | 16 ms |
| Thumbnails, one wheel step | 1.42 / 1.77 / 1.82 ms | 1.39 / 1.75 / 1.73 ms | 8 ms |
| All selected, one page | 7.11 / 7.44 / 7.09 ms | 7.48 / 7.55 / 7.93 ms | 16 ms |
| All selected, one wheel step | 1.43 / 1.49 / 2.07 ms | 1.91 / 2.28 / 2.42 ms | 8 ms |
| Playing tiles, one page | 3.44 / 3.52 / 4.06 ms | 3.23 / 3.55 / 4.06 ms | 16 ms |
| Playing tiles, one wheel step | 1.43 / 1.45 / 1.39 ms | 0.96 / 1.00 / 1.22 ms | 8 ms |
| Tiles starting to play, one page | 12.58 / 13.20 / 15.85 ms | 12.38 / 13.11 / 12.36 ms | 16 ms |
| Tiles starting to play, one wheel step | 2.67 / 3.05 / 3.31 ms | 2.61 / 2.70 / 3.09 ms | 8 ms |
| **App start to first pictures, cold files, median of 5** | 375 / 364 / 358 ms | **996 / 1007 / 1058 ms** | 1 s |
| App start to first pictures, warm files, median of 5 | 283 / 282 / 292 ms | 943 / 927 / 976 ms | 1 s |
| Idle memory, 90 s after start | 203 / 194 / 194 MB | 201 / 201 / 200 MB | Endfield 25 MB over Curio |

Grid, layout only (the same code in every theme): 4.56 / 4.88 / 4.76 ms a page (16), 0.62 / 0.62 / 1.04 ms a wheel
step (8). Silver Palace, in the same runs, met every limit but once: 16.25 ms for a page with all selected in the second
run (10.56 and 11.63 in the others).

**Size of the published Linux app**, without symbols:

| Build | Size | |
|---|---|---|
| 0ad18a4, before Silver Palace | 71.48 MiB | |
| 174fcbc, 0.2.0 | 73.41 MiB | Silver Palace and what else came with it: 1.93 MiB |
| 0.3.0 | 75.03 MiB | Endfield: 1.62 MiB |

- **Missed: the start.** Endfield takes about 650 ms longer to start than Curio, and with cold files it is at the limit of
  1 s (two of three runs just under or over it, one at 1.06 s). The same shows headless with a JIT build: 916 to 989 ms
  for a warm open against 184 to 217 ms. A sampled trace of that test put 4.9 s of the UI thread's 9.7 s (six opens) into
  `SKCanvas.DrawRect` of `Themes/Endfield/PageGlows.cs`, the page's dithered gradient and glows. It is the software
  drawing of this container that pays it; on a graphics card it should be far cheaper, which was not measured (B-25: fixed, see below).
- **Missed: the size.** Both game themes add 3.55 MiB; the plan allowed 3 (B-24).
- Idle memory is met: Endfield 7 MB over Curio (medians). The test's own limit of 150 MB fails for both (ts-ahp.38).
- All grid limits are met. The grid tests draw the grid alone, so the page's gradient is not in them.

### Endfield after the start and size fixes

2026-12-30, the same container and method, Curio and Endfield turn about in one session, nothing else running. Each cell
has the three runs (median of 5 starts each). "Before" is 280d297.

| | Curio | Endfield before | Endfield now | Limit |
|---|---|---|---|---|
| App start to first pictures, cold files | 375 / 367 / 402 ms | 996 / 1007 / 1058 ms | 457 / 452 / 447 ms | 1 s |
| App start to first pictures, warm files | 294 / 276 / 296 ms | 943 / 927 / 976 ms | 387 / 395 / 358 ms | 1 s |

- **Why it was slow.** A start paints the page five times (the whole window, then what changes over it), about 2.9 million
  pixels, and Skia's software drawing shaded five dithered gradients for each: 215 ms for the whole window at 1280 x 800,
  650 ms in all.
- **Now,** where the processor draws, `SoftwarePage` composes the page once for its size and colours as a grid of points
  8 apart (3 ms) and blends between them with the dither, only where it paints: under 10 ms for the whole window. It holds
  the grid, 0.5 MB at 1920 x 1080 and at most 1.5 MB. A graphics card draws the gradients as before (not measured here).
- **The picture,** against the gradients drawn at each pixel (dark and light, page and start page, 100, 125 and 150 %):
  with the dither averaged out over 8 x 8 pixels, at most 0.84 of a level apart in any channel.
- **Tried:** the grid as a half-float image drawn enlarged by Skia. It took 85 ms per million pixels blended and 28 ms
  taking the nearest point, too slow for five paints.

**Size of the published Linux app,** without `.dbg` and `.pdb`: 74.83 MiB (before: 75.03). Endfield 1.42 MiB, both game
themes 3.35 MiB, limit 3 (B-24). The height lines' picture went from 328 to 111 KB (16 levels of opacity, at most 8 of 255
from before), Google Sans' four files lost 26 KB (kerning tables packed, the same kerning).

