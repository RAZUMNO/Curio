# MU: installer and updates, measurements

## Velopack in the app (MU plan, Task 4)

The published Linux app (`dotnet publish src/Curio.App -c Release -r linux-x64`), before (the commit ahead of Task 4) and
after, Linux cloud container, 4 cores. Start: the whole run of `Curio --self-test-tag-search`, in turns, median of 20 after
a warm-up; it includes what `Main` gained.

| | Before | After | Difference | Limit |
|---|---|---|---|---|
| Publish folder, without `.dbg` and `.pdb` | 68.32 MB | 69.19 MB | +0.87 MB | +3 MB |
| Start, median | 22.0 ms | 21.6 ms | none that can be told apart | +20 ms |

Windows is not measured: there Velopack also opens its log file in another folder.

## The whole milestone (Task 12)

Measured 2026-12-27, Linux cloud container, 4 cores. Before: commit 5b1ea2f (ahead of the milestone). After: the
milestone's code. **Nothing here says anything about Windows.**

### Size

| | Before | After | Difference |
|---|---|---|---|
| NativeAOT `linux-x64` publish, without `.dbg` and `.pdb` | 68.27 MiB (8 files) | 71.26 MiB (80 files) | +2.99 MiB |
| of which the program file | 35.6 MiB | 37.0 MiB | +1.4 MiB |
| of which the licence texts (`licenses/`) | none | 1.5 MiB | |

CI's limit is 130 MB (it counts in MiB); the after build is at 71.3 without FFmpeg, which a Linux publish does not have.
Its licence check wants the FFmpeg and ANGLE notices of a Windows build, so it was run on the native files of a
`win-x64` publish with stand-ins for FFmpeg: "Licence notices: ok".

A trial setup file cannot be made of the build that ships (`win-x64` NativeAOT cannot be built on Linux). A stand-in,
packed by `release.ps1 -Phase Build -From` from a self-contained `win-x64` publish without AOT and with empty FFmpeg
files: `Curio-Setup.exe` 70.4 MB (70,415,735 bytes), package 62.8 MB. The real one holds FFmpeg and compiled code
instead of the .NET runtime, so its size will differ: the checklist asks for the installed folder's size.

### Start time of the published app

| | Before | After |
|---|---|---|
| `--self-test-tag-search`, whole run, in turns, median of 40; two rounds | 19.4 and 20.3 ms | 20.2 and 21.0 ms |
| To a screen full of thumbnails, 500,000 files, cold file cache, median of 5; two rounds | 324 and 347 ms | 354 and 342 ms |
| the same, warm | 270 and 267 ms | 281 and 264 ms |

The limit is 20 ms more. The self-test, which runs what `Main` gained, shows under 1 ms; the differences to the first
paint change sign from round to round (`ColdStartTests.First_grid_paint_of_the_app`, on Xvfb).

The first start after an update does more: it backs the library up before the first page (spec §7.4), which these numbers
leave out.

### Performance tests

`dotnet test --filter "Category=Performance"`, Debug build.

- Grid, headless layout step against `m0-grid.md`: 120 px 0.46 ms (budget 8, M0 0.85–1.18), 800 px 3.22 ms (budget 16,
  M0 7.0–11.1).
- One over budget: the first page with 50,000 matches at the far end of the sort, median 35.7 ms, worst 48.9 (budget
  30). It is the known `ts-uee.28` (36–53 ms) and nothing of this milestone touches it.
- The headless cold start failed: since the milestone, a library that no version has opened is backed up before the first
  paint, and the benchmark's library was such a one at its first run. The benchmark's library is now opened by this version
  once before it is measured; then: first 984 ms (budget 1,000), warm median 261 ms.
