# M1 library benchmarks

Benchmarks for the M1 library core (spec `2026-12-10-m1-library-core-design.md`, Testing:
benchmarks), all trait `Category=Performance`. M1a (store and import) reports import
throughput and the near-match index; it sets no budget for either. The M1b items further down
have budgets and are measured in M1b (below).

## M1a results

Each benchmark ran 3 times on 2026-12-12. The import rows were measured at commit `9bc3f16`,
with the import test as it stands there. The index-load and scan rows were measured earlier,
at commit `811d8a2` plus the uncommitted Task 19 changes (the two benchmark tests and the
pixel-hash recompute); neither the import pipeline nor the index changed after that, so those
numbers still apply.

- **Build:** `Release` (`dotnet test -c Release`), .NET SDK 10.0.405, runtime 10.0.16,
  NetVips 3.2.0 with libvips 8.18.8 (NetVips.Native).
- **Machine:** a Linux cloud container, not the Windows 11 target. Intel Xeon @ 2.30 GHz,
  4 cores, 15 GiB RAM, no swap, Ubuntu 24.04.5 LTS, kernel 6.18.44. The library and its
  temp files were on the container's disk.
- **Load:** the import runs (`9bc3f16`) started at 1-minute load averages of 1.42, 3.19 and
  3.67; runs 2 and 3 started straight after the previous run, so they carry its load. For the
  earlier index runs (`811d8a2`), run 1 started at 0.77 and runs 2 and 3 at 3.5 and 3.9. The
  index-scan runs started at 3.0–3.2.

| Benchmark | Run 1 | Run 2 | Run 3 |
|---|---|---|---|
| Import, photo-like PNG 512×384 (200 files), at `9bc3f16` | 141.0 files/s | 136.6 files/s | 128.6 files/s |
| Import, small text file (200 files), at `9bc3f16` | 742.3 files/s | 754.1 files/s | 755.2 files/s |
| Near-match index load, 500,000 stored pHashes | 370 ms, 7.6 MB | 353 ms, 7.6 MB | 381 ms, 7.6 MB |
| Near-match scan at 500,000 entries (Task 10), per query | 0.59 ms | 0.42 ms | 0.79 ms |

### How each number is measured

- **Import throughput:** `tests/Curio.Data.Tests/ImportThroughputTests.cs`. It covers
  the whole import pipeline from source file to committed, renamed library file: free-space
  check, copy and hash, sniff, analysis (images only), the same-pixels and near-match checks,
  commit, rename. The Mark of the Web, Recycle Bin and free-space services are fakes, and no
  original is deleted. All 200 files of a kind are queued at once (`Task.WhenAll`), so the
  pipeline's own throttles set the parallelism: 2 disk slots, and one CPU slot per core for
  analysis. Only the imports are timed; generating the test images is not. The PNGs are the
  1/f-noise photo stand-ins of `PipelineFixture.Photoish` (seeds 1–200) blended with a random
  8x8 block pattern, so no two are near matches and all 200 are imported (the test asserts
  `Imported` for every file). Historical note: an earlier version of the test used the noise alone;
  11 of 200 files were held as near matches, and it measured 171–198 PNG files/s. The blended
  images are a heavier decode, so the lower rate is the workload change, not load (the same
  comparison back to back under equal load gave about 129–151 against 188–209 files/s).
  Command: `dotnet test tests/Curio.Data.Tests -c Release --filter "Category=Performance&FullyQualifiedName~ImportThroughput" --logger "console;verbosity=detailed"`.
- **Near-match index load:** `tests/Curio.Data.Tests/NearMatchIndexLoadTests.cs`. It
  fills a library with 500,000 stored files, each with a random pHash and its `in_library`
  SHA-256 row. Then it times `NearMatchIndex.GetAsync` on a fresh index, which streams
  `KnownHashesRepository.LoadPHashes` from SQLite into a `HammingIndex`. The size is the
  index's own `ApproxBytes`: 16 bytes per stored-file entry. Same command with
  `FullyQualifiedName~NearMatchIndexLoad`.
- **Near-match scan:** `HammingIndexTests.Scans_500k_quickly` (Task 10,
  `tests/Curio.Core.Tests`). It averages 20 `FindNearest` queries (distance ≤ 8) over
  500,000 file entries and asserts < 5 ms per query and ≤ 9 MB. It reports through xunit
  diagnostic messages, so add `-- xUnit.DiagnosticMessages=true` to see them. Command:
  `dotnet test tests/Curio.Core.Tests -c Release --filter "Category=Performance&FullyQualifiedName~Scans_500k_quickly" -- xUnit.DiagnosticMessages=true`.
  It prints `HammingIndex 500k scan: 0.59 ms, 7.6 MB` (runs 2 and 3: 0.42 ms and 0.79 ms; size 7.6 MB each). Its companion
  test with 400,000 files plus 100,000 hash-only entries (purged files) reported
  `ApproxBytes 19.4 MB, measured 19.4 MB` in all three runs.

### What the numbers show

- **Images:** about 130–140 files/s for 512×384 PNGs on 4 cores, about a fifth of the
  small-file rate. The analysis decodes each image twice, once for the pixel hash and once
  for the pHash, which is probably most of the gap; we did not profile it. Real photos are
  larger (12–50 MP JPEGs), so expect far fewer files per second. The pHash decode uses
  libvips' shrink-on-load thumbnailer; the pixel hash always decodes at full size.
- **Small files:** about 740–755 files/s. This is the cost of the pipeline itself: copy,
  hash, sniff, one write transaction per commit batch, rename. There is no analysis.
- **Index load:** a 500,000-file library loads its near-match index in under 0.4 s, in the
  background when an import starts (spec §6.2). The index takes 7.6 MB, which matches the
  spec's estimate of about 8 MB.
- **Index scan:** under 1 ms per query, against the 5 ms budget, so near-match lookups do not
  limit import speed.

## M1b benchmarks

Budgets from the M1 spec (Testing: benchmarks), on a synthetic library of 500,000 files. Measured on 2026-12-22 on the code
of commit `perf(ts-ahp.27)` (run from a working tree on top of `6930c31`).

### Summary

| Budget | Result | |
|---|---|---|
| First page of `type:image width:>1000` < 30 ms | warm median 0.24–17 ms, cold ≤ 23 ms (24 view and sort cases) | met |
| Full id list of All < 200 ms | warm median 143–153 ms; cold 149–457 ms (8 sorts) | met warm; a cold miss of up to 457 ms (under Open) |
| Cold start to first grid paint < 1.0 s, backup due | NativeAOT app: median 287 ms, worst 350 ms | met |
| Idle RAM, playback off, < 150 MB | NativeAOT app: **188 MB** | **missed on Linux** (below) |
| Preview frame memory ≤ 64 MB | 64.0 MB at most, 3840×2160 full of animations | met |
| Import throughput | reported below | no budget |

**This is not the target machine.** It is a 4-core Linux cloud container (Intel Xeon @ 2.10–2.30 GHz, 15 GiB RAM, Ubuntu
24.04, container disk), not the user's Windows 11 PC. Release builds, .NET SDK 10.0.405, one benchmark at a time on an
otherwise idle container (1-minute load average about 0.4–2 at the start of runs).

### Method

- **Library:** `tests/Curio.Data.Tests/Performance/SyntheticLibrary.cs` writes the rows directly: 62% JPEG, 20% PNG, 6%
  WebP, 4% GIF, 8% video; 30% Inbox, 65% Archived, 5% Trash; one name and two or three known hashes per file; `t256`
  thumbnails for the first 200 files of the default Inbox and All views; one backup two days old. 34–59 s to generate.
  `library.db` is 616 MB. The indexes are built after the rows, so they are compact; a library filled by imports would be
  somewhat larger and slower when cold.
- **Cold** means the databases' pages were dropped from the OS cache (`posix_fadvise`) before the run; the virtual disk's
  host may still cache them. **Warm** is the same again. Search cases: median and worst of 7 warm runs, one cold run.
- **App:** the real app (published with `dotnet publish -r linux-x64`, NativeAOT) on a virtual X server (Xvfb, 1280×800),
  opening the library as its last one. The thumbnails are magenta, and the test reads the screen: the time is from process
  start until the screen stopped gaining magenta. Memory is `VmRSS` from `/proc`.
- **Commands** (the performance tests are not in the CI gate; run one project at a time):

  ```bash
  dotnet test tests/Curio.Data.Tests -c Release --filter "Category=Performance" --logger "console;verbosity=detailed"
  dotnet publish src/Curio.App -c Release -r linux-x64 -o /tmp/curio-aot
  CURIO_BENCH_APP=/tmp/curio-aot/Curio.App dotnet test tests/Curio.App.Tests -c Release --filter "Category=Performance" --logger "console;verbosity=detailed"
  ```

  Without `CURIO_BENCH_APP` (or without Xvfb) the two benchmarks of the built app are skipped.

### Search

First page (first 512 ids) of `type:image width:>1000`, warm median, ms (descending / ascending):

| View | Imported | Size | Resolution | Duration |
|---|---|---|---|---|
| Inbox | 0.36 / 0.49 | 0.44 / 0.37 | 0.34 / 6.4 | 1.3 / 0.41 |
| All | 0.26 / 0.36 | 0.33 / 0.34 | 0.40 / 16.7 | 2.5 / 0.25 |
| Trash | 0.38 / 0.40 | 0.37 / 0.26 | 0.24 / 0.89 | 0.37 / 0.27 |

Full id list, warm median, ms:

| View (rows) | Range over the 4 sorts × 2 directions | Cold |
|---|---|---|
| Inbox (150,588) | 48–51 | 50–164 |
| All (475,226) | 143–153 | 149–457 |
| Trash (24,774) | 8–12 | 9–29 |

Queries without a budget (All view, sorts Imported desc, Size asc, Duration desc; warm medians; "first" is the first page):

| Query | Rows | First page | Full list | Cold |
|---|---|---|---|---|
| `width:>100000` | 0 | 17–22 ms | same | 24–340 ms |
| `type:video width:>100000` | 0 | 26–29 ms | same | 33–320 ms |
| `name:zzzqqqxx` (3+ letters, no match) | 0 | 0.1 ms | same | 2–4 ms |
| `name:q`, `name:qz` (1–2 letters, scans 500,000 names) | 0 | 33–35 ms | same | 260–340 ms |
| `name:holiday` | 25,181 | 47–56 ms | 110–125 ms | 0.7–1.1 s |
| `name:be` | 25,287 | 61–68 ms | 140–155 ms | 0.8–1.1 s |
| `name:IMG` (most names) | 316,912 | 171–234 ms | **2.4–2.9 s** | 3.3–3.8 s |
| `-name:IMG` | 158,314 | 105–208 ms | **0.8–1.4 s** | 1.5–1.9 s |
| `size:>1mb` | 168,891 | 0.2–0.3 ms | 69–92 ms | 0.4 s |
| `type:video duration:<10s` | 178 | 25–48 ms | same | 36–360 ms |
| bare word, `md5:` (no match) | 0 | < 0.2 ms | same | 1–2 ms |

A name that most files have is the slow case: every chunk of 32,768 ids matches and sorts the whole list again. The first
page still arrives in about 0.2 s; the count keeps growing for some seconds.

### Cold start

Built app, start of the process to a screen full of thumbnails, 5 runs each:

| Build | Cold file cache: median / worst | Warm: median / worst |
|---|---|---|
| NativeAOT (what ships) | 287 / 350 ms | 259 / 276 ms |
| JIT (`Curio.App.dll`, for comparison) | **1,531 / 1,633 ms** | **1,665 / 1,717 ms** |

In the test process (headless window, JIT, 24 tiles): first open in the process 791, 850 and 968 ms (3 processes), later
opens median 182–216 ms. The due backup is not made before the paint; its file appears about 15 s after it, after the start
delay of 5 s and `quick_check`.

What opening costs on 500,000 files, and when:

| Step | When | Cold | Warm median |
|---|---|---|---|
| Files-folder probe | at open, **before** the first paint | 5 ms | 0.8 ms |
| (the same before this task's fix) | | 2,887 ms | 1,938 ms |
| `quick_check` | maintenance, 5 s **after** the first paint | 8.5 s | 3.4 s |
| Daily backup | maintenance, after `quick_check` | 1.9 s | 1.5 s |

The start-up library check ends with a second `quick_check`, so it runs twice after each open.

### Idle memory

Built app, library page open, playback off:

| After start | NativeAOT | JIT |
|---|---|---|
| 4 s (before maintenance) | 179 MB | 236 MB |
| 10 s (maintenance running) | 363 MB | 241 MB |
| 60 and 90 s (idle) | **188 MB** (83 MB private, 105 MB mapped files), peak 446 MB | **256 MB** (103 / 126 MB), peak 505 MB |

Before this task's fix the NativeAOT app stayed at about 450 MB after maintenance.

The 150 MB budget is missed by 38 MB in this container. The largest parts of the 188 MB: anonymous memory 58 MB, libLLVM
43 MB and libgallium 9 MB (Mesa's software OpenGL, which Avalonia uses on a Linux X server without a GPU), the app's own
executable 29 MB, the native heap 15 MB, libvips 10 MB. Windows loads no Mesa or LLVM, but has its own system libraries and
graphics stack, so this number says nothing certain about it: **the Windows working set has to be measured on the user's
PC** (M1 smoke checklist). Not fixed here.

### Preview frames

`IdleMemoryTests.Preview_frames_of_a_full_viewport`: a 3840×2160 headless grid of animations with 256×256 loops. The player's
decoded frames reached 64.0 MB and never more (`PreviewPlayer.DecodedBytes`, the Task 23 accounting; it counts frame
buffers, not the encoded loops).

### Scrolling over playing tiles

`GridPerformanceTests`, `Release`, the 4-core Linux container, measured before and after loops started being read during a
scroll (ts-8lt.32), 3 runs each. Other work loaded the machine: the 1-minute load average was 8–14 for the runs before and
3.5–8 for the runs after. A 1280×800 headless grid of videos with 256×192 loops of 10 frames.

- `Scroll_step_over_playing_tiles_stays_under_budget`: all 35 tiles in view play at the start; the offset goes back and
  forth by one step for 200 steps of 16 ms, each ticking the player.
- `Scroll_step_with_tiles_starting_stays_under_budget`: the grid scrolls on into new tiles, in frames of 16 ms, a wheel
  notch every 6 frames (1,200 px/s; 100 steps) or a page every 31 frames (30 steps), the player ticking every 100 ms. A
  step's time is the sum over all its frames, so it has the reading, buffers and first frames of the tiles that came in.

UI thread per step, ms (averages of the 3 runs). Budgets: 8 ms per wheel step, 16 ms per page step.

| Scroll | Keep playing | Before | After | Loops read, before → after |
|---|---|---|---|---|
| Back and forth, 120 px | on | 1.03 / 1.12 / 1.14 | 0.99 / 1.08 / 1.03 | — |
| Back and forth, 120 px | off | 0.94 / 0.81 / 0.92 | 0.75 / 0.85 / 0.88 | — |
| Back and forth, 800 px | on | 4.16 / 4.53 / 6.54 | 3.00 / 4.27 / 3.60 | — |
| Back and forth, 800 px | off | 2.38 / 2.09 / 2.33 | 2.09 / 2.15 / 2.12 | — |
| On into new tiles, 120 px (8) | on | 0.91 / 1.19 / 1.05 | 2.32 / 2.25 / 2.20 | 0 → 395 |
| On into new tiles, 800 px (16) | on | 10.68 / 12.32 / 10.82 | 9.35 / 10.51 / 10.38 | 791 → 791 |

- A steady wheel scroll used to start nothing. Now the tiles start while it moves, for about 1.2 ms more per step. The
  worst single frame of the wheel runs was 2.6–5.8 ms.
- A page every half second rested long enough to start loops before too, so it costs what it did. Its worst single frame
  was 6.7–18 ms after (19–25 ms before).
- **Not in these numbers: drawing.** The headless platform renders in software (8–11 ms per step here, with anything
  playing or not). The app draws with the GPU, so smoothness is checked on the user's PC (Windows smoke checklist).
- **Stills first, in view only.** During a steady scroll the rows realized beyond the view load stills all the time. With
  every still holding the loops back, a probe with stills that take 150 ms to read showed 0.4 of 33 tiles playing
  (88% of the asks held) although 31 of them had their pictures.
- **No cache of encoded loops.** Reading a stored loop from `thumbs.db` and opening its decoder took 0.37 ms at p50 and
  1.6 ms at p95 (100 loops of about 375 KB), so a tile scrolled back to is read again.

### Import throughput

3 runs (`ImportThroughputTests`), files per second:

| Input (200 files a run) | M1a | M1b |
|---|---|---|
| PNG 512×384 | 129–141 | 83–99 |
| Small text file | 742–755 | 617–714 |
| MP4, 2 s test clip (2 KB), 100 copies | – | 70–109 |
| WebM test clip (1.5 KB), 100 copies | – | 114–153 |

Images now also get their `t256` thumbnail from the analysis read, which is a likely part of the difference; it was not
profiled. The video clips are tiny and all show the same picture, so all but the first are held as near matches (probe,
frame grab, thumbnail, pHash and staging, without the rename). Real videos are far larger and will be much slower.

### Changes made by this task

Each was a measured miss or its direct cause.

1. **Files-folder probe** (`FilesRootProbe.Sample`): it numbered every row to take 16 of them (1.9–2.9 s at every open,
   before the first paint). It now seeks the 16 rows by id.
2. **Sort indexes** (`0002_search.sql`, amended in place since M1b is unreleased): the columns that predicates test are
   behind each sort key, so rejected files are not fetched from the table. First page of `type:image width:>1000` went from
   up to 98 ms warm (1.2 s cold) to at most 17 ms (23 ms cold); queries that match nothing from 0.6–0.8 s to about 20 ms.
   Cost: `library.db` grows from about 500 to 616 MB at 500,000 files. A size term no longer draws SQLite to the size index
   under another sort (it then sorted every match for each chunk). A library created by a development build before this
   change keeps the old indexes.
3. **Chunk seek** (`SearchEngine.BuildStatement`): rows with the same sort key as the last one are sought by id. Files
   without a duration are one run of 92% of the library, which every chunk read again: All sorted by duration took
   279–315 ms, now 143–147 ms.
4. **Memory after start-up maintenance:** the check reads every row and left about 250 MB of free heap committed. One
   compacting garbage collection when the steps are done gives it back (about 450 → 188 MB).

### Open

- Idle memory on Linux is over budget; measure on Windows.
- The 200 ms budget for the full id list of All is met warm only: the slowest cold run took 457 ms.
- A name search matching most of the library takes seconds to list all ids.
- `quick_check` runs twice after each open (3.4 s warm, 8.5 s cold each, in the background).
- PNG import throughput is lower than in M1a.
