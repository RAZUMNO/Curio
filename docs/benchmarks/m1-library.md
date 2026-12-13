# M1 library benchmarks

Benchmarks for the M1 library core (spec `2026-12-10-m1-library-core-design.md`, Testing:
benchmarks), all trait `Category=Performance`. M1a (store and import) reports import
throughput and the near-match index; it sets no budget for either. The M1b items further down
have budgets and are measured in M1b.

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

- **Import throughput:** `tests/TagSystem.Data.Tests/ImportThroughputTests.cs`. It covers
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
  Command: `dotnet test tests/TagSystem.Data.Tests -c Release --filter "Category=Performance&FullyQualifiedName~ImportThroughput" --logger "console;verbosity=detailed"`.
- **Near-match index load:** `tests/TagSystem.Data.Tests/NearMatchIndexLoadTests.cs`. It
  fills a library with 500,000 stored files, each with a random pHash and its `in_library`
  SHA-256 row. Then it times `NearMatchIndex.GetAsync` on a fresh index, which streams
  `KnownHashesRepository.LoadPHashes` from SQLite into a `HammingIndex`. The size is the
  index's own `ApproxBytes`: 16 bytes per stored-file entry. Same command with
  `FullyQualifiedName~NearMatchIndexLoad`.
- **Near-match scan:** `HammingIndexTests.Scans_500k_quickly` (Task 10,
  `tests/TagSystem.Core.Tests`). It averages 20 `FindNearest` queries (distance ≤ 8) over
  500,000 file entries and asserts < 5 ms per query and ≤ 9 MB. It reports through xunit
  diagnostic messages, so add `-- xUnit.DiagnosticMessages=true` to see them. Command:
  `dotnet test tests/TagSystem.Core.Tests -c Release --filter "Category=Performance&FullyQualifiedName~Scans_500k_quickly" -- xUnit.DiagnosticMessages=true`.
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

Budgets from the M1 spec (Testing: benchmarks), on a synthetic 500,000-file library.

### First page of a predicate query (< 30 ms)

Measured in M1b.

### Full id list (< 200 ms)

Measured in M1b.

### Cold start to first grid paint (< 1.0 s, library due for a backup)

Measured in M1b.

### Idle RAM (< 150 MB, playback off)

Measured in M1b.
