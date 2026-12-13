# M1a Store and Import Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use beads-superpowers:subagent-driven-development (recommended) or beads-superpowers:executing-plans to implement this plan task-by-task. Each Task becomes a bead (`bd create -t task --parent ts-ahp`). Steps within tasks use checkbox (`- [ ]`) syntax for human readability.

**Goal:** A headless library core: create/open a library (lock, migrations, backups), import any file through a crash-safe, resumable pipeline that computes SHA-256, MD5, the strict pixel hash and the pHash, remembers every hash, holds near-matches for review, and repairs itself on start, all tested on Linux and published with NativeAOT on Windows.

**Architecture:** Pure logic and interfaces in `TagSystem.Core`; SQLite (hand-written ADO.NET, single writer queue) in `TagSystem.Data`; file IO, sniffing and NetVips analysis in `TagSystem.Media`. An `ImportPipeline` in Data orchestrates Media services behind Core interfaces. No UI in M1a (M1b wires it into the App).

**Tech Stack:** .NET SDK 10.0.405 · Microsoft.Data.Sqlite 10.0.16 · NetVips 3.2.0 + NetVips.Native 8.18.8 · System.Text.Json source generation · xunit.v3 3.2.2.

**Spec:** `.internal/specs/2026-12-10-m1-library-core-design.md` (§2–§9, §12–§13, ST-M1-1…11). **Epic:** `ts-ahp`. **Brainstorm:** `ts-o4j`.

**Task beads (already filed; claim them, do not create new ones):** 1 `ts-wo4` · 2 `ts-zzr` · 3 `ts-sek` · 4 `ts-6uh` · 5 `ts-c4u` · 6 `ts-qjq` · 7 `ts-1ep` · 8 `ts-gcr` · 9 `ts-42t` · 10 `ts-26y` · 11 `ts-6uk` · 12 `ts-6bk` · 13 `ts-2km` · 14 `ts-aek` · 15 `ts-dks` · 16 `ts-4oq` · 17 `ts-gvc` · 18 `ts-3wg` · 19 `ts-7i5`. Put the bead id in each task's commit message.

**Phase M1b** (thumbnails, ffmpeg, App screens, search, previews) has outline beads filed under `ts-ahp` (listed at the end). Its detailed plan is written when M1a has merged, against the real M1a APIs.

**Verification status:** this plan was written in a session without the .NET SDK (the network policy blocked `builds.dotnet.microsoft.com`), so the code blocks are **not compile-verified**. Treat compile errors in a step as normal TDD friction: fix the code, keep the test's intent.

**Windows CI checkpoints:** CI runs on every push to `claude/**`. Push the session branch after Tasks 1, 14 and 18 (ask the user once, at the start of execution, to approve these three pushes). The M1a PR still needs the user's go-ahead.

**Before you start (gate):** run `bash scripts/dotnet-setup.sh`, then `dotnet --version`. If it fails or reports a version below `10.0.405`, **stop and ask the user**; do not write code you cannot build and test locally. Execution needs a cloud environment whose network allows `dot.net` and `builds.dotnet.microsoft.com` (NuGet restore already works).

## Global Constraints

- SDK `10.0.405` (`global.json`), `net10.0`, `Nullable` enable, `TreatWarningsAsErrors` true. No `NoWarn`, no `#pragma` suppressions (CLAUDE.md).
- Every non-test project is `IsAotCompatible` (Directory.Build.props). No reflection: source-generated JSON (`JsonSerializerContext`), `[LibraryImport]` and `[GeneratedComInterface]` for native interop.
- Dependency direction: Core references no TagSystem project; Data and Media reference only Core; `ArchitectureTests` must stay green.
- Data access is hand-written ADO.NET over `Microsoft.Data.Sqlite` (spec B8). No Dapper.
- Times are UTC Unix milliseconds (`long`). Hashes are raw bytes in SQLite; lowercase hex only for display and search input.
- Write order (spec §9.2): staging → flush → commit → atomic rename. Deletion: mark in DB, then move. Never a permanent delete of a user's original (ST-M1-3).
- Windows path rules apply on every OS (frame ST-2). All file access to the library goes through `IFileStore`.
- No live network in tests. Test media is generated with NetVips in the test, except files under `tests/fixtures/`.
- Bead IDs in every commit message; run `bash scripts/bd-save.sh` and `git add .beads/` before each commit (CLAUDE.md).
- Library settings defaults (spec §15): near-match ≤ 8, pixel limit 268 MP per frame, animation work cap 2 GP, trash purge 30 days, remember deleted files on, backups keep 7.

## File Structure

```
Directory.Packages.props                      + Microsoft.Data.Sqlite, NetVips, NetVips.Native
TagSystem.slnx                                + three test projects
.github/workflows/ci.yml                      + Windows AOT self-test and format-matrix steps (Task 1)
src/TagSystem.Core/
  Hashing/Hash256.cs, Md5Hash.cs, HammingIndex.cs
  Library/LibraryLayout.cs, ExtensionPolicy.cs, LibrarySettings.cs
  Files/WindowsPathRules.cs, IFileStore.cs, IRecycleBin.cs, IFreeSpace.cs, CrashPoints.cs,
        ISyncFolderDetector.cs
  Import/ImportOutcome.cs, KnownHash.cs, FileType.cs, IImportIo.cs, IMediaAnalyzer.cs, DecoderIds.cs
  Jobs/JobScheduler.cs, IJobStore.cs, JobRecord.cs, JobJson.cs, PauseQueueException.cs
  Time/IClock.cs
src/TagSystem.Data/
  Sql/SqliteDatabase.cs, WriteQueue.cs, SqlHelpers.cs
  Migrations/Migrator.cs, Library/0001_initial.sql
  Library/LibrarySession.cs, LibraryLock.cs, BackupService.cs, SettingsRepository.cs,
          MaintenanceGate.cs
  Repositories/FilesRepository.cs, KnownHashesRepository.cs, FileNamesRepository.cs,
               ImportReviewRepository.cs, JobStore.cs, FindingsRepository.cs
  Import/ImportPipeline.cs, ImportServices.cs, InFlightSet.cs, CommitBatcher.cs, DiskFull.cs,
         NearMatchIndex.cs, ImportReviewActions.cs
  Maintenance/TrashService.cs, LibraryCheck.cs, MoveFilesRoot.cs, PixelHashRecompute.cs,
              QuarantineMarkers.cs
src/TagSystem.Media/
  Files/FileStore.cs, StagingCopier.cs, FileTypeSniffer.cs, MarkOfTheWeb.cs, FreeSpace.cs
  Imaging/VipsSetup.cs, SelfTest.cs, ImageProbe.cs, PixelHasher.cs, PixelHashReader.cs,
          DecodeMemoryGate.cs, SrgbProfile.cs, PHash.cs, PHashReader.cs, MediaAnalyzer.cs
  Platform/RecycleBin.Windows.cs, RecycleBin.Unsupported.cs, RecycleBinFactory.cs,
           SyncFolderDetector.cs, SyncFolderDetector.Windows.cs, KnownClientRoots.cs
src/TagSystem.App/Program.cs                  + --self-test-media, --self-test-formats (Task 1)
tests/TagSystem.Core.Tests/ …   tests/TagSystem.Data.Tests/ …   tests/TagSystem.Media.Tests/ …
tests/TagSystem.Media.Tests/TestImages.cs     NetVips-generated fixtures
tests/fixtures/aot-sample.png                 tiny PNG for the AOT self-test
tests/fixtures/formats/                       one sample per format for the Task 1 matrix
scripts/make-format-fixtures.sh               regenerates tests/fixtures/formats/
docs/media-formats.md                         measured format matrix (Task 1)
docs/benchmarks/m1-library.md                 import throughput, index load (Task 19)
```

---

### Task 1: Test projects, packages and the NetVips NativeAOT proof (ST-M1-4)

**Files:**
- Modify: `Directory.Packages.props`, `TagSystem.slnx`, `src/TagSystem.Media/TagSystem.Media.csproj`, `src/TagSystem.Data/TagSystem.Data.csproj`, `src/TagSystem.App/TagSystem.App.csproj`, `src/TagSystem.App/Program.cs`, `.github/workflows/ci.yml`
- Create: `tests/TagSystem.{Core,Data,Media}.Tests/*.csproj`, `src/TagSystem.Media/Imaging/VipsSetup.cs`, `src/TagSystem.Media/Imaging/SelfTest.cs`, `tests/TagSystem.Media.Tests/SelfTestTests.cs`, `tests/TagSystem.Media.Tests/FormatMatrixTests.cs`, `tests/TagSystem.Media.Tests/LoaderAllowlistTests.cs`, `tests/fixtures/aot-sample.png`, `tests/fixtures/formats/sample.{jpg,png,gif,webp,tif,avif,heic,jxl,bmp}`, `scripts/make-format-fixtures.sh`, `docs/media-formats.md`

**Interfaces:**
- Produces: `VipsSetup.EnsureInitialized()` (idempotent; disables the libvips operation cache; blocks operations libvips marks untrusted and every loader except the allowlist in `VipsSetup.AllowedLoaders`, spec §9.3); `VipsSetup.AllowedLoaders` (`VipsForeignLoadJpeg`, `VipsForeignLoadPng`, `VipsForeignLoadNsgif`, `VipsForeignLoadWebp`, `VipsForeignLoadTiff`, `VipsForeignLoadHeif`, `VipsForeignLoadSvgSource`, `VipsForeignLoadSvgBuffer`, plus `VipsForeignLoadJxl` which is a no-op when the build lacks it); `static bool VipsSetup.LoaderMatches(string sniffedExt, string loader)`; `VipsSetup.LibvipsVersion` (`"8.18.x"`); `SelfTest.Run(string imagePath) → string` (hex SHA-256 of the decoded pixels); App flag `--self-test-media <path>` that prints that hex and exits 0, or prints the error and exits 1; `SelfTest.Formats(string dir) → IReadOnlyList<FormatResult>` with `sealed record FormatResult(string File, bool Decodes, string? Loader, string? Error)` (tries every `sample.*` in `dir`: header + `Avg()` forces a full decode); App flag `--self-test-formats <dir>` prints one line per file (`sample.heic: ok heifload` / `sample.bmp: unsupported <error>`) and exits 0.

**Acceptance Criteria:**
- `dotnet test` discovers the three new test projects (empty-but-one-test is fine for Core/Data).
- `SelfTestTests` decodes `tests/fixtures/aot-sample.png` and gets a stable 64-char hex.
- `LoaderAllowlistTests`: after `EnsureInitialized`, a CSV file, a `.vips` file and an SVG **file path** all fail to load (`VipsException`), while `Image.NewFromBuffer` of the same SVG succeeds (the in-memory SVG reader stays allowed for M1b, spec §7.6). `LoaderMatches("jpg", "jpegload")` is true, `LoaderMatches("png", "tiffload")` is false.
- Windows CI publishes NativeAOT and runs `TagSystem.App.exe --self-test-media tests/fixtures/aot-sample.png`; the step fails the job on a non-zero exit. No AOT/trim warnings.
- `FormatMatrixTests` requires JPEG, PNG, GIF, WebP and TIFF to decode and prints the result for AVIF, HEIC, JPEG XL and BMP without asserting it (the bundled NetVips.Native 8.18.8 has no BMP or JPEG XL reader, and HEIC depends on whether its HEIF reader has an HEVC decoder). Windows CI runs `--self-test-formats tests/fixtures/formats` after the media self-test; its output is copied into `docs/media-formats.md` (one table: format, Linux, Windows NativeAOT) and into a `bd note` on the M1b decode-fallback bead (`ts-ahp.2`, spec §7.5).
- If the AOT step cannot be made green, stop and ask the user about the SkiaSharp fallback (spec §12) before any later task.

- [ ] **Step 1: Add package versions** to `Directory.Packages.props` inside the existing `<ItemGroup>`:

```xml
    <PackageVersion Include="Microsoft.Data.Sqlite" Version="10.0.16" />
    <PackageVersion Include="NetVips" Version="3.2.0" />
    <PackageVersion Include="NetVips.Native" Version="8.18.8" />
```

- [ ] **Step 2: Reference them.** `src/TagSystem.Media/TagSystem.Media.csproj`:

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <RootNamespace>TagSystem.Media</RootNamespace>
    <AllowUnsafeBlocks>true</AllowUnsafeBlocks>
  </PropertyGroup>
  <ItemGroup>
    <ProjectReference Include="..\TagSystem.Core\TagSystem.Core.csproj" />
  </ItemGroup>
  <ItemGroup>
    <PackageReference Include="NetVips" />
    <PackageReference Include="NetVips.Native" />
  </ItemGroup>
</Project>
```

`src/TagSystem.Data/TagSystem.Data.csproj` adds `<PackageReference Include="Microsoft.Data.Sqlite" />` and
`<EmbeddedResource Include="Migrations\**\*.sql" />`. `src/TagSystem.App/TagSystem.App.csproj` adds
`<ProjectReference Include="..\TagSystem.Media\TagSystem.Media.csproj" />` and `..\TagSystem.Data\TagSystem.Data.csproj` if not present.

- [ ] **Step 3: Create the three test projects**, each like this (name varies):

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <IsPackable>false</IsPackable>
    <IsTestProject>true</IsTestProject>
    <RootNamespace>TagSystem.Media.Tests</RootNamespace>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="Microsoft.NET.Test.Sdk" />
    <PackageReference Include="xunit.v3" />
    <PackageReference Include="xunit.runner.visualstudio" />
  </ItemGroup>
  <ItemGroup>
    <ProjectReference Include="..\..\src\TagSystem.Media\TagSystem.Media.csproj" />
  </ItemGroup>
  <ItemGroup>
    <None Include="..\fixtures\**\*" LinkBase="fixtures" CopyToOutputDirectory="PreserveNewest" />
  </ItemGroup>
</Project>
```

Core.Tests references Core; Data.Tests references Data **and Media** (pipeline tests use real analyzers). Add all three to `TagSystem.slnx` under `/tests/`.

- [ ] **Step 4: Add the fixture.** Generate a 4×3 RGB PNG once and commit it:

```bash
python3 - <<'EOF'
import zlib, struct
w, h = 4, 3
rows = []
for y in range(h):
    row = bytearray([0])                      # filter type 0 (None)
    for x in range(w):
        row += bytes([(x * 60) % 256, (y * 80) % 256, 128])
    rows.append(bytes(row))
raw = b''.join(rows)
def chunk(t, d): return struct.pack('>I', len(d)) + t + d + struct.pack('>I', zlib.crc32(t + d) & 0xffffffff)
png = b'\x89PNG\r\n\x1a\n' + chunk(b'IHDR', struct.pack('>IIBBBBB', w, h, 8, 2, 0, 0, 0)) + chunk(b'IDAT', zlib.compress(raw)) + chunk(b'IEND', b'')
open('tests/fixtures/aot-sample.png', 'wb').write(png)
EOF
```

Then create the format fixtures once with `scripts/make-format-fixtures.sh` and commit its outputs (16×16, a few hundred bytes each; we generate them, so no third-party licences). It needs `sudo apt-get install -y imagemagick webp libheif-examples libjxl-tools`; if the packages cannot be installed, stop and ask the user.

```bash
#!/usr/bin/env bash
# Regenerates tests/fixtures/formats/sample.* (M1a Task 1, spec §7.5). Run once; outputs are committed.
set -euo pipefail
out=tests/fixtures/formats
mkdir -p "$out"
convert -size 16x16 gradient:red-blue "$out/sample.png"
convert "$out/sample.png" -quality 90 "$out/sample.jpg"
convert "$out/sample.png" "$out/sample.gif"
convert "$out/sample.png" -compress lzw "$out/sample.tif"
convert "$out/sample.png" BMP3:"$out/sample.bmp"
cwebp -quiet -q 90 "$out/sample.png" -o "$out/sample.webp"
heif-enc -q 90 "$out/sample.png" -o "$out/sample.heic"          # HEVC (x265)
heif-enc -A -q 90 "$out/sample.png" -o "$out/sample.avif"       # AV1
cjxl -q 90 "$out/sample.png" "$out/sample.jxl" >/dev/null 2>&1
ls -la "$out"
```

- [ ] **Step 5: Write the failing test** `tests/TagSystem.Media.Tests/SelfTestTests.cs`:

```csharp
using TagSystem.Media.Imaging;

namespace TagSystem.Media.Tests;

public class SelfTestTests
{
    [Fact]
    public void Self_test_hashes_the_sample_png_deterministically()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "fixtures", "aot-sample.png");
        var first = SelfTest.Run(path);
        var second = SelfTest.Run(path);
        Assert.Matches("^[0-9a-f]{64}$", first);
        Assert.Equal(first, second);
    }

    [Fact]
    public void Libvips_version_is_reported()
    {
        VipsSetup.EnsureInitialized();
        Assert.StartsWith("8.", VipsSetup.LibvipsVersion);
    }
}
```

```csharp
// tests/TagSystem.Media.Tests/FormatMatrixTests.cs
using TagSystem.Media.Imaging;

namespace TagSystem.Media.Tests;

public class FormatMatrixTests(ITestOutputHelper output)
{
    private static readonly string[] Required = ["sample.jpg", "sample.png", "sample.gif", "sample.webp", "sample.tif"];

    [Fact]
    public void Required_formats_decode_and_the_rest_is_reported()
    {
        var dir = Path.Combine(AppContext.BaseDirectory, "fixtures", "formats");
        var results = SelfTest.Formats(dir);
        foreach (var r in results)
        {
            output.WriteLine($"{r.File}: {(r.Decodes ? "ok " + r.Loader : "unsupported " + r.Error)}");
        }

        Assert.Equal(9, results.Count);
        foreach (var name in Required)
        {
            Assert.True(results.Single(r => r.File == name).Decodes, name);
        }
    }
}
```

```csharp
// tests/TagSystem.Media.Tests/LoaderAllowlistTests.cs
using NetVips;
using TagSystem.Media.Imaging;

namespace TagSystem.Media.Tests;

public sealed class LoaderAllowlistTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("ts-allow-").FullName;
    private const string Svg = "<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"8\" height=\"8\"><rect width=\"8\" height=\"8\" fill=\"red\"/></svg>";

    public LoaderAllowlistTests() => VipsSetup.EnsureInitialized();

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Theory]
    [InlineData("a.csv", "1,2\n3,4\n")]
    [InlineData("a.svg", Svg)]
    public void Blocked_readers_refuse_files(string name, string content)
    {
        var path = Path.Combine(_dir, name);
        File.WriteAllText(path, content);
        Assert.Throws<VipsException>(() => { using var _ = Image.NewFromFile(path); });
    }

    [Fact]
    public void Vips_native_format_is_refused()
    {
        var path = Path.Combine(_dir, "a.vips");
        File.WriteAllBytes(path, [0x08, 0xF2, 0xA6, 0xB6, 0, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0]);
        Assert.Throws<VipsException>(() => { using var _ = Image.NewFromFile(path); });
    }

    [Fact]
    public void Svg_from_memory_is_allowed()
    {
        using var img = Image.NewFromBuffer(System.Text.Encoding.UTF8.GetBytes(Svg));
        Assert.Equal(8, img.Width);
    }

    [Theory]
    [InlineData("jpg", "jpegload", true)]
    [InlineData("heic", "heifload", true)]
    [InlineData("png", "tiffload", false)]
    [InlineData("bmp", "magickload", false)]
    public void Loader_must_match_the_sniffed_type(string ext, string loader, bool expected)
        => Assert.Equal(expected, VipsSetup.LoaderMatches(ext, loader));
}
```

- [ ] **Step 6: Run** `dotnet test tests/TagSystem.Media.Tests` → FAIL (types missing).

- [ ] **Step 7: Implement** `src/TagSystem.Media/Imaging/VipsSetup.cs`:

```csharp
using NetVips;

namespace TagSystem.Media.Imaging;

/// <summary>One-time libvips configuration: no operation cache (untrusted input, bounded memory).</summary>
public static class VipsSetup
{
    private static readonly Lazy<string> Init = new(() =>
    {
        if (!ModuleInitializer.VipsInitialized)
        {
            throw new InvalidOperationException("libvips failed to load: " + ModuleInitializer.Exception?.Message);
        }

        Cache.Max = 0;
        Cache.MaxMem = 0;
        Cache.MaxFiles = 0;

        // Untrusted input (spec §9.3): only the readers M1 uses may run. Blocking a parent class
        // blocks its file/buffer/source variants; blocked loaders are skipped by libvips' sniffing.
        NetVips.NetVips.BlockUntrusted = true;
        Operation.Block("VipsForeignLoad", true);
        foreach (var name in AllowedLoaders)
        {
            Operation.Block(name, false);
        }

        return $"{NetVips.NetVips.Version(0)}.{NetVips.NetVips.Version(1)}.{NetVips.NetVips.Version(2)}";
    });

    public static string LibvipsVersion => Init.Value;

    /// <summary>Loader classes allowed to run. SVG only from memory (source/buffer), never by path (spec §7.6).</summary>
    public static readonly string[] AllowedLoaders =
    [
        "VipsForeignLoadJpeg", "VipsForeignLoadPng", "VipsForeignLoadNsgif", "VipsForeignLoadWebp",
        "VipsForeignLoadTiff", "VipsForeignLoadHeif", "VipsForeignLoadJxl",
        "VipsForeignLoadSvgSource", "VipsForeignLoadSvgBuffer",
    ];

    public static void EnsureInitialized() => _ = Init.Value;

    /// <summary>True when the loader libvips picked fits the type we sniffed; anything else is treated as unsupported.</summary>
    public static bool LoaderMatches(string sniffedExt, string loader) => sniffedExt switch
    {
        "jpg" => loader.StartsWith("jpegload", StringComparison.Ordinal),
        "png" => loader.StartsWith("pngload", StringComparison.Ordinal),
        "gif" => loader.StartsWith("gifload", StringComparison.Ordinal),
        "webp" => loader.StartsWith("webpload", StringComparison.Ordinal),
        "tiff" => loader.StartsWith("tiffload", StringComparison.Ordinal),
        "avif" or "heic" => loader.StartsWith("heifload", StringComparison.Ordinal),
        "jxl" => loader.StartsWith("jxlload", StringComparison.Ordinal),
        "svg" => loader.StartsWith("svgload", StringComparison.Ordinal),
        _ => false,
    };
}
```

`src/TagSystem.Media/Imaging/SelfTest.cs`:

```csharp
using System.Security.Cryptography;
using NetVips;

namespace TagSystem.Media.Imaging;

/// <summary>NativeAOT proof (ST-M1-4): decode an image and hash its pixels.</summary>
public static class SelfTest
{
    public static string Run(string imagePath)
    {
        VipsSetup.EnsureInitialized();
        using var image = Image.NewFromFile(imagePath, access: Enums.Access.Sequential);
        var pixels = image.WriteToMemory();
        return Convert.ToHexStringLower(SHA256.HashData(pixels));
    }

    /// <summary>Which sample formats the bundled libvips really decodes (spec §7.5).</summary>
    public static IReadOnlyList<FormatResult> Formats(string dir)
    {
        VipsSetup.EnsureInitialized();
        var results = new List<FormatResult>();
        foreach (var path in Directory.GetFiles(dir, "sample.*").Order(StringComparer.Ordinal))
        {
            var file = Path.GetFileName(path);
            try
            {
                using var image = Image.NewFromFile(path, access: Enums.Access.Sequential);
                _ = image.Avg();
                results.Add(new FormatResult(file, true, image.Get("vips-loader") as string, null));
            }
            catch (VipsException e)
            {
                results.Add(new FormatResult(file, false, null, e.Message.Split('\n')[0]));
            }
        }

        return results;
    }
}

public sealed record FormatResult(string File, bool Decodes, string? Loader, string? Error);
```

- [ ] **Step 8: Wire the App flag.** In `src/TagSystem.App/Program.cs`, at the very top of `Main` before Avalonia starts:

```csharp
        if (args.Length == 2 && args[0] == "--self-test-media")
        {
            try
            {
                Console.WriteLine(TagSystem.Media.Imaging.SelfTest.Run(args[1]));
                return 0;
            }
            catch (Exception e)
            {
                Console.Error.WriteLine(e);
                return 1;
            }
        }

        if (args.Length == 2 && args[0] == "--self-test-formats")
        {
            foreach (var r in TagSystem.Media.Imaging.SelfTest.Formats(args[1]))
            {
                Console.WriteLine($"{r.File}: {(r.Decodes ? "ok " + r.Loader : "unsupported " + r.Error)}");
            }

            return 0;
        }
```

(If `Main` returns `void`, change it to `int` and return the Avalonia exit code.)

- [ ] **Step 9: CI step.** In `.github/workflows/ci.yml`, after "Check install size":

```yaml
      - name: NativeAOT media self-test (ST-M1-4)
        if: runner.os == 'Windows'
        shell: pwsh
        run: |
          $out = & artifacts/publish/win-x64/TagSystem.App.exe --self-test-media tests/fixtures/aot-sample.png | Out-String
          if ($LASTEXITCODE -ne 0) { throw "self-test failed: $out" }
          if ($out.Trim() -notmatch '^[0-9a-f]{64}$') { throw "unexpected output: $out" }

      - name: NativeAOT format matrix (spec §7.5)
        if: runner.os == 'Windows'
        shell: pwsh
        run: |
          & artifacts/publish/win-x64/TagSystem.App.exe --self-test-formats tests/fixtures/formats | Out-String | Write-Output
          if ($LASTEXITCODE -ne 0) { throw "format matrix failed" }
```

After the first green run, write `docs/media-formats.md` from the Linux test output and this step's log, and add the same table as a `bd note` on `ts-ahp.2`.

`TagSystem.App` is a WinExe; `Console.WriteLine` output is still captured when piped. If it is not, write the hash to a file passed as a third argument instead and read it in the step.

- [ ] **Step 10: Run** `dotnet build && dotnet test --filter "Category!=Performance"` → PASS. **CI checkpoint 1 of 3:** push the session branch and confirm the Windows job is green (pushes at the three checkpoints need the user's one-time approval at the start of execution; no PR until M1a is done).

- [ ] **Step 11: Commit** — `bash scripts/bd-save.sh && git add -A && git commit -m "M1a: test projects, packages, NetVips NativeAOT self-test (ts-wo4)"`

---

### Task 2: Core value types and the library layout

**Files:**
- Create: `src/TagSystem.Core/Hashing/Hash256.cs`, `Md5Hash.cs`, `src/TagSystem.Core/Library/LibraryLayout.cs`, `ExtensionPolicy.cs`, `src/TagSystem.Core/Time/IClock.cs`
- Test: `tests/TagSystem.Core.Tests/Hash256Tests.cs`, `LibraryLayoutTests.cs`, `ExtensionPolicyTests.cs`

**Interfaces:**
- Produces:
  - `readonly record struct Hash256(ulong A, ulong B, ulong C, ulong D)` with `static Hash256 FromBytes(ReadOnlySpan<byte>)`, `void WriteTo(Span<byte>)`, `byte[] ToArray()`, `string ToHex()`, `static bool TryParseHex(string?, out Hash256)`, `static Hash256 Zero`.
  - `readonly record struct Md5Hash(ulong A, ulong B)` with the same members (16 bytes).
  - `sealed class LibraryLayout(string libraryRoot, string filesRoot, string backupFolder)` with `LibraryDb`, `ThumbsDb`, `LockFile`, `DecodingDir`, `StagingDir`, `TrashDir`, `StoredPath(Hash256, string ext)`, `StagedPath(Hash256, string ext)`, `StagingTempPath(Guid)`, `TrashPath(Hash256, string ext)`, `static string Shard(Hash256)`.
  - `static class ExtensionPolicy` with `string ForStorage(string? sniffedExt, string arrivalName)` (canonical ext, sanitized arrival ext, `bin` for dangerous or invalid) and `bool IsDangerous(string ext)`.
  - `interface IClock { long NowMs { get; } }`, `sealed class SystemClock : IClock`.

**Acceptance Criteria:**
- Hex round-trips for both hash types; parse rejects wrong lengths and non-hex.
- `StoredPath` = `<filesRoot>/<first byte hex>/<64 hex>.<ext>`; staging and trash live inside the files root.
- `ForStorage(null, "a.EXE")` = `bin`; `ForStorage(null, "x.Tar_GZ!")` = `bin`; `ForStorage("jpg", "a.jpeg")` = `jpg`; `ForStorage(null, "notes.TXT")` = `txt`; `ForStorage(null, "noext")` = `bin`.

- [ ] **Step 1: Write the failing tests**

```csharp
// tests/TagSystem.Core.Tests/Hash256Tests.cs
using TagSystem.Core.Hashing;

namespace TagSystem.Core.Tests;

public class Hash256Tests
{
    private const string Hex = "000102030405060708090a0b0c0d0e0f101112131415161718191a1b1c1d1e1f";

    [Fact]
    public void Hex_round_trips()
    {
        Assert.True(Hash256.TryParseHex(Hex, out var h));
        Assert.Equal(Hex, h.ToHex());
        Assert.Equal(Hex, Convert.ToHexStringLower(h.ToArray()));
        Assert.Equal(h, Hash256.FromBytes(h.ToArray()));
    }

    [Theory]
    [InlineData("")]
    [InlineData("00")]
    [InlineData("zz0102030405060708090a0b0c0d0e0f101112131415161718191a1b1c1d1e1f")]
    public void Parse_rejects_bad_input(string s) => Assert.False(Hash256.TryParseHex(s, out _));

    [Fact]
    public void Md5_round_trips()
    {
        Assert.True(Md5Hash.TryParseHex("00112233445566778899AABBCCDDEEFF", out var m));
        Assert.Equal("00112233445566778899aabbccddeeff", m.ToHex());
    }
}
```

```csharp
// tests/TagSystem.Core.Tests/LibraryLayoutTests.cs
using TagSystem.Core.Hashing;
using TagSystem.Core.Library;

namespace TagSystem.Core.Tests;

public class LibraryLayoutTests
{
    [Fact]
    public void Stored_path_is_sharded_by_first_byte()
    {
        var root = Path.Combine("L");
        var layout = new LibraryLayout(root, Path.Combine(root, "files"), Path.Combine(root, "backups"));
        Hash256.TryParseHex("ab" + new string('0', 62), out var h);
        Assert.Equal(Path.Combine(root, "files", "ab", "ab" + new string('0', 62) + ".png"), layout.StoredPath(h, "png"));
        Assert.Equal(Path.Combine(root, "files", ".staging"), layout.StagingDir);
        Assert.Equal(Path.Combine(root, "files", ".trash"), layout.TrashDir);
        Assert.Equal(Path.Combine(root, ".decoding"), layout.DecodingDir);
        Assert.Equal(Path.Combine(root, "library.db"), layout.LibraryDb);
    }
}
```

```csharp
// tests/TagSystem.Core.Tests/ExtensionPolicyTests.cs
using TagSystem.Core.Library;

namespace TagSystem.Core.Tests;

public class ExtensionPolicyTests
{
    [Theory]
    [InlineData(null, "a.EXE", "bin")]
    [InlineData(null, "run.ps1", "bin")]
    [InlineData(null, "link.lnk", "bin")]
    [InlineData(null, "x.Tar_GZ!", "bin")]
    [InlineData(null, "noext", "bin")]
    [InlineData(null, "notes.TXT", "txt")]
    [InlineData(null, "toolong.abcdefghijk", "bin")]
    [InlineData("jpg", "a.jpeg", "jpg")]
    [InlineData("png", "evil.exe", "png")]
    public void Storage_extension(string? sniffed, string arrival, string expected)
        => Assert.Equal(expected, ExtensionPolicy.ForStorage(sniffed, arrival));
}
```

- [ ] **Step 2: Run** `dotnet test tests/TagSystem.Core.Tests` → FAIL (types missing).

- [ ] **Step 3: Implement.**

```csharp
// src/TagSystem.Core/Hashing/Hash256.cs
using System.Buffers.Binary;

namespace TagSystem.Core.Hashing;

/// <summary>A 32-byte hash (SHA-256 or pixel hash) with value equality and no allocations.</summary>
public readonly record struct Hash256(ulong A, ulong B, ulong C, ulong D)
{
    public const int Size = 32;
    public static Hash256 Zero => default;

    public static Hash256 FromBytes(ReadOnlySpan<byte> b)
    {
        if (b.Length != Size) throw new ArgumentException($"Expected {Size} bytes, got {b.Length}.", nameof(b));
        return new Hash256(
            BinaryPrimitives.ReadUInt64BigEndian(b),
            BinaryPrimitives.ReadUInt64BigEndian(b[8..]),
            BinaryPrimitives.ReadUInt64BigEndian(b[16..]),
            BinaryPrimitives.ReadUInt64BigEndian(b[24..]));
    }

    public void WriteTo(Span<byte> dest)
    {
        BinaryPrimitives.WriteUInt64BigEndian(dest, A);
        BinaryPrimitives.WriteUInt64BigEndian(dest[8..], B);
        BinaryPrimitives.WriteUInt64BigEndian(dest[16..], C);
        BinaryPrimitives.WriteUInt64BigEndian(dest[24..], D);
    }

    public byte[] ToArray()
    {
        var b = new byte[Size];
        WriteTo(b);
        return b;
    }

    public string ToHex() => Convert.ToHexStringLower(ToArray());

    public static bool TryParseHex(string? s, out Hash256 hash)
    {
        hash = default;
        if (s is null || s.Length != Size * 2) return false;
        Span<byte> b = stackalloc byte[Size];
        if (Convert.FromHexString(s, b, out _, out var written) != System.Buffers.OperationStatus.Done || written != Size)
            return false;
        hash = FromBytes(b);
        return true;
    }

    public override string ToString() => ToHex();
}
```

```csharp
// src/TagSystem.Core/Hashing/Md5Hash.cs
using System.Buffers.Binary;

namespace TagSystem.Core.Hashing;

public readonly record struct Md5Hash(ulong A, ulong B)
{
    public const int Size = 16;

    public static Md5Hash FromBytes(ReadOnlySpan<byte> b)
    {
        if (b.Length != Size) throw new ArgumentException($"Expected {Size} bytes, got {b.Length}.", nameof(b));
        return new Md5Hash(BinaryPrimitives.ReadUInt64BigEndian(b), BinaryPrimitives.ReadUInt64BigEndian(b[8..]));
    }

    public void WriteTo(Span<byte> dest)
    {
        BinaryPrimitives.WriteUInt64BigEndian(dest, A);
        BinaryPrimitives.WriteUInt64BigEndian(dest[8..], B);
    }

    public byte[] ToArray()
    {
        var b = new byte[Size];
        WriteTo(b);
        return b;
    }

    public string ToHex() => Convert.ToHexStringLower(ToArray());

    public static bool TryParseHex(string? s, out Md5Hash hash)
    {
        hash = default;
        if (s is null || s.Length != Size * 2) return false;
        Span<byte> b = stackalloc byte[Size];
        if (Convert.FromHexString(s, b, out _, out var written) != System.Buffers.OperationStatus.Done || written != Size)
            return false;
        hash = FromBytes(b);
        return true;
    }

    public override string ToString() => ToHex();
}
```

```csharp
// src/TagSystem.Core/Library/LibraryLayout.cs
using TagSystem.Core.Hashing;

namespace TagSystem.Core.Library;

/// <summary>Every on-disk location of a library (spec §3, frame §5). Pure: no file access.</summary>
public sealed class LibraryLayout(string libraryRoot, string filesRoot, string backupFolder)
{
    public string LibraryRoot { get; } = libraryRoot;
    public string FilesRoot { get; } = filesRoot;
    public string BackupFolder { get; } = backupFolder;

    public string LibraryDb => Path.Combine(LibraryRoot, "library.db");
    public string ThumbsDb => Path.Combine(LibraryRoot, "thumbs.db");
    public string LockFile => Path.Combine(LibraryRoot, "library.lock");
    public string DecodingDir => Path.Combine(LibraryRoot, ".decoding");
    public string BackupTempDir => Path.Combine(LibraryRoot, ".backup-tmp");
    public string StagingDir => Path.Combine(FilesRoot, ".staging");
    public string TrashDir => Path.Combine(FilesRoot, ".trash");

    public static string Shard(Hash256 sha) => (sha.A >> 56).ToString("x2");

    public string StoredPath(Hash256 sha, string ext) => Path.Combine(FilesRoot, Shard(sha), $"{sha.ToHex()}.{ext}");
    public string StagedPath(Hash256 sha, string ext) => Path.Combine(StagingDir, $"{sha.ToHex()}.{ext}");
    public string StagingTempPath(Guid id) => Path.Combine(StagingDir, $"{id:N}.part");
    public string TrashPath(Hash256 sha, string ext) => Path.Combine(TrashDir, $"{sha.ToHex()}.{ext}");

    public LibraryLayout WithFilesRoot(string newFilesRoot) => new(LibraryRoot, newFilesRoot, BackupFolder);
    public LibraryLayout WithBackupFolder(string newBackupFolder) => new(LibraryRoot, FilesRoot, newBackupFolder);
}
```

```csharp
// src/TagSystem.Core/Library/ExtensionPolicy.cs
namespace TagSystem.Core.Library;

/// <summary>On-disk extension rules (spec §5 step 3, ST-M1-10).</summary>
public static class ExtensionPolicy
{
    // Windows executable / script / shortcut types (subset of the Attachment Manager list).
    private static readonly HashSet<string> Dangerous = new(StringComparer.OrdinalIgnoreCase)
    {
        "ade", "adp", "app", "appref-ms", "application", "bas", "bat", "chm", "cmd", "com", "cpl", "crt",
        "dll", "exe", "gadget", "hlp", "hta", "inf", "ins", "isp", "jar", "js", "jse", "lnk", "mde",
        "msc", "msh", "msi", "msix", "msp", "mst", "ocx", "pif", "ps1", "ps1xml", "ps2", "psc1", "psm1",
        "reg", "scf", "scr", "sct", "shb", "shs", "sys", "url", "vb", "vbe", "vbs", "vxd", "website",
        "ws", "wsc", "wsf", "wsh", "xbap", "library-ms", "settingcontent-ms", "search-ms", "diagcab",
    };

    public static bool IsDangerous(string ext) => Dangerous.Contains(ext);

    public static string ForStorage(string? sniffedExt, string arrivalName)
    {
        if (!string.IsNullOrEmpty(sniffedExt)) return sniffedExt;
        var dot = arrivalName.LastIndexOf('.');
        if (dot < 0 || dot == arrivalName.Length - 1) return "bin";
        var ext = arrivalName[(dot + 1)..].ToLowerInvariant();
        if (ext.Length > 10 || !ext.All(char.IsAsciiLetterOrDigit)) return "bin";
        return IsDangerous(ext) ? "bin" : ext;
    }
}
```

```csharp
// src/TagSystem.Core/Time/IClock.cs
namespace TagSystem.Core.Time;

public interface IClock { long NowMs { get; } }

public sealed class SystemClock : IClock
{
    public static readonly SystemClock Instance = new();
    public long NowMs => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
}
```

- [ ] **Step 4: Run** `dotnet test tests/TagSystem.Core.Tests` → PASS.

- [ ] **Step 5: Commit** (`bd-save`, bead ID in message).

---

### Task 3: Windows path rules and the file store (frame ST-2)

**Files:**
- Create: `src/TagSystem.Core/Files/WindowsPathRules.cs`, `IFileStore.cs`, `src/TagSystem.Media/Files/FileStore.cs`
- Test: `tests/TagSystem.Core.Tests/WindowsPathRulesTests.cs`, `tests/TagSystem.Media.Tests/FileStoreTests.cs`

**Interfaces:**
- Produces:
  - `static class WindowsPathRules { bool IsValidFileName(string name); string SanitizeForDisplay(string name); }` — rejects reserved names (`CON`, `PRN`, `AUX`, `NUL`, `COM1`–`COM9`, `LPT1`–`LPT9`, with or without extension), `<>:"/\|?*`, control chars, trailing dot/space. `SanitizeForDisplay` strips C0/C1 controls and bidi formatting (U+200E, U+200F, U+202A–U+202E, U+2066–U+2069) (ST-M1-10).
  - `interface IFileStore` with `Stream OpenRead(string path)`, `Stream CreateNew(string path)` (fails if exists; creates the parent dir), `void Flush(Stream s)` (flush to disk), `void MoveAtomic(string from, string to)` (same volume, no overwrite), `void Delete(string path)`, `bool Exists(string path)`, `FileStat? Stat(string path)`, `IEnumerable<FileStat> Enumerate(string dir)`, `void EnsureDirectory(string dir)`.
  - `readonly record struct FileStat(string Path, long Size, long LastWriteMs)`.
  - `sealed class FileStore(int retries = 5, int baseDelayMs = 50) : IFileStore` retrying `IOException`s that are sharing/lock violations (HResult `0x80070020`, `0x80070021`) with exponential backoff.

**Acceptance Criteria:**
- Reserved names, trailing dots/spaces and illegal chars are invalid on every OS.
- `SanitizeForDisplay("photo‮gpj.exe")` == `"photogpj.exe"`.
- `MoveAtomic` never overwrites an existing target (throws `IOException`).
- A sharing violation is retried; a test injects a fake that fails twice then succeeds (via a protected virtual `MoveCore`).

- [ ] **Step 1: Write the failing tests**

```csharp
// tests/TagSystem.Core.Tests/WindowsPathRulesTests.cs
using TagSystem.Core.Files;

namespace TagSystem.Core.Tests;

public class WindowsPathRulesTests
{
    [Theory]
    [InlineData("CON", false)]
    [InlineData("con.txt", false)]
    [InlineData("COM1.png", false)]
    [InlineData("LPT9", false)]
    [InlineData("a.", false)]
    [InlineData("a ", false)]
    [InlineData("a:b", false)]
    [InlineData("a\u0001b", false)]
    [InlineData("console.png", true)]
    [InlineData("ok name.jpg", true)]
    public void File_name_validity(string name, bool valid) => Assert.Equal(valid, WindowsPathRules.IsValidFileName(name));

    [Fact]
    public void Display_sanitizing_strips_bidi_and_controls()
    {
        Assert.Equal("photogpj.exe", WindowsPathRules.SanitizeForDisplay("photo‮gpj.exe"));
        Assert.Equal("ab", WindowsPathRules.SanitizeForDisplay("a\u0007⁦b⁩"));
    }
}
```

```csharp
// tests/TagSystem.Media.Tests/FileStoreTests.cs
using TagSystem.Media.Files;

namespace TagSystem.Media.Tests;

public sealed class FileStoreTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("ts-fs-").FullName;
    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public void MoveAtomic_does_not_overwrite()
    {
        var store = new FileStore();
        var a = Path.Combine(_dir, "a"); var b = Path.Combine(_dir, "b");
        File.WriteAllText(a, "1"); File.WriteAllText(b, "2");
        Assert.Throws<IOException>(() => store.MoveAtomic(a, b));
        Assert.Equal("2", File.ReadAllText(b));
    }

    [Fact]
    public void Sharing_violations_are_retried()
    {
        var store = new FlakyStore(failures: 2);
        var a = Path.Combine(_dir, "a"); File.WriteAllText(a, "1");
        store.MoveAtomic(a, Path.Combine(_dir, "sub", "c"));
        Assert.Equal(3, store.Calls);
        Assert.True(File.Exists(Path.Combine(_dir, "sub", "c")));
    }

    private sealed class FlakyStore(int failures) : FileStore(retries: 5, baseDelayMs: 1)
    {
        public int Calls { get; private set; }
        protected override void MoveCore(string from, string to)
        {
            Calls++;
            if (Calls <= failures) throw new IOException("in use", unchecked((int)0x80070020));
            base.MoveCore(from, to);
        }
    }
}
```

- [ ] **Step 2: Run** both test projects → FAIL.

- [ ] **Step 3: Implement.**

```csharp
// src/TagSystem.Core/Files/WindowsPathRules.cs
namespace TagSystem.Core.Files;

/// <summary>Windows file-name rules, enforced on every OS (frame ST-2).</summary>
public static class WindowsPathRules
{
    private static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    public static bool IsValidFileName(string name)
    {
        if (string.IsNullOrEmpty(name) || name.Length > 255) return false;
        if (name[^1] is '.' or ' ') return false;
        foreach (var c in name)
        {
            if (c < 32 || c is '<' or '>' or ':' or '"' or '/' or '\\' or '|' or '?' or '*') return false;
        }

        var stem = name.Split('.')[0];
        return !Reserved.Contains(stem);
    }

    public static string SanitizeForDisplay(string name)
    {
        var sb = new System.Text.StringBuilder(name.Length);
        foreach (var c in name)
        {
            if (c < 32 || (c >= 0x7F && c <= 0x9F)) continue;
            if (c is '‎' or '‏' || (c >= '‪' && c <= '‮') || (c >= '⁦' && c <= '⁩')) continue;
            sb.Append(c);
        }

        return sb.ToString();
    }
}
```

```csharp
// src/TagSystem.Core/Files/IFileStore.cs
namespace TagSystem.Core.Files;

public readonly record struct FileStat(string Path, long Size, long LastWriteMs);

/// <summary>All library file access goes through here (frame §7, ST-2).</summary>
public interface IFileStore
{
    Stream OpenRead(string path);
    Stream CreateNew(string path);
    void Flush(Stream stream);
    void MoveAtomic(string from, string to);
    void Delete(string path);
    bool Exists(string path);
    FileStat? Stat(string path);
    IEnumerable<FileStat> Enumerate(string directory);
    void EnsureDirectory(string directory);
}
```

```csharp
// src/TagSystem.Media/Files/FileStore.cs
using TagSystem.Core.Files;

namespace TagSystem.Media.Files;

public class FileStore(int retries = 5, int baseDelayMs = 50) : IFileStore
{
    private const int SharingViolation = unchecked((int)0x80070020);
    private const int LockViolation = unchecked((int)0x80070021);

    public Stream OpenRead(string path) => Retry(() =>
        new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 1 << 16, FileOptions.SequentialScan));

    public Stream CreateNew(string path) => Retry(() =>
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        return new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16);
    });

    public void Flush(Stream stream)
    {
        if (stream is FileStream fs) fs.Flush(flushToDisk: true);
        else stream.Flush();
    }

    public void MoveAtomic(string from, string to) => Retry(() =>
    {
        Directory.CreateDirectory(Path.GetDirectoryName(to)!);
        MoveCore(from, to);
        return 0;
    });

    protected virtual void MoveCore(string from, string to) => File.Move(from, to, overwrite: false);

    public void Delete(string path) => Retry(() => { File.Delete(path); return 0; });

    public bool Exists(string path) => File.Exists(path);

    public FileStat? Stat(string path)
    {
        var fi = new FileInfo(path);
        return fi.Exists ? new FileStat(path, fi.Length, new DateTimeOffset(fi.LastWriteTimeUtc).ToUnixTimeMilliseconds()) : null;
    }

    public IEnumerable<FileStat> Enumerate(string directory)
    {
        if (!Directory.Exists(directory)) yield break;
        var options = new EnumerationOptions { AttributesToSkip = FileAttributes.ReparsePoint, RecurseSubdirectories = false };
        foreach (var fi in new DirectoryInfo(directory).EnumerateFiles("*", options))
        {
            yield return new FileStat(fi.FullName, fi.Length, new DateTimeOffset(fi.LastWriteTimeUtc).ToUnixTimeMilliseconds());
        }
    }

    public void EnsureDirectory(string directory) => Directory.CreateDirectory(directory);

    private T Retry<T>(Func<T> op)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                return op();
            }
            catch (IOException e) when ((e.HResult == SharingViolation || e.HResult == LockViolation) && attempt < retries)
            {
                Thread.Sleep(baseDelayMs << attempt);
            }
        }
    }
}
```

- [ ] **Step 4: Run** → PASS. **Step 5: Commit.**

---

### Task 4: SQLite database, writer queue and migrations

**Files:**
- Create: `src/TagSystem.Data/Sql/SqliteDatabase.cs`, `WriteQueue.cs`, `SqlHelpers.cs`, `src/TagSystem.Data/Migrations/Migrator.cs`, `src/TagSystem.Data/Migrations/Library/0001_initial.sql`
- Test: `tests/TagSystem.Data.Tests/MigratorTests.cs`, `WriteQueueTests.cs`, `tests/TagSystem.Data.Tests/TempDir.cs`

**Interfaces:**
- Produces:
  - `sealed class SqliteDatabase(string path) : IAsyncDisposable` with `SqliteConnection OpenReader()` (read-only pragmas, caller disposes), `WriteQueue Writer`, `int UserVersion` (read).
  - `sealed class WriteQueue` with `Task<T> RunAsync<T>(Func<SqliteConnection, SqliteTransaction, T> work, CancellationToken ct = default)` — one dedicated writer connection, work items run one at a time, each in its own transaction (commit on success, rollback on exception, exception rethrown to the caller).
  - `static class Migrator` with `int Migrate(SqliteConnection conn, string resourcePrefix, Action? beforeFirstMigration)` → returns new version; throws `DatabaseTooNewException(int dbVersion, int appVersion)`.
  - `static class SqlHelpers` with `SqliteCommand Cmd(this SqliteConnection c, string sql, SqliteTransaction? tx = null)`, `SqliteCommand P(this SqliteCommand cmd, string name, object? value)` (null → `DBNull.Value`), `long? GetInt64OrNull(this SqliteDataReader r, int i)`, `byte[]? GetBlobOrNull(...)`, `string? GetStringOrNull(...)`.
  - Migration resource naming: `TagSystem.Data.Migrations.Library.0001_initial.sql` (prefix `TagSystem.Data.Migrations.Library.`).

**Acceptance Criteria:**
- Migrating an empty DB creates every table from spec §4 (including `motw_zone`, FTS triggers) and sets `user_version` = 1; running again is a no-op.
- A DB with `user_version` 99 throws `DatabaseTooNewException`.
- `beforeFirstMigration` runs only when the DB is non-empty and at least one migration is pending.
- Connections use WAL, `synchronous=NORMAL`, `foreign_keys=ON`, `busy_timeout=5000`, `temp_store=MEMORY`.
- Two concurrent `RunAsync` calls never overlap (test with a shared counter); a throwing work item rolls back and does not stop the queue.

- [ ] **Step 1: Write the schema** `src/TagSystem.Data/Migrations/Library/0001_initial.sql` — copy spec §4 verbatim (the `settings`, `files` with `motw_zone`, indexes, `file_names`, `file_names_fts`, `known_hashes`, `import_review` with `ix_import_review_sha`, `jobs` blocks; not `findings`, which Task 16 appends) and add the FTS triggers:

```sql
CREATE TRIGGER file_names_ai AFTER INSERT ON file_names BEGIN
  INSERT INTO file_names_fts(rowid, name) VALUES (new.id, new.name);
END;
CREATE TRIGGER file_names_ad AFTER DELETE ON file_names BEGIN
  INSERT INTO file_names_fts(file_names_fts, rowid, name) VALUES ('delete', old.id, old.name);
END;
```

- [ ] **Step 2: Write the failing tests**

```csharp
// tests/TagSystem.Data.Tests/TempDir.cs
namespace TagSystem.Data.Tests;

public sealed class TempDir : IDisposable
{
    public string Path { get; } = Directory.CreateTempSubdirectory("ts-data-").FullName;
    public string File(string name) => System.IO.Path.Combine(Path, name);
    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Directory.Delete(Path, recursive: true);
    }
}
```

```csharp
// tests/TagSystem.Data.Tests/MigratorTests.cs
using Microsoft.Data.Sqlite;
using TagSystem.Data.Migrations;
using TagSystem.Data.Sql;

namespace TagSystem.Data.Tests;

public class MigratorTests
{
    private const string Prefix = "TagSystem.Data.Migrations.Library.";

    [Fact]
    public void Empty_db_gets_all_tables_and_version_1()
    {
        using var tmp = new TempDir();
        var called = false;
        using (var c = new SqliteConnection($"Data Source={tmp.File("library.db")}"))
        {
            c.Open();
            Assert.Equal(1, Migrator.Migrate(c, Prefix, () => called = true));
            Assert.False(called);   // empty DB: no backup needed
            var tables = new List<string>();
            using var r = c.Cmd("SELECT name FROM sqlite_master WHERE type IN ('table','trigger') ORDER BY name").ExecuteReader();
            while (r.Read()) tables.Add(r.GetString(0));
            foreach (var t in new[] { "files", "file_names", "file_names_fts", "known_hashes", "import_review", "jobs", "settings", "file_names_ai", "file_names_ad" })
                Assert.Contains(t, tables);
            Assert.Equal(1, Migrator.Migrate(c, Prefix, () => called = true));   // no-op
            Assert.False(called);
        }
    }

    [Fact]
    public void Newer_db_is_refused()
    {
        using var tmp = new TempDir();
        using var c = new SqliteConnection($"Data Source={tmp.File("x.db")}");
        c.Open();
        c.Cmd("PRAGMA user_version = 99").ExecuteNonQuery();
        var e = Assert.Throws<DatabaseTooNewException>(() => Migrator.Migrate(c, Prefix, null));
        Assert.Equal(99, e.DatabaseVersion);
    }

    [Fact]
    public void Connections_use_wal_and_foreign_keys()
    {
        using var tmp = new TempDir();
        var db = new SqliteDatabase(tmp.File("library.db"));
        using var c = db.OpenReader();
        Assert.Equal("wal", (string)c.Cmd("PRAGMA journal_mode").ExecuteScalar()!);
        Assert.Equal(1L, (long)c.Cmd("PRAGMA foreign_keys").ExecuteScalar()!);
    }
}
```

```csharp
// tests/TagSystem.Data.Tests/WriteQueueTests.cs
using TagSystem.Data.Sql;

namespace TagSystem.Data.Tests;

public class WriteQueueTests
{
    [Fact]
    public async Task Work_items_never_overlap_and_failures_roll_back()
    {
        using var tmp = new TempDir();
        await using var db = new SqliteDatabase(tmp.File("w.db"));
        await db.Writer.RunAsync((c, tx) => c.Cmd("CREATE TABLE t(x INTEGER)", tx).ExecuteNonQuery());
        var active = 0; var maxActive = 0;
        var tasks = Enumerable.Range(0, 20).Select(i => db.Writer.RunAsync((c, tx) =>
        {
            var now = Interlocked.Increment(ref active);
            maxActive = Math.Max(maxActive, now);
            c.Cmd("INSERT INTO t VALUES ($x)", tx).P("$x", i).ExecuteNonQuery();
            Thread.Sleep(2);
            Interlocked.Decrement(ref active);
            if (i == 5) throw new InvalidOperationException("boom");
            return i;
        })).ToList();
        await Assert.ThrowsAsync<InvalidOperationException>(() => tasks[5]);
        await Task.WhenAll(tasks.Where((_, i) => i != 5));
        Assert.Equal(1, maxActive);
        var count = await db.Writer.RunAsync((c, tx) => (long)c.Cmd("SELECT count(*) FROM t", tx).ExecuteScalar()!);
        Assert.Equal(19L, count);
    }
}
```

- [ ] **Step 3: Run** `dotnet test tests/TagSystem.Data.Tests` → FAIL.

- [ ] **Step 4: Implement.**

```csharp
// src/TagSystem.Data/Sql/SqlHelpers.cs
using Microsoft.Data.Sqlite;

namespace TagSystem.Data.Sql;

public static class SqlHelpers
{
    public static SqliteCommand Cmd(this SqliteConnection c, string sql, SqliteTransaction? tx = null)
    {
        var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        cmd.Transaction = tx;
        return cmd;
    }

    public static SqliteCommand P(this SqliteCommand cmd, string name, object? value)
    {
        cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return cmd;
    }

    public static long? GetInt64OrNull(this SqliteDataReader r, int i) => r.IsDBNull(i) ? null : r.GetInt64(i);
    public static int? GetInt32OrNull(this SqliteDataReader r, int i) => r.IsDBNull(i) ? null : r.GetInt32(i);
    public static string? GetStringOrNull(this SqliteDataReader r, int i) => r.IsDBNull(i) ? null : r.GetString(i);
    public static byte[]? GetBlobOrNull(this SqliteDataReader r, int i) => r.IsDBNull(i) ? null : (byte[])r.GetValue(i);
}
```

```csharp
// src/TagSystem.Data/Sql/SqliteDatabase.cs
using Microsoft.Data.Sqlite;

namespace TagSystem.Data.Sql;

/// <summary>One SQLite file: a single writer (via <see cref="Writer"/>) and pooled readers (spec §4).</summary>
public sealed class SqliteDatabase : IAsyncDisposable
{
    private readonly string _connectionString;

    public SqliteDatabase(string path)
    {
        Path = path;
        _connectionString = new SqliteConnectionStringBuilder { DataSource = path, Pooling = true }.ToString();
        Writer = new WriteQueue(Open);
    }

    public string Path { get; }
    public WriteQueue Writer { get; }

    public SqliteConnection OpenReader() => Open();

    internal SqliteConnection Open()
    {
        var c = new SqliteConnection(_connectionString);
        c.Open();
        c.Cmd("PRAGMA journal_mode=WAL; PRAGMA synchronous=NORMAL; PRAGMA foreign_keys=ON; PRAGMA busy_timeout=5000; PRAGMA temp_store=MEMORY;").ExecuteNonQuery();
        return c;
    }

    public ValueTask DisposeAsync() => Writer.DisposeAsync();
}
```

```csharp
// src/TagSystem.Data/Sql/WriteQueue.cs
using System.Threading.Channels;
using Microsoft.Data.Sqlite;

namespace TagSystem.Data.Sql;

/// <summary>The single DB writer (frame §3): work items run one at a time, each in its own transaction.</summary>
public sealed class WriteQueue : IAsyncDisposable
{
    private readonly Channel<Func<SqliteConnection, Task>> _channel = Channel.CreateUnbounded<Func<SqliteConnection, Task>>(
        new UnboundedChannelOptions { SingleReader = true });
    private readonly Task _loop;

    internal WriteQueue(Func<SqliteConnection> open)
    {
        _loop = Task.Run(async () =>
        {
            SqliteConnection? conn = null;
            try
            {
                await foreach (var item in _channel.Reader.ReadAllAsync())
                {
                    conn ??= open();
                    await item(conn);
                }
            }
            finally
            {
                conn?.Dispose();
            }
        });
    }

    public Task<T> RunAsync<T>(Func<SqliteConnection, SqliteTransaction, T> work, CancellationToken ct = default)
    {
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_channel.Writer.TryWrite(conn =>
            {
                if (ct.IsCancellationRequested) { tcs.TrySetCanceled(ct); return Task.CompletedTask; }
                using var tx = conn.BeginTransaction();
                try
                {
                    var result = work(conn, tx);
                    tx.Commit();
                    tcs.TrySetResult(result);
                }
                catch (Exception e)
                {
                    tx.Rollback();
                    tcs.TrySetException(e);
                }

                return Task.CompletedTask;
            }))
        {
            tcs.TrySetException(new ObjectDisposedException(nameof(WriteQueue)));
        }

        return tcs.Task;
    }

    public async ValueTask DisposeAsync()
    {
        _channel.Writer.TryComplete();
        await _loop;
    }
}
```

```csharp
// src/TagSystem.Data/Migrations/Migrator.cs
using Microsoft.Data.Sqlite;
using TagSystem.Data.Sql;

namespace TagSystem.Data.Migrations;

public sealed class DatabaseTooNewException(int databaseVersion, int appVersion)
    : Exception($"The database is version {databaseVersion}; this app understands up to {appVersion}.")
{
    public int DatabaseVersion { get; } = databaseVersion;
    public int AppVersion { get; } = appVersion;
}

/// <summary>Applies embedded NNNN_name.sql scripts in order, one transaction each (spec §4).</summary>
public static class Migrator
{
    public static int Migrate(SqliteConnection conn, string resourcePrefix, Action? beforeFirstMigration)
    {
        var asm = typeof(Migrator).Assembly;
        var scripts = asm.GetManifestResourceNames()
            .Where(n => n.StartsWith(resourcePrefix, StringComparison.Ordinal) && n.EndsWith(".sql", StringComparison.Ordinal))
            .Select(n => (Name: n, Version: int.Parse(n.AsSpan(resourcePrefix.Length, 4))))
            .OrderBy(s => s.Version)
            .ToList();
        var appVersion = scripts.Count == 0 ? 0 : scripts[^1].Version;
        var current = Convert.ToInt32((long)conn.Cmd("PRAGMA user_version").ExecuteScalar()!);
        if (current > appVersion) throw new DatabaseTooNewException(current, appVersion);

        var pending = scripts.Where(s => s.Version > current).ToList();
        if (pending.Count == 0) return current;

        var hasTables = (long)conn.Cmd("SELECT count(*) FROM sqlite_master WHERE type='table'").ExecuteScalar()! > 0;
        if (hasTables) beforeFirstMigration?.Invoke();

        foreach (var (name, version) in pending)
        {
            using var stream = asm.GetManifestResourceStream(name)!;
            using var reader = new StreamReader(stream);
            var sql = reader.ReadToEnd();
            using var tx = conn.BeginTransaction();
            conn.Cmd(sql, tx).ExecuteNonQuery();
            conn.Cmd($"PRAGMA user_version = {version}", tx).ExecuteNonQuery();
            tx.Commit();
            current = version;
        }

        return current;
    }
}
```

- [ ] **Step 5: Run** → PASS. **Step 6: Commit.**

---

### Task 5: Library session: create/open, lock, settings, backups, start-up order (spec §3, ST-M1-8)

**Files:**
- Create: `src/TagSystem.Core/Library/LibrarySettings.cs`, `src/TagSystem.Data/Library/LibraryLock.cs`, `LibrarySession.cs`, `SettingsRepository.cs`, `BackupService.cs`
- Test: `tests/TagSystem.Data.Tests/LibrarySessionTests.cs`, `BackupServiceTests.cs`

**Interfaces:**
- Consumes: `LibraryLayout`, `SqliteDatabase`, `Migrator`, `IClock`, `IFileStore`.
- Produces:
  - `sealed record LibrarySettings` with properties and defaults: `FilesRoot` (null = default), `BackupFolder` (null = default), `NearMatchDistance = 8`, `LowDetailFloor = 0.02`, `PixelLimit = 268_000_000L`, `AnimationWorkCap = 2_000_000_000L`, `TrashDays = 30`, `RememberDeleted = true`, `DeleteOriginalsDefault = false`.
  - `sealed class SettingsRepository(SqliteDatabase db)` with `Task<LibrarySettings> LoadAsync()`, `Task SaveAsync(LibrarySettings s)` (key/value rows; unknown keys ignored).
  - `sealed class LibraryLock : IDisposable` with `static LibraryLock Acquire(string lockPath)` throwing `LibraryInUseException`.
  - `sealed class LibrarySession : IAsyncDisposable` with `static Task<LibrarySession> CreateAsync(string root, IClock clock, IFileStore files)` (fails if `library.db` exists), `static Task<LibrarySession> OpenAsync(string root, IClock clock, IFileStore files)` (fails if it does not), properties `Layout`, `Db`, `Settings` (`LibrarySettings`), `Backups` (`BackupService`), `Files` (`IFileStore`), `Clock`.
  - `sealed class BackupService(LibraryLayout layout, SqliteDatabase db, IClock clock, IFileStore files)` with `Task<string> CreateAsync(string reason)` (returns backup path; runs `Create` on the thread pool), `string Create(string reason)` (the same, synchronous, for the migration hook), `bool IsDailyDue()`, `void Rotate(int keep = 7)`. Backups are named `library-yyyyMMdd-HHmmss.db` (UTC).
- Start-up rule: `OpenAsync` does only lock → open DB → migrate (backup first when the DB is non-empty and migrations are pending) → load settings. The daily backup is **not** taken in `OpenAsync`; M1b schedules it 5 s after first paint via `IsDailyDue()`.

**Acceptance Criteria:**
- Create then open round-trips settings; a second `OpenAsync` on the same root throws `LibraryInUseException` until the first session is disposed.
- `OpenAsync` on a DB with a pending migration writes exactly one backup before migrating (test: a fake extra migration resource is not possible, so test `Migrator`'s callback through `LibrarySession` with a DB created at `user_version` 0 that already has a table).
- `CreateAsync` writes the backup via `VACUUM INTO` a temp file under `.backup-tmp/`, then moves it into the backup folder; only `library-*.db` files remain there; `Rotate` keeps the newest 7.
- `IsDailyDue()` is true when no backup is newer than 24 h (clock-driven test).

- [ ] **Step 1: Write the failing tests**

```csharp
// tests/TagSystem.Data.Tests/LibrarySessionTests.cs
using TagSystem.Data.Library;
using TagSystem.Media.Files;

namespace TagSystem.Data.Tests;

public class LibrarySessionTests
{
    [Fact]
    public async Task Create_open_and_lock()
    {
        using var tmp = new TempDir();
        var clock = new FakeClock(1_700_000_000_000);
        await using (var s = await LibrarySession.CreateAsync(tmp.Path, clock, new FileStore()))
        {
            await s.SaveSettingsAsync(s.Settings with { NearMatchDistance = 6 });
            await Assert.ThrowsAsync<LibraryInUseException>(() => LibrarySession.OpenAsync(tmp.Path, clock, new FileStore()));
        }

        await using var again = await LibrarySession.OpenAsync(tmp.Path, clock, new FileStore());
        Assert.Equal(6, again.Settings.NearMatchDistance);
        Assert.Equal(Path.Combine(tmp.Path, "files"), again.Layout.FilesRoot);
    }

    [Fact]
    public async Task Create_refuses_an_existing_library()
    {
        using var tmp = new TempDir();
        await using (await LibrarySession.CreateAsync(tmp.Path, new FakeClock(0), new FileStore())) { }
        await Assert.ThrowsAsync<InvalidOperationException>(() => LibrarySession.CreateAsync(tmp.Path, new FakeClock(0), new FileStore()));
    }
}

public sealed class FakeClock(long now) : TagSystem.Core.Time.IClock
{
    public long NowMs { get; set; } = now;
}
```

```csharp
// tests/TagSystem.Data.Tests/BackupServiceTests.cs
using TagSystem.Data.Library;
using TagSystem.Media.Files;

namespace TagSystem.Data.Tests;

public class BackupServiceTests
{
    [Fact]
    public async Task Backups_are_complete_files_rotated_to_seven()
    {
        using var tmp = new TempDir();
        var clock = new FakeClock(1_700_000_000_000);
        await using var s = await LibrarySession.CreateAsync(tmp.Path, clock, new FileStore());
        Assert.True(s.Backups.IsDailyDue());
        for (var i = 0; i < 9; i++)
        {
            await s.Backups.CreateAsync("test");
            clock.NowMs += 1000;
        }

        s.Backups.Rotate(7);
        var files = Directory.GetFiles(s.Layout.BackupFolder);
        Assert.Equal(7, files.Length);
        Assert.All(files, f => Assert.Matches(@"library-\d{8}-\d{6}\.db$", f));
        Assert.False(s.Backups.IsDailyDue());
        clock.NowMs += 25L * 3600 * 1000;
        Assert.True(s.Backups.IsDailyDue());
        Assert.Empty(Directory.GetFiles(s.Layout.BackupTempDir));
    }
}
```

- [ ] **Step 2: Run** → FAIL.

- [ ] **Step 3: Implement.**

```csharp
// src/TagSystem.Core/Library/LibrarySettings.cs
namespace TagSystem.Core.Library;

/// <summary>Per-library settings (spec §15). Null locations mean the default under the library root.</summary>
public sealed record LibrarySettings
{
    public string? FilesRoot { get; init; }
    public string? BackupFolder { get; init; }
    public int NearMatchDistance { get; init; } = 8;
    public double LowDetailFloor { get; init; } = 0.02;
    public long PixelLimit { get; init; } = 268_000_000L;
    public long AnimationWorkCap { get; init; } = 2_000_000_000L;
    public int TrashDays { get; init; } = 30;
    public bool RememberDeleted { get; init; } = true;
    public bool DeleteOriginalsDefault { get; init; }
}
```

```csharp
// src/TagSystem.Data/Library/SettingsRepository.cs
using System.Globalization;
using TagSystem.Core.Library;
using TagSystem.Data.Sql;

namespace TagSystem.Data.Library;

public sealed class SettingsRepository(SqliteDatabase db)
{
    public Task<LibrarySettings> LoadAsync()
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        using (var c = db.OpenReader())
        using (var r = c.Cmd("SELECT key, value FROM settings").ExecuteReader())
        {
            while (r.Read()) map[r.GetString(0)] = r.GetString(1);
        }

        var d = new LibrarySettings();
        string? S(string k) => map.TryGetValue(k, out var v) ? v : null;
        return Task.FromResult(d with
        {
            FilesRoot = S("files_root"),
            BackupFolder = S("backup_folder"),
            NearMatchDistance = S("near_match_distance") is { } a ? int.Parse(a, CultureInfo.InvariantCulture) : d.NearMatchDistance,
            LowDetailFloor = S("low_detail_floor") is { } b ? double.Parse(b, CultureInfo.InvariantCulture) : d.LowDetailFloor,
            PixelLimit = S("pixel_limit") is { } p ? long.Parse(p, CultureInfo.InvariantCulture) : d.PixelLimit,
            AnimationWorkCap = S("animation_work_cap") is { } w ? long.Parse(w, CultureInfo.InvariantCulture) : d.AnimationWorkCap,
            TrashDays = S("trash_days") is { } t ? int.Parse(t, CultureInfo.InvariantCulture) : d.TrashDays,
            RememberDeleted = S("remember_deleted") is { } rd ? rd == "1" : d.RememberDeleted,
            DeleteOriginalsDefault = S("delete_originals_default") is { } x ? x == "1" : d.DeleteOriginalsDefault,
        });
    }

    public Task SaveAsync(LibrarySettings s) => db.Writer.RunAsync((c, tx) =>
    {
        void Put(string k, string? v)
        {
            if (v is null) c.Cmd("DELETE FROM settings WHERE key=$k", tx).P("$k", k).ExecuteNonQuery();
            else c.Cmd("INSERT INTO settings(key,value) VALUES($k,$v) ON CONFLICT(key) DO UPDATE SET value=excluded.value", tx)
                  .P("$k", k).P("$v", v).ExecuteNonQuery();
        }

        var inv = CultureInfo.InvariantCulture;
        Put("files_root", s.FilesRoot);
        Put("backup_folder", s.BackupFolder);
        Put("near_match_distance", s.NearMatchDistance.ToString(inv));
        Put("low_detail_floor", s.LowDetailFloor.ToString("R", inv));
        Put("pixel_limit", s.PixelLimit.ToString(inv));
        Put("animation_work_cap", s.AnimationWorkCap.ToString(inv));
        Put("trash_days", s.TrashDays.ToString(inv));
        Put("remember_deleted", s.RememberDeleted ? "1" : "0");
        Put("delete_originals_default", s.DeleteOriginalsDefault ? "1" : "0");
        return 0;
    });
}
```

```csharp
// src/TagSystem.Data/Library/LibraryLock.cs
namespace TagSystem.Data.Library;

public sealed class LibraryInUseException(string root) : Exception($"The library at {root} is already open.");

/// <summary>Exclusive handle on library.lock; the OS releases it if the process dies (spec §3).</summary>
public sealed class LibraryLock : IDisposable
{
    private readonly FileStream _stream;
    private LibraryLock(FileStream s) => _stream = s;

    public static LibraryLock Acquire(string lockPath)
    {
        try
        {
            return new LibraryLock(new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None));
        }
        catch (IOException)
        {
            throw new LibraryInUseException(Path.GetDirectoryName(lockPath)!);
        }
    }

    public void Dispose() => _stream.Dispose();
}
```

On Linux `FileShare.None` is advisory via `flock` in .NET and works between .NET processes, which is what the test needs.

```csharp
// src/TagSystem.Data/Library/BackupService.cs
using System.Globalization;
using TagSystem.Core.Files;
using TagSystem.Core.Library;
using TagSystem.Core.Time;
using TagSystem.Data.Sql;

namespace TagSystem.Data.Library;

/// <summary>Rolling VACUUM INTO backups written outside sync folders first (spec §3, ST-M1-8).</summary>
public sealed class BackupService(LibraryLayout layout, SqliteDatabase db, IClock clock, IFileStore files)
{
    private const string Pattern = "library-*.db";

    public Task<string> CreateAsync(string reason) => Task.Run(() => Create(reason));

    /// <summary>Synchronous form, for the migrator's before-first-migration hook at start-up.</summary>
    public string Create(string reason)
    {
        files.EnsureDirectory(layout.BackupTempDir);
        files.EnsureDirectory(layout.BackupFolder);
        var stamp = DateTimeOffset.FromUnixTimeMilliseconds(clock.NowMs).UtcDateTime.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        var temp = Path.Combine(layout.BackupTempDir, $"library-{stamp}.db.tmp");
        if (files.Exists(temp)) files.Delete(temp);
        using (var c = db.OpenReader())
        {
            c.Cmd("VACUUM INTO $p").P("$p", temp).ExecuteNonQuery();
        }

        var final = Path.Combine(layout.BackupFolder, $"library-{stamp}.db");
        if (files.Exists(final)) files.Delete(final);
        if (SameVolume(temp, final))
        {
            files.MoveAtomic(temp, final);
        }
        else
        {
            var partial = final + ".partial";
            File.Copy(temp, partial, overwrite: true);
            files.MoveAtomic(partial, final);
            files.Delete(temp);
        }

        return final;
    }

    public bool IsDailyDue()
    {
        var newest = files.Enumerate(layout.BackupFolder)
            .Where(f => Path.GetFileName(f.Path).StartsWith("library-", StringComparison.Ordinal) && f.Path.EndsWith(".db", StringComparison.Ordinal))
            .Select(f => ParseStamp(Path.GetFileName(f.Path)))
            .DefaultIfEmpty(long.MinValue)
            .Max();
        return newest == long.MinValue || clock.NowMs - newest > 24L * 3600 * 1000;
    }

    public void Rotate(int keep = 7)
    {
        foreach (var old in Directory.GetFiles(layout.BackupFolder, Pattern).OrderByDescending(p => p, StringComparer.Ordinal).Skip(keep))
            files.Delete(old);
    }

    private static long ParseStamp(string name) =>
        DateTime.TryParseExact(name.AsSpan(8, 15), "yyyyMMdd-HHmmss", CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var dt)
            ? new DateTimeOffset(dt).ToUnixTimeMilliseconds() : long.MinValue;

    private static bool SameVolume(string a, string b) =>
        string.Equals(Path.GetPathRoot(Path.GetFullPath(a)), Path.GetPathRoot(Path.GetFullPath(b)), StringComparison.OrdinalIgnoreCase);
}
```

```csharp
// src/TagSystem.Data/Library/LibrarySession.cs
using Microsoft.Data.Sqlite;
using TagSystem.Core.Files;
using TagSystem.Core.Library;
using TagSystem.Core.Time;
using TagSystem.Data.Migrations;
using TagSystem.Data.Sql;

namespace TagSystem.Data.Library;

public sealed class LibrarySession : IAsyncDisposable
{
    private const string LibraryMigrations = "TagSystem.Data.Migrations.Library.";
    private readonly LibraryLock _lock;
    private readonly SettingsRepository _settingsRepo;

    private LibrarySession(LibraryLock l, LibraryLayout layout, SqliteDatabase db, LibrarySettings settings, IClock clock, IFileStore files)
    {
        _lock = l;
        Layout = layout;
        Db = db;
        Settings = settings;
        Clock = clock;
        Files = files;
        _settingsRepo = new SettingsRepository(db);
        Backups = new BackupService(layout, db, clock, files);
    }

    public LibraryLayout Layout { get; private set; }
    public SqliteDatabase Db { get; }
    public LibrarySettings Settings { get; private set; }
    public BackupService Backups { get; private set; }
    public IClock Clock { get; }
    public IFileStore Files { get; }

    /// <summary>Test-only crash points (spec §9.2); a no-op in production. Set by Data.Tests via InternalsVisibleTo.</summary>
    internal ICrashPoints Crash { get; set; } = NoCrashPoints.Instance;

    public static Task<LibrarySession> CreateAsync(string root, IClock clock, IFileStore files)
    {
        if (File.Exists(Path.Combine(root, "library.db"))) throw new InvalidOperationException($"A library already exists at {root}.");
        Directory.CreateDirectory(root);
        return OpenCoreAsync(root, clock, files);
    }

    public static Task<LibrarySession> OpenAsync(string root, IClock clock, IFileStore files)
    {
        if (!File.Exists(Path.Combine(root, "library.db"))) throw new FileNotFoundException("No library here.", Path.Combine(root, "library.db"));
        return OpenCoreAsync(root, clock, files);
    }

    private static async Task<LibrarySession> OpenCoreAsync(string root, IClock clock, IFileStore files)
    {
        var defaults = new LibraryLayout(root, Path.Combine(root, "files"), Path.Combine(root, "backups"));
        var lck = LibraryLock.Acquire(defaults.LockFile);
        try
        {
            var db = new SqliteDatabase(defaults.LibraryDb);
            using (var c = db.OpenReader())
            {
                var backups = new BackupService(defaults, db, clock, files);
                Migrator.Migrate(c, LibraryMigrations, () => backups.Create("before migration"));
            }

            var settings = await new SettingsRepository(db).LoadAsync();
            var layout = new LibraryLayout(root, settings.FilesRoot ?? defaults.FilesRoot, settings.BackupFolder ?? defaults.BackupFolder);
            files.EnsureDirectory(layout.StagingDir);
            files.EnsureDirectory(layout.TrashDir);
            files.EnsureDirectory(layout.DecodingDir);
            return new LibrarySession(lck, layout, db, settings, clock, files);
        }
        catch
        {
            lck.Dispose();
            throw;
        }
    }

    public async Task SaveSettingsAsync(LibrarySettings s)
    {
        await _settingsRepo.SaveAsync(s);
        Settings = s;
        Layout = new LibraryLayout(Layout.LibraryRoot,
            s.FilesRoot ?? Path.Combine(Layout.LibraryRoot, "files"),
            s.BackupFolder ?? Path.Combine(Layout.LibraryRoot, "backups"));
        Backups = new BackupService(Layout, Db, Clock, Files);
    }

    public async ValueTask DisposeAsync()
    {
        await Db.DisposeAsync();
        SqliteConnection.ClearAllPools();
        _lock.Dispose();
    }
}
```

Note: `SaveSettingsAsync` changing `FilesRoot` directly is only for tests and first setup; moving an existing files root goes through `MoveFilesRoot` (Task 17).

- [ ] **Step 4: Run** → PASS. **Step 5: Commit.**

</content>
</invoke>
---

### Task 6: Job scheduler and job store (frame §7)

**Files:**
- Create: `src/TagSystem.Core/Jobs/JobRecord.cs`, `IJobStore.cs`, `JobScheduler.cs`, `JobJson.cs`, `PauseQueueException.cs`, `src/TagSystem.Data/Repositories/JobStore.cs`
- Modify: `src/TagSystem.Data/TagSystem.Data.csproj` (`<InternalsVisibleTo Include="TagSystem.Data.Tests" />` if not present)
- Test: `tests/TagSystem.Core.Tests/JobSchedulerTests.cs`, `tests/TagSystem.Data.Tests/JobStoreTests.cs`

**Interfaces:**
- Produces:
  - `enum JobState { Queued, Running, Done, Failed, Cancelled }`; `sealed record JobRecord(long Id, string Type, string Payload, JobState State, string? Outcome, int Priority, int Attempts, string? LastError, long? BatchId)`.
  - `interface IJobStore { Task<long> AddAsync(string type, string payload, int priority, long? batchId); Task<IReadOnlyList<long>> AddManyAsync(string type, IReadOnlyList<string> payloads, int priority, long? batchId); Task SetStateAsync(long id, JobState state, string? outcome = null, string? error = null); Task<IReadOnlyList<JobRecord>> LoadUnfinishedAsync(); Task DeleteBatchAsync(long batchId); }`
  - `delegate Task<string?> JobHandler(JobRecord job, IProgress<double> progress, CancellationToken ct)` — returns the outcome string.
  - `sealed class JobScheduler(IJobStore store, int maxConcurrency) : IAsyncDisposable` with `void Register(string type, JobHandler handler)`, `Task<long> EnqueueAsync(string type, string payload, int priority = 0, long? batchId = null)`, `Task<IReadOnlyList<long>> EnqueueManyAsync(string type, IReadOnlyList<string> payloads, int priority = 0, long? batchId = null)` (one store transaction per 1,000 jobs, so dropping a 100,000-file folder is 100 commits, not 100,000; ids come back in payload order), `Task ResumeAsync()` (re-queues `Queued` and `Running` jobs from the store: a `Running` job at start-up was interrupted), `bool Cancel(long id)`, `event Action<long, JobState, string?>? StateChanged`, `Task WhenIdleAsync()` (tests; completes when nothing runs and every queued job belongs to a paused type), and pausing (spec §9.1): `void Pause(string type, string reason)`, `void Resume(string type)`, `bool IsPaused(string type)`, `event Action<string, string?>? PauseChanged` (reason null = resumed).
  - `sealed class PauseQueueException(string reason) : Exception(reason)` with `string Reason` — thrown by a handler to put its job back to `Queued` (not `Failed`) and pause its job type.
  - `static class ResourceGates` — `SemaphoreSlim Io` (2 slots), `SemaphoreSlim Cpu` (`Environment.ProcessorCount`), created per pipeline instance (see Task 13), not global.
  - `[JsonSerializable(typeof(ImportJobPayload))] partial class JobJson : JsonSerializerContext` and `sealed record ImportJobPayload(string SourcePath, string ArrivalName, bool DeleteOriginal)`.

**Acceptance Criteria:**
- Higher priority runs first; at most `maxConcurrency` handlers run at once.
- A handler exception marks the job `Failed` with the message; a cancelled job ends `Cancelled`.
- `ResumeAsync` re-runs jobs left `Queued` or `Running` in the store, exactly once each.
- A handler throwing `PauseQueueException("disk_full")` leaves its job `Queued`, pauses that type (`PauseChanged("t", "disk_full")`), lets other types run, and `Resume("t")` runs the job again.
- `JobStore` persists state across `SqliteDatabase` instances.
- `EnqueueManyAsync` with 2,500 payloads runs every job once; `JobStore.AddManyAsync` with 2,500 payloads writes them in 3 transactions and returns ascending ids in payload order.

- [ ] **Step 1: Write the failing tests**

```csharp
// tests/TagSystem.Core.Tests/JobSchedulerTests.cs
using System.Collections.Concurrent;
using TagSystem.Core.Jobs;

namespace TagSystem.Core.Tests;

public class JobSchedulerTests
{
    [Fact]
    public async Task Runs_by_priority_with_bounded_concurrency()
    {
        var store = new MemoryJobStore();
        await using var s = new JobScheduler(store, maxConcurrency: 2);
        var running = 0; var max = 0; var order = new ConcurrentQueue<string>();
        var gate = new TaskCompletionSource();
        s.Register("t", async (job, _, ct) =>
        {
            var n = Interlocked.Increment(ref running);
            max = Math.Max(max, n);
            order.Enqueue(job.Payload);
            if (job.Payload == "block") await gate.Task;
            await Task.Delay(5, ct);
            Interlocked.Decrement(ref running);
            return "ok";
        });
        await s.EnqueueAsync("t", "block", priority: 100);
        await s.EnqueueAsync("t", "block", priority: 100);
        await s.EnqueueAsync("t", "low", priority: 0);
        await s.EnqueueAsync("t", "high", priority: 10);
        gate.SetResult();
        await s.WhenIdleAsync();
        Assert.Equal(2, max);
        Assert.Equal(new[] { "block", "block", "high", "low" }, order.ToArray());
    }

    [Fact]
    public async Task Failures_and_resume()
    {
        var store = new MemoryJobStore();
        var id = await store.AddAsync("t", "left-running", 0, null);
        await store.SetStateAsync(id, JobState.Running);
        await using var s = new JobScheduler(store, 1);
        var ran = new ConcurrentBag<string>();
        s.Register("t", (job, _, _) => { ran.Add(job.Payload); return job.Payload == "bad" ? throw new InvalidOperationException("nope") : Task.FromResult<string?>("ok"); });
        await s.ResumeAsync();
        var bad = await s.EnqueueAsync("t", "bad");
        await s.WhenIdleAsync();
        Assert.Contains("left-running", ran);
        Assert.Equal(JobState.Failed, store.Get(bad).State);
        Assert.Equal("nope", store.Get(bad).LastError);
        Assert.Equal(JobState.Done, store.Get(id).State);
    }

    [Fact]
    public async Task EnqueueMany_runs_every_job_once()
    {
        var store = new MemoryJobStore();
        await using var s = new JobScheduler(store, 4);
        var ran = new ConcurrentBag<string>();
        s.Register("t", (job, _, _) => { ran.Add(job.Payload); return Task.FromResult<string?>("ok"); });
        var payloads = Enumerable.Range(0, 2500).Select(i => i.ToString()).ToList();
        var ids = await s.EnqueueManyAsync("t", payloads, priority: 1, batchId: 9);
        await s.WhenIdleAsync();
        Assert.Equal(2500, ids.Distinct().Count());
        Assert.Equal(payloads.Order(), ran.Order());
        Assert.All(ids, id => Assert.Equal(JobState.Done, store.Get(id).State));
    }

    [Fact]
    public async Task Pause_requeues_the_job_and_holds_its_type_until_resumed()
    {
        var store = new MemoryJobStore();
        await using var s = new JobScheduler(store, 1);
        var attempts = 0;
        string? reason = "unset";
        s.PauseChanged += (_, r) => reason = r;
        s.Register("t", (_, _, _) => Interlocked.Increment(ref attempts) == 1
            ? throw new PauseQueueException("disk_full")
            : Task.FromResult<string?>("ok"));
        s.Register("other", (_, _, _) => Task.FromResult<string?>("ok"));

        var id = await s.EnqueueAsync("t", "a");
        await s.WhenIdleAsync();
        var other = await s.EnqueueAsync("other", "b");
        await s.WhenIdleAsync();

        Assert.Equal("disk_full", reason);
        Assert.True(s.IsPaused("t"));
        Assert.Equal(JobState.Queued, store.Get(id).State);
        Assert.Equal(JobState.Done, store.Get(other).State);
        Assert.Equal(1, attempts);

        s.Resume("t");
        await s.WhenIdleAsync();
        Assert.Equal(JobState.Done, store.Get(id).State);
        Assert.Equal(2, attempts);
        Assert.Null(reason);
    }
}

public sealed class MemoryJobStore : IJobStore
{
    private readonly ConcurrentDictionary<long, JobRecord> _jobs = new();
    private long _next;
    public JobRecord Get(long id) => _jobs[id];
    public Task<long> AddAsync(string type, string payload, int priority, long? batchId)
    {
        var id = Interlocked.Increment(ref _next);
        _jobs[id] = new JobRecord(id, type, payload, JobState.Queued, null, priority, 0, null, batchId);
        return Task.FromResult(id);
    }
    public async Task<IReadOnlyList<long>> AddManyAsync(string type, IReadOnlyList<string> payloads, int priority, long? batchId)
    {
        var ids = new List<long>(payloads.Count);
        foreach (var p in payloads) ids.Add(await AddAsync(type, p, priority, batchId));
        return ids;
    }
    public Task SetStateAsync(long id, JobState state, string? outcome = null, string? error = null)
    {
        _jobs.AddOrUpdate(id, _ => throw new KeyNotFoundException(), (_, j) => j with { State = state, Outcome = outcome ?? j.Outcome, LastError = error, Attempts = state == JobState.Running ? j.Attempts + 1 : j.Attempts });
        return Task.CompletedTask;
    }
    public Task<IReadOnlyList<JobRecord>> LoadUnfinishedAsync() =>
        Task.FromResult<IReadOnlyList<JobRecord>>(_jobs.Values.Where(j => j.State is JobState.Queued or JobState.Running).OrderBy(j => j.Id).ToList());
    public Task DeleteBatchAsync(long batchId)
    {
        foreach (var j in _jobs.Values.Where(j => j.BatchId == batchId)) _jobs.TryRemove(j.Id, out _);
        return Task.CompletedTask;
    }
}
```

```csharp
// tests/TagSystem.Data.Tests/JobStoreTests.cs
using TagSystem.Core.Jobs;
using TagSystem.Data.Repositories;
using TagSystem.Data.Library;
using TagSystem.Media.Files;

namespace TagSystem.Data.Tests;

public class JobStoreTests
{
    [Fact]
    public async Task Persists_unfinished_jobs()
    {
        using var tmp = new TempDir();
        long id;
        await using (var s = await LibrarySession.CreateAsync(tmp.Path, new FakeClock(5), new FileStore()))
        {
            var store = new JobStore(s.Db, s.Clock);
            id = await store.AddAsync("import", "{}", 1, 42);
            await store.SetStateAsync(id, JobState.Running);
        }

        await using var again = await LibrarySession.OpenAsync(tmp.Path, new FakeClock(6), new FileStore());
        var jobs = await new JobStore(again.Db, again.Clock).LoadUnfinishedAsync();
        var job = Assert.Single(jobs);
        Assert.Equal(id, job.Id);
        Assert.Equal(JobState.Running, job.State);
        Assert.Equal(42, job.BatchId);
        Assert.Equal(1, job.Attempts);
    }

    [Fact]
    public async Task AddMany_commits_a_thousand_jobs_per_transaction()
    {
        using var tmp = new TempDir();
        await using var s = await LibrarySession.CreateAsync(tmp.Path, new FakeClock(5), new FileStore());
        var store = new JobStore(s.Db, s.Clock);
        var payloads = Enumerable.Range(0, 2500).Select(i => $"{{\"n\":{i}}}").ToList();
        var ids = await store.AddManyAsync("import", payloads, 1, 7);
        Assert.Equal(3, store.TransactionsForTests);
        Assert.Equal(2500, ids.Count);
        Assert.True(ids.Zip(ids.Skip(1)).All(p => p.First < p.Second));
        var jobs = await store.LoadUnfinishedAsync();
        Assert.Equal(payloads, jobs.OrderBy(j => j.Id).Select(j => j.Payload));
        Assert.All(jobs, j => Assert.Equal(7, j.BatchId));
    }
}
```

- [ ] **Step 2: Run** → FAIL.

- [ ] **Step 3: Implement.**

```csharp
// src/TagSystem.Core/Jobs/JobRecord.cs
namespace TagSystem.Core.Jobs;

public enum JobState { Queued, Running, Done, Failed, Cancelled }

public sealed record JobRecord(long Id, string Type, string Payload, JobState State, string? Outcome,
    int Priority, int Attempts, string? LastError, long? BatchId);

public delegate Task<string?> JobHandler(JobRecord job, IProgress<double> progress, CancellationToken ct);
```

```csharp
// src/TagSystem.Core/Jobs/IJobStore.cs
namespace TagSystem.Core.Jobs;

public interface IJobStore
{
    Task<long> AddAsync(string type, string payload, int priority, long? batchId);
    Task<IReadOnlyList<long>> AddManyAsync(string type, IReadOnlyList<string> payloads, int priority, long? batchId);
    Task SetStateAsync(long id, JobState state, string? outcome = null, string? error = null);
    Task<IReadOnlyList<JobRecord>> LoadUnfinishedAsync();
    Task DeleteBatchAsync(long batchId);
}
```

```csharp
// src/TagSystem.Core/Jobs/JobJson.cs
using System.Text.Json.Serialization;

namespace TagSystem.Core.Jobs;

public sealed record ImportJobPayload(string SourcePath, string ArrivalName, bool DeleteOriginal);

[JsonSerializable(typeof(ImportJobPayload))]
public sealed partial class JobJson : JsonSerializerContext;
```

```csharp
// src/TagSystem.Core/Jobs/PauseQueueException.cs
namespace TagSystem.Core.Jobs;

/// <summary>Thrown by a job handler to requeue its job and pause its job type (spec §9.1: disk full).</summary>
public sealed class PauseQueueException(string reason) : Exception(reason)
{
    public string Reason { get; } = reason;
}
```

```csharp
// src/TagSystem.Core/Jobs/JobScheduler.cs
namespace TagSystem.Core.Jobs;

/// <summary>Persistent, prioritized, bounded job runner (frame §7). The UI thread never runs jobs.</summary>
public sealed class JobScheduler : IAsyncDisposable
{
    private readonly IJobStore _store;
    private readonly int _max;
    private readonly Dictionary<string, JobHandler> _handlers = new(StringComparer.Ordinal);
    private readonly PriorityQueue<JobRecord, (int, long)> _queue = new();
    private readonly Dictionary<long, CancellationTokenSource> _running = new();
    private readonly Dictionary<string, string> _paused = new(StringComparer.Ordinal);
    private readonly object _lock = new();
    private readonly CancellationTokenSource _shutdown = new();
    private TaskCompletionSource _idle = NewIdle(true);

    public JobScheduler(IJobStore store, int maxConcurrency)
    {
        _store = store;
        _max = Math.Max(1, maxConcurrency);
    }

    public event Action<long, JobState, string?>? StateChanged;

    public event Action<string, string?>? PauseChanged;

    public void Register(string type, JobHandler handler) => _handlers[type] = handler;

    public async Task<long> EnqueueAsync(string type, string payload, int priority = 0, long? batchId = null)
    {
        var id = await _store.AddAsync(type, payload, priority, batchId);
        Push(new JobRecord(id, type, payload, JobState.Queued, null, priority, 0, null, batchId));
        return id;
    }

    /// <summary>Adds many jobs at once: the store writes 1,000 per transaction, and the queue is pumped once.</summary>
    public async Task<IReadOnlyList<long>> EnqueueManyAsync(string type, IReadOnlyList<string> payloads, int priority = 0, long? batchId = null)
    {
        var ids = await _store.AddManyAsync(type, payloads, priority, batchId);
        lock (_lock)
        {
            for (var i = 0; i < ids.Count; i++)
                _queue.Enqueue(new JobRecord(ids[i], type, payloads[i], JobState.Queued, null, priority, 0, null, batchId), (-priority, ids[i]));
            if (ids.Count > 0 && _idle.Task.IsCompleted) _idle = NewIdle(false);
            Pump();
        }

        return ids;
    }

    public async Task ResumeAsync()
    {
        foreach (var job in await _store.LoadUnfinishedAsync()) Push(job with { State = JobState.Queued });
    }

    public bool Cancel(long id)
    {
        lock (_lock)
        {
            if (_running.TryGetValue(id, out var cts)) { cts.Cancel(); return true; }
        }

        return false;
    }

    public Task WhenIdleAsync() { lock (_lock) return _idle.Task; }

    public bool IsPaused(string type) { lock (_lock) return _paused.ContainsKey(type); }

    public void Pause(string type, string reason)
    {
        lock (_lock)
        {
            if (!_paused.TryAdd(type, reason)) return;
        }

        PauseChanged?.Invoke(type, reason);
    }

    public void Resume(string type)
    {
        lock (_lock)
        {
            if (!_paused.Remove(type)) return;
            if (_idle.Task.IsCompleted && HasRunnable()) _idle = NewIdle(false);
            Pump();
        }

        PauseChanged?.Invoke(type, null);
    }

    private bool HasRunnable()
    {
        foreach (var (job, _) in _queue.UnorderedItems)
        {
            if (!_paused.ContainsKey(job.Type)) return true;
        }

        return false;
    }

    private void Push(JobRecord job)
    {
        lock (_lock)
        {
            _queue.Enqueue(job, (-job.Priority, job.Id));
            if (_idle.Task.IsCompleted) _idle = NewIdle(false);
            Pump();
        }
    }

    private void Pump()
    {
        List<JobRecord>? held = null;
        while (_running.Count < _max && _queue.TryDequeue(out var job, out _))
        {
            if (_paused.ContainsKey(job.Type)) { (held ??= []).Add(job); continue; }
            var cts = CancellationTokenSource.CreateLinkedTokenSource(_shutdown.Token);
            _running[job.Id] = cts;
            _ = Task.Run(() => RunAsync(job, cts.Token));
        }

        if (held is not null)
        {
            foreach (var job in held) _queue.Enqueue(job, (-job.Priority, job.Id));
        }

        if (_running.Count == 0 && !HasRunnable()) _idle.TrySetResult();
    }

    private async Task RunAsync(JobRecord job, CancellationToken ct)
    {
        JobState final;
        string? outcome = null, error = null;
        try
        {
            await _store.SetStateAsync(job.Id, JobState.Running);
            StateChanged?.Invoke(job.Id, JobState.Running, null);
            if (!_handlers.TryGetValue(job.Type, out var handler)) throw new InvalidOperationException($"No handler for job type '{job.Type}'.");
            outcome = await handler(job, new Progress<double>(), ct);
            final = JobState.Done;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            final = JobState.Cancelled;
        }
        catch (PauseQueueException p)
        {
            await _store.SetStateAsync(job.Id, JobState.Queued, error: p.Reason);
            Pause(job.Type, p.Reason);
            lock (_lock)
            {
                _running.Remove(job.Id);
                _queue.Enqueue(job with { State = JobState.Queued }, (-job.Priority, job.Id));
                Pump();
            }

            StateChanged?.Invoke(job.Id, JobState.Queued, null);
            return;
        }
        catch (Exception e)
        {
            final = JobState.Failed;
            error = e.Message;
        }

        if (!_shutdown.IsCancellationRequested || final != JobState.Cancelled)
            await _store.SetStateAsync(job.Id, final, outcome, error);   // on shutdown, leave it Running so it resumes
        StateChanged?.Invoke(job.Id, final, outcome);
        lock (_lock)
        {
            _running.Remove(job.Id);
            Pump();
        }
    }

    private static TaskCompletionSource NewIdle(bool done)
    {
        var t = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (done) t.SetResult();
        return t;
    }

    public async ValueTask DisposeAsync()
    {
        _shutdown.Cancel();
        Task idle;
        lock (_lock) { _queue.Clear(); idle = _running.Count == 0 ? Task.CompletedTask : _idle.Task; }
        await idle.WaitAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(false);
    }
}
```

```csharp
// src/TagSystem.Data/Repositories/JobStore.cs
using TagSystem.Core.Jobs;
using TagSystem.Core.Time;
using TagSystem.Data.Sql;

namespace TagSystem.Data.Repositories;

public sealed class JobStore(SqliteDatabase db, IClock clock) : IJobStore
{
    private static string S(JobState s) => s.ToString().ToLowerInvariant();

    public Task<long> AddAsync(string type, string payload, int priority, long? batchId) => db.Writer.RunAsync((c, tx) =>
        (long)c.Cmd("""
            INSERT INTO jobs(type,payload,state,priority,batch_id,created_at,updated_at)
            VALUES($t,$p,'queued',$pr,$b,$now,$now) RETURNING id
            """, tx).P("$t", type).P("$p", payload).P("$pr", priority).P("$b", batchId).P("$now", clock.NowMs).ExecuteScalar()!);

    private const int AddManyChunk = 1000;
    private int _transactions;

    internal int TransactionsForTests => _transactions;

    public async Task<IReadOnlyList<long>> AddManyAsync(string type, IReadOnlyList<string> payloads, int priority, long? batchId)
    {
        var ids = new List<long>(payloads.Count);
        for (var start = 0; start < payloads.Count; start += AddManyChunk)
        {
            var first = start;
            var end = Math.Min(start + AddManyChunk, payloads.Count);
            var part = await db.Writer.RunAsync((c, tx) =>
            {
                Interlocked.Increment(ref _transactions);
                var chunk = new List<long>(end - first);
                using var cmd = c.Cmd("""
                    INSERT INTO jobs(type,payload,state,priority,batch_id,created_at,updated_at)
                    VALUES($t,$p,'queued',$pr,$b,$now,$now) RETURNING id
                    """, tx).P("$t", type).P("$p", "").P("$pr", priority).P("$b", batchId).P("$now", clock.NowMs);
                for (var i = first; i < end; i++)
                {
                    cmd.Parameters["$p"].Value = payloads[i];
                    chunk.Add((long)cmd.ExecuteScalar()!);
                }

                return chunk;
            });
            ids.AddRange(part);
        }

        return ids;
    }

    public Task SetStateAsync(long id, JobState state, string? outcome = null, string? error = null) => db.Writer.RunAsync((c, tx) =>
        c.Cmd("""
            UPDATE jobs SET state=$s, outcome=coalesce($o,outcome), last_error=$e, updated_at=$now,
                   attempts = attempts + CASE WHEN $s='running' THEN 1 ELSE 0 END
            WHERE id=$id
            """, tx).P("$s", S(state)).P("$o", outcome).P("$e", error).P("$now", clock.NowMs).P("$id", id).ExecuteNonQuery());

    public Task<IReadOnlyList<JobRecord>> LoadUnfinishedAsync()
    {
        var list = new List<JobRecord>();
        using var c = db.OpenReader();
        using var r = c.Cmd("SELECT id,type,payload,state,outcome,priority,attempts,last_error,batch_id FROM jobs WHERE state IN ('queued','running') ORDER BY id").ExecuteReader();
        while (r.Read())
        {
            list.Add(new JobRecord(r.GetInt64(0), r.GetString(1), r.GetString(2), Enum.Parse<JobState>(r.GetString(3), ignoreCase: true),
                r.GetStringOrNull(4), r.GetInt32(5), r.GetInt32(6), r.GetStringOrNull(7), r.GetInt64OrNull(8)));
        }

        return Task.FromResult<IReadOnlyList<JobRecord>>(list);
    }

    public Task DeleteBatchAsync(long batchId) => db.Writer.RunAsync((c, tx) =>
        c.Cmd("DELETE FROM jobs WHERE batch_id=$b AND state='done'", tx).P("$b", batchId).ExecuteNonQuery());
}
```

`Enum.Parse<T>` is AOT-safe (generic, no reflection over unknown types).

- [ ] **Step 4: Run** → PASS. **Step 5: Commit.**

---

### Task 7: Type sniffing, staging copy with hashing, Mark of the Web

**Files:**
- Create: `src/TagSystem.Core/Import/FileType.cs`, `IImportIo.cs`, `src/TagSystem.Media/Files/FileTypeSniffer.cs`, `StagingCopier.cs`, `MarkOfTheWeb.cs`
- Test: `tests/TagSystem.Media.Tests/FileTypeSnifferTests.cs`, `StagingCopierTests.cs`

**Interfaces:**
- Produces (Core):
  - `enum MediaKind { Image, Video, Vector, Other }` (`Vector` = SVG: stored and named in M1a, rendered in M1b, spec §7.6); `sealed record FileType(string Mime, string Ext, MediaKind Kind)`.
  - `sealed record StagedCopy(string TempPath, Hash256 Sha256, Md5Hash Md5, long Size, byte[] Head)` (`Head` = first 4096 bytes, enough to find `<svg` after an XML prolog, comments and a doctype).
  - `interface IFileTypeSniffer { FileType? Sniff(ReadOnlySpan<byte> head); }`
  - `interface IStagingCopier { Task<StagedCopy> CopyAndHashAsync(string sourcePath, string tempPath, CancellationToken ct); }` — throws `SourceChangedException` when the source changed twice in a row.
  - `interface IMarkOfTheWeb { int? ReadZone(string path); }`
- Produces (Media): `FileTypeSniffer : IFileTypeSniffer`, `StagingCopier(IFileStore files) : IStagingCopier`, `MarkOfTheWeb : IMarkOfTheWeb` (Windows reads the `:Zone.Identifier` stream and parses `ZoneId=`; other OSes return null).

**Acceptance Criteria:**
- Sniffs JPEG, PNG (and APNG as `image/apng` when an `acTL` chunk precedes `IDAT` in the first 64 KB is out of scope: PNG is enough, animation is detected by the probe), GIF, WebP, AVIF, HEIC, JXL (codestream and container), TIFF, BMP, MP4/MOV (`ftyp` brands), WebM/MKV (EBML), AVI; SVG (`image/svg+xml`, `svg`, `MediaKind.Vector`) when, after an optional UTF-8 BOM, whitespace, `<?xml …?>`, comments and `<!DOCTYPE svg…>`, the first element starts with `<svg` (whitespace, `>` or `/` next); HTML or other XML → null; unknown bytes → null.
- Copy computes SHA-256 and MD5 identical to `SHA256.HashData`/`MD5.HashData` of the source, flushes, and leaves the temp file in place.
- If the source's size or last-write time changes during the copy, the copy is retried once; a second change throws `SourceChangedException` and deletes the temp file.

- [ ] **Step 1: Write the failing tests**

```csharp
// tests/TagSystem.Media.Tests/FileTypeSnifferTests.cs
using TagSystem.Core.Import;
using TagSystem.Media.Files;

namespace TagSystem.Media.Tests;

public class FileTypeSnifferTests
{
    private static byte[] B(params int[] bytes) => bytes.Select(b => (byte)b).Concat(new byte[64]).Take(64).ToArray();
    private static byte[] A(string ascii, int offset = 0) => new byte[offset].Concat(System.Text.Encoding.ASCII.GetBytes(ascii)).Concat(new byte[64]).Take(64).ToArray();

    [Theory]
    [MemberData(nameof(Cases))]
    public void Sniffs(byte[] head, string? ext, MediaKind? kind)
    {
        var t = new FileTypeSniffer().Sniff(head);
        Assert.Equal(ext, t?.Ext);
        if (kind is not null) Assert.Equal(kind, t!.Kind);
    }

    public static TheoryData<byte[], string?, MediaKind?> Cases() => new()
    {
        { B(0xFF, 0xD8, 0xFF, 0xE0), "jpg", MediaKind.Image },
        { B(0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A), "png", MediaKind.Image },
        { A("GIF89a"), "gif", MediaKind.Image },
        { A("RIFF\0\0\0\0WEBPVP8 "), "webp", MediaKind.Image },
        { A("RIFF\0\0\0\0AVI "), "avi", MediaKind.Video },
        { A("ftypavif", 4), "avif", MediaKind.Image },
        { A("ftypheic", 4), "heic", MediaKind.Image },
        { A("ftypisom", 4), "mp4", MediaKind.Video },
        { A("ftypqt  ", 4), "mov", MediaKind.Video },
        { B(0x1A, 0x45, 0xDF, 0xA3), "mkv", MediaKind.Video },
        { B(0xFF, 0x0A), "jxl", MediaKind.Image },
        { B(0x49, 0x49, 0x2A, 0x00), "tiff", MediaKind.Image },
        { A("BM"), "bmp", MediaKind.Image },
        { A("hello world"), null, null },
        { U("<svg xmlns=\"http://www.w3.org/2000/svg\"/>"), "svg", MediaKind.Vector },
        { U("\uFEFF<?xml version=\"1.0\"?>\n<!-- made by hand -->\n<!DOCTYPE svg PUBLIC \"-//W3C//DTD SVG 1.1//EN\" \"x\">\n<svg width=\"1\">"), "svg", MediaKind.Vector },
        { U("<?xml version=\"1.0\"?><html><svg/></html>"), null, null },
        { U("<svgfoo/>"), null, null },
    };

    private static byte[] U(string text) => System.Text.Encoding.UTF8.GetBytes(text);
}
```

WebM vs MKV share EBML; both are stored as `mkv` unless the DocType `webm` appears in the head, then `webm`. Add `{ B(0x1A,0x45,0xDF,0xA3, ... "webm" ...), "webm", Video }` by building the head with `A("\u001aEß£....webm")` if convenient.

```csharp
// tests/TagSystem.Media.Tests/StagingCopierTests.cs
using System.Security.Cryptography;
using TagSystem.Media.Files;

namespace TagSystem.Media.Tests;

public sealed class StagingCopierTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("ts-copy-").FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    [Fact]
    public async Task Copies_and_hashes_in_one_pass()
    {
        var src = Path.Combine(_dir, "src.bin");
        var data = RandomNumberGenerator.GetBytes(300_000);
        await File.WriteAllBytesAsync(src, data);
        var temp = Path.Combine(_dir, ".staging", "x.part");
        var r = await new StagingCopier(new FileStore()).CopyAndHashAsync(src, temp, default);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(data)), r.Sha256.ToHex());
        Assert.Equal(Convert.ToHexStringLower(MD5.HashData(data)), r.Md5.ToHex());
        Assert.Equal(data.Length, r.Size);
        Assert.Equal(data, await File.ReadAllBytesAsync(temp));
        Assert.Equal(data.Take(4096), r.Head);
    }

    [Fact]
    public async Task Source_changing_twice_fails_and_cleans_up()
    {
        var src = Path.Combine(_dir, "src.bin");
        await File.WriteAllBytesAsync(src, new byte[200_000]);
        var temp = Path.Combine(_dir, ".staging", "y.part");
        var copier = new StagingCopier(new FileStore()) { AfterChunkForTests = () => File.AppendAllText(src, "x") };
        await Assert.ThrowsAsync<TagSystem.Core.Import.SourceChangedException>(() => copier.CopyAndHashAsync(src, temp, default));
        Assert.False(File.Exists(temp));
    }
}
```

- [ ] **Step 2: Run** → FAIL.

- [ ] **Step 3: Implement.**

```csharp
// src/TagSystem.Core/Import/FileType.cs
using TagSystem.Core.Hashing;

namespace TagSystem.Core.Import;

public enum MediaKind { Image, Video, Vector, Other }

public sealed record FileType(string Mime, string Ext, MediaKind Kind);

public sealed record StagedCopy(string TempPath, Hash256 Sha256, Md5Hash Md5, long Size, byte[] Head);

public sealed class SourceChangedException(string path) : IOException($"The file changed while it was being imported: {path}");
```

```csharp
// src/TagSystem.Core/Import/IImportIo.cs
namespace TagSystem.Core.Import;

public interface IFileTypeSniffer { FileType? Sniff(ReadOnlySpan<byte> head); }

public interface IStagingCopier { Task<StagedCopy> CopyAndHashAsync(string sourcePath, string tempPath, CancellationToken ct); }

public interface IMarkOfTheWeb { int? ReadZone(string path); }
```

```csharp
// src/TagSystem.Media/Files/FileTypeSniffer.cs
using TagSystem.Core.Import;

namespace TagSystem.Media.Files;

/// <summary>Magic-byte sniffing (spec §5 step 3). Extensions never decide the type.</summary>
public sealed class FileTypeSniffer : IFileTypeSniffer
{
    public FileType? Sniff(ReadOnlySpan<byte> h)
    {
        static bool At(ReadOnlySpan<byte> s, int off, ReadOnlySpan<byte> sig) => s.Length >= off + sig.Length && s.Slice(off, sig.Length).SequenceEqual(sig);

        if (At(h, 0, [0xFF, 0xD8, 0xFF])) return new("image/jpeg", "jpg", MediaKind.Image);
        if (At(h, 0, [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A])) return new("image/png", "png", MediaKind.Image);
        if (At(h, 0, "GIF87a"u8) || At(h, 0, "GIF89a"u8)) return new("image/gif", "gif", MediaKind.Image);
        if (At(h, 0, "RIFF"u8) && At(h, 8, "WEBP"u8)) return new("image/webp", "webp", MediaKind.Image);
        if (At(h, 0, "RIFF"u8) && At(h, 8, "AVI "u8)) return new("video/x-msvideo", "avi", MediaKind.Video);
        if (At(h, 0, [0xFF, 0x0A]) || At(h, 0, [0, 0, 0, 0x0C, 0x4A, 0x58, 0x4C, 0x20])) return new("image/jxl", "jxl", MediaKind.Image);
        if (At(h, 0, [0x49, 0x49, 0x2A, 0x00]) || At(h, 0, [0x4D, 0x4D, 0x00, 0x2A])) return new("image/tiff", "tiff", MediaKind.Image);
        if (At(h, 0, "BM"u8)) return new("image/bmp", "bmp", MediaKind.Image);
        if (At(h, 0, [0x1A, 0x45, 0xDF, 0xA3]))
            return h.IndexOf("webm"u8) >= 0 ? new("video/webm", "webm", MediaKind.Video) : new("video/x-matroska", "mkv", MediaKind.Video);
        if (At(h, 4, "ftyp"u8) && h.Length >= 12)
        {
            var brand = System.Text.Encoding.ASCII.GetString(h.Slice(8, 4));
            return brand switch
            {
                "avif" or "avis" => new("image/avif", "avif", MediaKind.Image),
                "heic" or "heix" or "mif1" or "msf1" or "heim" or "heis" => new("image/heic", "heic", MediaKind.Image),
                "qt  " => new("video/quicktime", "mov", MediaKind.Video),
                _ => new("video/mp4", "mp4", MediaKind.Video),
            };
        }

        return LooksLikeSvg(h) ? new("image/svg+xml", "svg", MediaKind.Vector) : null;
    }

    /// <summary>True when the first element is <c>&lt;svg</c> (spec §7.6). Skips BOM, whitespace, PI, comments, doctype.</summary>
    internal static bool LooksLikeSvg(ReadOnlySpan<byte> h)
    {
        if (h.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF])) h = h[3..];
        while (true)
        {
            h = h.TrimStart(" \t\r\n"u8);
            if (h.StartsWith("<?"u8)) { var end = h.IndexOf("?>"u8); if (end < 0) return false; h = h[(end + 2)..]; continue; }
            if (h.StartsWith("<!--"u8)) { var end = h.IndexOf("-->"u8); if (end < 0) return false; h = h[(end + 3)..]; continue; }
            if (h.StartsWith("<!DOCTYPE"u8)) { var end = h.IndexOf((byte)'>'); if (end < 0) return false; h = h[(end + 1)..]; continue; }
            break;
        }

        return h.Length > 4 && h.StartsWith("<svg"u8) && h[4] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n' or (byte)'>' or (byte)'/';
    }
}
```

```csharp
// src/TagSystem.Media/Files/StagingCopier.cs
using System.Security.Cryptography;
using TagSystem.Core.Files;
using TagSystem.Core.Hashing;
using TagSystem.Core.Import;

namespace TagSystem.Media.Files;

/// <summary>Copies a source into staging while computing SHA-256 and MD5 in the same read (spec §5 step 1).</summary>
public sealed class StagingCopier(IFileStore files) : IStagingCopier
{
    internal Action? AfterChunkForTests { get; init; }

    public async Task<StagedCopy> CopyAndHashAsync(string sourcePath, string tempPath, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            var before = files.Stat(sourcePath) ?? throw new FileNotFoundException(sourcePath);
            var result = await CopyOnceAsync(sourcePath, tempPath, ct);
            var after = files.Stat(sourcePath);
            if (after is { } a && a.Size == before.Size && a.LastWriteMs == before.LastWriteMs && result.Size == before.Size)
                return result;
            files.Delete(tempPath);
            if (attempt == 1) throw new SourceChangedException(sourcePath);
        }
    }

    private async Task<StagedCopy> CopyOnceAsync(string sourcePath, string tempPath, CancellationToken ct)
    {
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var md5 = IncrementalHash.CreateHash(HashAlgorithmName.MD5);
        var buffer = new byte[1 << 20];
        var head = new byte[4096];
        var headLen = 0;
        long size = 0;
        await using (var src = files.OpenRead(sourcePath))
        await using (var dst = files.CreateNew(tempPath))
        {
            int n;
            while ((n = await src.ReadAsync(buffer, ct)) > 0)
            {
                if (headLen < head.Length)
                {
                    var take = Math.Min(head.Length - headLen, n);
                    buffer.AsSpan(0, take).CopyTo(head.AsSpan(headLen));
                    headLen += take;
                }

                sha.AppendData(buffer, 0, n);
                md5.AppendData(buffer, 0, n);
                await dst.WriteAsync(buffer.AsMemory(0, n), ct);
                size += n;
                AfterChunkForTests?.Invoke();
            }

            files.Flush(dst);
        }

        return new StagedCopy(tempPath, Hash256.FromBytes(sha.GetHashAndReset()), Md5Hash.FromBytes(md5.GetHashAndReset()), size, head[..headLen]);
    }
}
```

The test helper property is `internal`; add `<InternalsVisibleTo Include="TagSystem.Media.Tests" />` to the Media csproj (and likewise `TagSystem.Data.Tests` for Data internals used later).

```csharp
// src/TagSystem.Media/Files/MarkOfTheWeb.cs
using TagSystem.Core.Import;

namespace TagSystem.Media.Files;

/// <summary>Reads the Zone.Identifier stream Windows attaches to downloaded files (ST-M1-10).</summary>
public sealed class MarkOfTheWeb : IMarkOfTheWeb
{
    public int? ReadZone(string path)
    {
        if (!OperatingSystem.IsWindows()) return null;
        try
        {
            foreach (var line in File.ReadLines(path + ":Zone.Identifier"))
            {
                if (line.StartsWith("ZoneId=", StringComparison.OrdinalIgnoreCase) && int.TryParse(line.AsSpan(7), out var z)) return z;
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }

        return null;
    }
}
```

A Windows-only test (`[Fact(Skip = …)]` is not allowed to hide work; use `Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows only")` from xunit v3) writes `ZoneId=3` to `file:Zone.Identifier` and asserts `ReadZone` returns 3.

- [ ] **Step 4: Run** → PASS. **Step 5: Commit.**

---

### Task 8: Pixel-hash builder and sRGB profile detection (pure, spec §6.1, ST-M1-7)

**Files:**
- Create: `src/TagSystem.Media/Imaging/PixelHasher.cs`, `SrgbProfile.cs`
- Test: `tests/TagSystem.Media.Tests/PixelHasherTests.cs`, `SrgbProfileTests.cs`

**Interfaces:**
- Produces:
  - `sealed class PixelHasher : IDisposable` — `PixelHasher(int width, int height, int frames, IReadOnlyList<int> delaysMs, int bitDepth, int colourBands, bool hasAlpha)`; `void AppendRows(ReadOnlySpan<byte> rows)` (interleaved samples, `colourBands + (hasAlpha ? 1 : 0)` per pixel, little-endian 16-bit when `bitDepth == 16`); `Hash256 Finish(ReadOnlySpan<byte> iccProfileOrEmpty)`. Internally it keeps **two** SHA-256 streams, with and without the alpha band, and tracks whether every alpha sample was fully opaque (255 or 65535); `Finish` picks the no-alpha stream when alpha was all opaque (ST-M1-5: no second decode pass).
  - Header written by both streams: ASCII `TSPH1`, then int32 LE width, height, frames, each frame delay, bit depth, and the band count of **that** stream.
  - `static class SrgbProfile { bool IsStandardSrgb(ReadOnlySpan<byte> icc); }` — parses `rXYZ`, `gXYZ`, `bXYZ`, `wtpt`, `rTRC`/`gTRC`/`bTRC`; primaries within ±0.0025 of sRGB D50-adapted values (r 0.4361 0.2225 0.0139; g 0.3851 0.7169 0.0971; b 0.1431 0.0606 0.7141); white point D50 (0.9642 1.0 0.8249) or D65 (0.9505 1.0 1.0890) within ±0.0025; each TRC (`curv` with ≥ 2 entries, or `para`) within 0.004 of the sRGB curve at 17 sample points.
  - ICC digest rule: `Finish` hashes 32 zero bytes when the profile is empty **or** `IsStandardSrgb`, otherwise `SHA256(profile)`.

**Acceptance Criteria:**
- Same pixels as RGB and as RGBA with opaque alpha → same hash; RGBA with one transparent pixel → different.
- Changing a frame delay, the bit depth, or one pixel changes the hash.
- A generated sRGB profile (libvips' built-in `srgb`) and "no profile" give the same digest; Display P3 primaries give a different one.

- [ ] **Step 1: Write the failing tests**

```csharp
// tests/TagSystem.Media.Tests/PixelHasherTests.cs
using TagSystem.Media.Imaging;

namespace TagSystem.Media.Tests;

public class PixelHasherTests
{
    private static byte[] Rgb() => [10, 20, 30, 40, 50, 60];          // 2x1 RGB
    private static byte[] Rgba(byte a2) => [10, 20, 30, 255, 40, 50, 60, a2];

    private static string H(byte[] rows, bool alpha, int depth = 8, int[]? delays = null)
    {
        using var h = new PixelHasher(2, 1, 1, delays ?? [], depth, 3, alpha);
        h.AppendRows(rows);
        return h.Finish([]).ToHex();
    }

    [Fact] public void Opaque_alpha_matches_rgb() => Assert.Equal(H(Rgb(), false), H(Rgba(255), true));
    [Fact] public void Transparent_pixel_differs() => Assert.NotEqual(H(Rgb(), false), H(Rgba(254), true));
    [Fact] public void Delay_changes_hash() => Assert.NotEqual(H(Rgb(), false, delays: [100]), H(Rgb(), false, delays: [50]));
    [Fact] public void Pixel_changes_hash() => Assert.NotEqual(H(Rgb(), false), H([10, 20, 31, 40, 50, 60], false));

    [Fact]
    public void Standard_srgb_profile_hashes_like_no_profile()
    {
        var srgb = TestImages.SrgbProfileBytes();
        using var a = new PixelHasher(2, 1, 1, [], 8, 3, false);
        a.AppendRows(Rgb());
        using var b = new PixelHasher(2, 1, 1, [], 8, 3, false);
        b.AppendRows(Rgb());
        Assert.Equal(a.Finish([]), b.Finish(srgb));
    }
}
```

```csharp
// tests/TagSystem.Media.Tests/SrgbProfileTests.cs
using TagSystem.Media.Imaging;

namespace TagSystem.Media.Tests;

public class SrgbProfileTests
{
    [Fact] public void Libvips_srgb_is_standard() => Assert.True(SrgbProfile.IsStandardSrgb(TestImages.SrgbProfileBytes()));
    [Fact] public void Display_p3_is_not() => Assert.False(SrgbProfile.IsStandardSrgb(TestImages.DisplayP3ProfileBytes()));
    [Fact] public void Garbage_is_not() => Assert.False(SrgbProfile.IsStandardSrgb(new byte[200]));
}
```

`TestImages` (new file `tests/TagSystem.Media.Tests/TestImages.cs`) provides:

```csharp
using NetVips;
using TagSystem.Media.Imaging;

namespace TagSystem.Media.Tests;

/// <summary>Test media generated with libvips (no binary fixtures except tests/fixtures).</summary>
public static class TestImages
{
    static TestImages() => VipsSetup.EnsureInitialized();

    /// <summary>libvips' built-in sRGB profile, embedded by icc_transform with embedded: true.</summary>
    public static byte[] SrgbProfileBytes()
    {
        using var img = Image.Black(2, 2, bands: 3).Copy(interpretation: Enums.Interpretation.Srgb).Cast(Enums.BandFormat.Uchar);
        using var tagged = img.IccTransform("srgb", inputProfile: "srgb");   // attaches the output profile
        return (byte[])tagged.Get("icc-profile-data");
    }

    /// <summary>The sRGB profile with its primaries replaced by Display P3 (D50-adapted) values.</summary>
    public static byte[] DisplayP3ProfileBytes()
    {
        var p = SrgbProfileBytes();
        WriteXyz(p, "rXYZ", 0.5151, 0.2412, -0.0011);
        WriteXyz(p, "gXYZ", 0.2920, 0.6922, 0.0419);
        WriteXyz(p, "bXYZ", 0.1571, 0.0666, 0.7841);
        return p;
    }

    private static void WriteXyz(byte[] icc, string tag, double x, double y, double z)
    {
        var count = System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(icc.AsSpan(128));
        for (var i = 0; i < count; i++)
        {
            var e = 132 + i * 12;
            if (System.Text.Encoding.ASCII.GetString(icc, e, 4) != tag) continue;
            var off = System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(icc.AsSpan(e + 4));
            void W(int at, double v) => System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(icc.AsSpan(at), (int)Math.Round(v * 65536));
            W(off + 8, x); W(off + 12, y); W(off + 16, z);
        }
    }

    public static string Save(Image img, string dir, string name)
    {
        var path = Path.Combine(dir, name);
        img.WriteToFile(path);
        return path;
    }
}
```

- [ ] **Step 2: Run** → FAIL.

- [ ] **Step 3: Implement.**

```csharp
// src/TagSystem.Media/Imaging/SrgbProfile.cs
using System.Buffers.Binary;

namespace TagSystem.Media.Imaging;

/// <summary>Recognizes a standard sRGB ICC profile by its colorimetry, not its bytes (ST-M1-7).</summary>
public static class SrgbProfile
{
    private const double XyzTol = 0.0025, CurveTol = 0.004;

    public static bool IsStandardSrgb(ReadOnlySpan<byte> icc)
    {
        try
        {
            if (icc.Length < 132 || !icc.Slice(36, 4).SequenceEqual("acsp"u8)) return false;
            if (!Xyz(icc, "rXYZ", 0.4361, 0.2225, 0.0139) || !Xyz(icc, "gXYZ", 0.3851, 0.7169, 0.0971) || !Xyz(icc, "bXYZ", 0.1431, 0.0606, 0.7141))
                return false;
            if (!Xyz(icc, "wtpt", 0.9642, 1.0, 0.8249) && !Xyz(icc, "wtpt", 0.9505, 1.0, 1.0890)) return false;
            return Trc(icc, "rTRC") && Trc(icc, "gTRC") && Trc(icc, "bTRC");
        }
        catch (ArgumentOutOfRangeException)
        {
            return false;
        }
    }

    private static ReadOnlySpan<byte> Tag(ReadOnlySpan<byte> icc, string sig)
    {
        var count = BinaryPrimitives.ReadInt32BigEndian(icc[128..]);
        for (var i = 0; i < count; i++)
        {
            var e = icc.Slice(132 + i * 12, 12);
            if (e[0] == sig[0] && e[1] == sig[1] && e[2] == sig[2] && e[3] == sig[3])
            {
                var off = BinaryPrimitives.ReadInt32BigEndian(e[4..]);
                var len = BinaryPrimitives.ReadInt32BigEndian(e[8..]);
                return icc.Slice(off, len);
            }
        }

        return [];
    }

    private static double S15(ReadOnlySpan<byte> b) => BinaryPrimitives.ReadInt32BigEndian(b) / 65536.0;

    private static bool Xyz(ReadOnlySpan<byte> icc, string sig, double x, double y, double z)
    {
        var t = Tag(icc, sig);
        return t.Length >= 20 && t[..4].SequenceEqual("XYZ "u8)
            && Math.Abs(S15(t[8..]) - x) <= XyzTol && Math.Abs(S15(t[12..]) - y) <= XyzTol && Math.Abs(S15(t[16..]) - z) <= XyzTol;
    }

    private static double SrgbEotf(double v) => v <= 0.04045 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);

    private static bool Trc(ReadOnlySpan<byte> icc, string sig)
    {
        var t = Tag(icc, sig);
        if (t.Length < 12) return false;
        Func<double, double>? curve = null;
        if (t[..4].SequenceEqual("curv"u8))
        {
            var n = BinaryPrimitives.ReadInt32BigEndian(t[8..]);
            if (n < 2 || t.Length < 12 + n * 2) return false;
            var table = new double[n];
            for (var i = 0; i < n; i++) table[i] = BinaryPrimitives.ReadUInt16BigEndian(t[(12 + i * 2)..]) / 65535.0;
            curve = v =>
            {
                var pos = v * (n - 1);
                var i0 = (int)Math.Floor(pos);
                var i1 = Math.Min(i0 + 1, n - 1);
                return table[i0] + (table[i1] - table[i0]) * (pos - i0);
            };
        }
        else if (t[..4].SequenceEqual("para"u8))
        {
            var type = BinaryPrimitives.ReadUInt16BigEndian(t[8..]);
            var p = new double[7];
            var count = type switch { 0 => 1, 1 => 3, 2 => 4, 3 => 5, 4 => 7, _ => 0 };
            if (count == 0 || t.Length < 12 + count * 4) return false;
            for (var i = 0; i < count; i++) p[i] = S15(t[(12 + i * 4)..]);
            double g = p[0], a = p[1], b = p[2], c = p[3], d = p[4], e = p[5], f = p[6];
            curve = type switch
            {
                0 => v => Math.Pow(v, g),
                3 => v => v >= d ? Math.Pow(a * v + b, g) : c * v,
                4 => v => v >= d ? Math.Pow(a * v + b, g) + e : c * v + f,
                _ => null,
            };
        }

        if (curve is null) return false;
        for (var i = 0; i <= 16; i++)
        {
            var v = i / 16.0;
            if (Math.Abs(curve(v) - SrgbEotf(v)) > CurveTol) return false;
        }

        return true;
    }
}
```

```csharp
// src/TagSystem.Media/Imaging/PixelHasher.cs
using System.Buffers.Binary;
using System.Security.Cryptography;
using TagSystem.Core.Hashing;

namespace TagSystem.Media.Imaging;

/// <summary>Streaming "as displayed" pixel hash (spec §6.1, ST-M1-5, ST-M1-7).</summary>
public sealed class PixelHasher : IDisposable
{
    private readonly IncrementalHash _all = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    private readonly IncrementalHash _noAlpha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    private readonly int _bytesPerSample, _colourBands;
    private readonly bool _hasAlpha;
    private readonly byte[] _scratch = new byte[1 << 16];
    private bool _alphaOpaque = true;

    public PixelHasher(int width, int height, int frames, IReadOnlyList<int> delaysMs, int bitDepth, int colourBands, bool hasAlpha)
    {
        _bytesPerSample = bitDepth == 16 ? 2 : 1;
        _colourBands = colourBands;
        _hasAlpha = hasAlpha;
        Header(_all, width, height, frames, delaysMs, bitDepth, colourBands + (hasAlpha ? 1 : 0));
        Header(_noAlpha, width, height, frames, delaysMs, bitDepth, colourBands);
    }

    private static void Header(IncrementalHash h, int w, int ht, int frames, IReadOnlyList<int> delays, int depth, int bands)
    {
        h.AppendData("TSPH1"u8);
        Span<byte> b = stackalloc byte[4];
        void I(int v) { BinaryPrimitives.WriteInt32LittleEndian(b, v); h.AppendData(b); }
        I(w); I(ht); I(frames);
        foreach (var d in delays) I(d);
        I(depth); I(bands);
    }

    public void AppendRows(ReadOnlySpan<byte> rows)
    {
        _all.AppendData(rows);
        if (!_hasAlpha)
        {
            _noAlpha.AppendData(rows);
            return;
        }

        var pixel = (_colourBands + 1) * _bytesPerSample;
        var colour = _colourBands * _bytesPerSample;
        var o = 0;
        for (var i = 0; i + pixel <= rows.Length; i += pixel)
        {
            var alpha = rows.Slice(i + colour, _bytesPerSample);
            if (_alphaOpaque && (_bytesPerSample == 1 ? alpha[0] != 255 : BinaryPrimitives.ReadUInt16LittleEndian(alpha) != 65535))
                _alphaOpaque = false;
            rows.Slice(i, colour).CopyTo(_scratch.AsSpan(o));
            o += colour;
            if (o + colour > _scratch.Length)
            {
                _noAlpha.AppendData(_scratch, 0, o);
                o = 0;
            }
        }

        if (o > 0) _noAlpha.AppendData(_scratch, 0, o);
    }

    public Hash256 Finish(ReadOnlySpan<byte> iccProfile)
    {
        var chosen = _hasAlpha && !_alphaOpaque ? _all : _noAlpha;
        Span<byte> digest = stackalloc byte[32];
        if (!iccProfile.IsEmpty && !SrgbProfile.IsStandardSrgb(iccProfile)) SHA256.HashData(iccProfile, digest);
        else digest.Clear();
        chosen.AppendData(digest);
        return Hash256.FromBytes(chosen.GetHashAndReset());
    }

    public void Dispose()
    {
        _all.Dispose();
        _noAlpha.Dispose();
    }
}
```

- [ ] **Step 4: Run** → PASS. If the libvips-embedded sRGB profile fails `IsStandardSrgb`, print its `wtpt`/XYZ values in the test output and adjust the constants only if they are a recognized sRGB variant (document the variant in a comment). **Step 5: Commit.**

---

### Task 9: Image probe and streaming pixel-hash reader (NetVips, ST-M1-5)

**Files:**
- Create: `src/TagSystem.Media/Imaging/ImageProbe.cs`, `PixelHashReader.cs`, `DecodeMemoryGate.cs`
- Test: `tests/TagSystem.Media.Tests/PixelHashReaderTests.cs`

**Interfaces:**
- Consumes: `PixelHasher`, `VipsSetup`.
- Produces:
  - `sealed record ImageHeader(int Width, int Height, int Frames, int[] DelaysMs, int Orientation, string Loader, int BitDepth, bool IsAnimated)`; `static class ImageProbe { ImageHeader Read(string path); }` — header only (`access: Sequential`, no pixel reads), `Frames` from `n-pages` (1 when absent), `DelaysMs` from `delay` (empty for stills), `Orientation` from `orientation` (1 when absent), `Loader` from `vips-loader`, `BitDepth` 16 for `Ushort` formats else 8.
  - `sealed class DecodeMemoryGate(long budgetBytes = 1L << 30)` with `Task<IDisposable> EnterAsync(long bytes, CancellationToken ct)` (weighted; a request larger than the budget waits for the gate to be empty, then runs alone).
  - `static class PixelHashReader { Hash256? Compute(string path, ImageHeader header, long pixelLimitPerFrame, long animationWorkCap); }` — returns null when `width*height > pixelLimitPerFrame` or `width*height*frames > animationWorkCap`. Orientation 1: sequential load (`n = -1` for animations), normalized (`Colourspace(Srgb)` / `Rgb16` when there are fewer than 3 colour bands; CMYK stays CMYK), read top-to-bottom in strips of 64 rows with `Region.Fetch`, fed to `PixelHasher`. Orientation 2–8: `Autorot()` first (random access, whole frame in memory; callers take the `DecodeMemoryGate` for `w*h*bands*bytes`). Finishes with the ICC profile (`icc-profile-data`) when present.
  - `static string DecoderId(string loader)` = `libvips/<VipsSetup.LibvipsVersion>/<loader>`; `static bool IsLossyLoader(string loader)` true for `jpegload*`, `heifload*`, `jxlload*`, and `webpload*` when the file is lossy (`webp` lossless detection: treat all WebP as lossy-safe-to-recompute; the cost is a recompute on decoder change).

**Acceptance Criteria:**
- PNG saved as RGB and the same pixels saved as RGBA (alpha 255) → equal hashes; as greyscale vs the same grey values expanded to RGB → equal.
- A JPEG with EXIF orientation 6 and the same pixels physically rotated with orientation 1 → equal hashes (decoded from the same JPEG bytes by using a lossless PNG of the rotated decode as the second file is **not** equal by design; test orientation with PNG + `orientation` metadata instead).
- An animated GIF with two frames: changing one frame's delay changes the hash.
- Over the per-frame limit → null; over the animation work cap → null.
- A 64-frame 512×512 animation hashes with peak managed allocation under 64 MB (`GC.GetTotalAllocatedBytes` delta is not peak; assert `GC.GetGCMemoryInfo().HeapSizeBytes` stays below 256 MB during the run as a coarse guard, and rely on libvips' sequential mode for native memory).

- [ ] **Step 1: Write the failing tests**

```csharp
// tests/TagSystem.Media.Tests/PixelHashReaderTests.cs
using NetVips;
using TagSystem.Media.Imaging;

namespace TagSystem.Media.Tests;

public sealed class PixelHashReaderTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("ts-px-").FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    private static Image Gradient(int w, int h) =>
        Image.Xyz(w, h).ExtractBand(0).Linear(255.0 / w, 0).Cast(Enums.BandFormat.Uchar);

    private string? Hash(string path, long limit = 268_000_000, long cap = 2_000_000_000)
    {
        var header = ImageProbe.Read(path);
        return PixelHashReader.Compute(path, header, limit, cap)?.ToHex();
    }

    [Fact]
    public void Rgb_and_opaque_rgba_match()
    {
        using var grey = Gradient(16, 8);
        using var rgb = grey.Bandjoin(grey, grey).Copy(interpretation: Enums.Interpretation.Srgb);
        using var rgba = rgb.Bandjoin(255);
        var a = TestImages.Save(rgb, _dir, "a.png");
        var b = TestImages.Save(rgba, _dir, "b.png");
        Assert.Equal(Hash(a), Hash(b));
    }

    [Fact]
    public void Grey_and_expanded_rgb_match()
    {
        using var grey = Gradient(16, 8).Copy(interpretation: Enums.Interpretation.BW);
        using var rgb = grey.Bandjoin(grey, grey).Copy(interpretation: Enums.Interpretation.Srgb);
        Assert.Equal(Hash(TestImages.Save(grey, _dir, "g.png")), Hash(TestImages.Save(rgb, _dir, "c.png")));
    }

    [Fact]
    public void Orientation_is_applied()
    {
        using var img = Gradient(16, 8);
        using var rgb = img.Bandjoin(img, img).Copy(interpretation: Enums.Interpretation.Srgb);
        using var tagged = rgb.Copy();
        tagged.Set("orientation", 6);                         // displays rotated 90° clockwise
        using var rotated = rgb.Rot(Enums.Angle.D90);
        var a = TestImages.Save(tagged, _dir, "o6.png");
        var b = TestImages.Save(rotated, _dir, "r.png");
        Assert.Equal(Hash(a), Hash(b));
    }

    [Fact]
    public void Limits_return_null()
    {
        using var img = Gradient(100, 100);
        var p = TestImages.Save(img, _dir, "l.png");
        Assert.Null(Hash(p, limit: 9_999));
        Assert.NotNull(Hash(p, limit: 10_000));
    }

    [Fact]
    public void Frame_delay_changes_animation_hash()
    {
        string Gif(string name, int delay2)
        {
            using var f = Gradient(8, 8);
            using var a = f.Bandjoin(f, f).Copy(interpretation: Enums.Interpretation.Srgb);
            using var b = a.Invert();
            using var two = Image.Arrayjoin([a, b], across: 1);   // frames stacked vertically
            using var anim = two.Copy();
            anim.Set("page-height", 8);
            anim.Set("delay", new[] { 100, delay2 });
            return TestImages.Save(anim, _dir, name);
        }

        Assert.NotEqual(Hash(Gif("a.gif", 100)), Hash(Gif("b.gif", 200)));
    }
}
```

PNG writes the `orientation` value as EXIF only when libvips is built with libexif; if `ImageProbe.Read(o6.png).Orientation` is 1, switch the orientation fixture to JPEG **for both files** at `Q=100` and compare against the hash of a JPEG decoded once and rotated in memory (the reader's job is to apply orientation, which this still proves).

- [ ] **Step 2: Run** → FAIL.

- [ ] **Step 3: Implement.**

```csharp
// src/TagSystem.Media/Imaging/ImageProbe.cs
using NetVips;

namespace TagSystem.Media.Imaging;

public sealed record ImageHeader(int Width, int Height, int Frames, int[] DelaysMs, int Orientation, string Loader, int BitDepth, bool IsAnimated);

public static class ImageProbe
{
    public static ImageHeader Read(string path)
    {
        VipsSetup.EnsureInitialized();
        using var img = Image.NewFromFile(path, access: Enums.Access.Sequential, failOn: Enums.FailOn.None);
        var frames = img.Contains("n-pages") ? (int)img.Get("n-pages") : 1;
        var delays = img.Contains("delay") ? (int[])img.Get("delay") : [];
        var orientation = img.Contains("orientation") ? (int)img.Get("orientation") : 1;
        var loader = img.Contains("vips-loader") ? (string)img.Get("vips-loader") : "unknown";
        var depth = img.Format is Enums.BandFormat.Ushort or Enums.BandFormat.Short ? 16 : 8;
        return new ImageHeader(img.Width, img.Height, Math.Max(1, frames), delays, orientation, loader, depth, frames > 1);
    }
}
```

```csharp
// src/TagSystem.Media/Imaging/DecodeMemoryGate.cs
namespace TagSystem.Media.Imaging;

/// <summary>Weighted gate bounding concurrent in-memory decodes (rotated images).</summary>
public sealed class DecodeMemoryGate(long budgetBytes = 1L << 30)
{
    private readonly object _lock = new();
    private long _used;
    private readonly Queue<(long Bytes, TaskCompletionSource<IDisposable> Tcs)> _waiters = new();

    public Task<IDisposable> EnterAsync(long bytes, CancellationToken ct)
    {
        lock (_lock)
        {
            if (_waiters.Count == 0 && Fits(bytes)) { _used += bytes; return Task.FromResult<IDisposable>(new Lease(this, bytes)); }
            var tcs = new TaskCompletionSource<IDisposable>(TaskCreationOptions.RunContinuationsAsynchronously);
            ct.Register(() => tcs.TrySetCanceled(ct));
            _waiters.Enqueue((bytes, tcs));
            return tcs.Task;
        }
    }

    private bool Fits(long bytes) => _used == 0 || _used + bytes <= budgetBytes;

    private void Release(long bytes)
    {
        lock (_lock)
        {
            _used -= bytes;
            while (_waiters.TryPeek(out var w) && (w.Tcs.Task.IsCanceled || Fits(w.Bytes)))
            {
                _waiters.Dequeue();
                if (w.Tcs.Task.IsCanceled) continue;
                _used += w.Bytes;
                w.Tcs.TrySetResult(new Lease(this, w.Bytes));
            }
        }
    }

    private sealed class Lease(DecodeMemoryGate gate, long bytes) : IDisposable
    {
        private int _done;
        public void Dispose() { if (Interlocked.Exchange(ref _done, 1) == 0) gate.Release(bytes); }
    }
}
```

```csharp
// src/TagSystem.Media/Imaging/PixelHashReader.cs
using NetVips;
using TagSystem.Core.Hashing;

namespace TagSystem.Media.Imaging;

/// <summary>Decodes an image (all frames) in strips and feeds the pixel hash (spec §6.1, ST-M1-5).</summary>
public static class PixelHashReader
{
    private const int StripRows = 64;

    public static string DecoderId(string loader) => $"libvips/{VipsSetup.LibvipsVersion}/{loader}";

    public static bool IsLossyLoader(string loader) =>
        loader.StartsWith("jpegload", StringComparison.Ordinal) || loader.StartsWith("heifload", StringComparison.Ordinal) ||
        loader.StartsWith("jxlload", StringComparison.Ordinal) || loader.StartsWith("webpload", StringComparison.Ordinal);

    public static Hash256? Compute(string path, ImageHeader header, long pixelLimitPerFrame, long animationWorkCap)
    {
        long framePixels = (long)header.Width * header.Height;
        if (framePixels > pixelLimitPerFrame || framePixels * header.Frames > animationWorkCap) return null;

        VipsSetup.EnsureInitialized();
        var options = header.IsAnimated ? new VOption { { "n", -1 } } : null;
        var access = header.Orientation == 1 ? Enums.Access.Sequential : Enums.Access.Random;
        using var loaded = Image.NewFromFile(path, access: access, failOn: Enums.FailOn.Error, kwargs: options);
        byte[] icc = loaded.Contains("icc-profile-data") ? (byte[])loaded.Get("icc-profile-data") : [];

        using var oriented = header.Orientation == 1 ? loaded.Copy() : loaded.Autorot();
        using var normalized = Normalize(oriented);
        var hasAlpha = normalized.HasAlpha();
        var colourBands = normalized.Bands - (hasAlpha ? 1 : 0);
        var depth = normalized.Format == Enums.BandFormat.Ushort ? 16 : 8;
        var frameHeight = header.IsAnimated ? normalized.Height / header.Frames : normalized.Height;

        using var hasher = new PixelHasher(normalized.Width, frameHeight, header.Frames, header.DelaysMs, depth, colourBands, hasAlpha);
        using var region = Region.New(normalized);
        for (var y = 0; y < normalized.Height; y += StripRows)
        {
            var rows = Math.Min(StripRows, normalized.Height - y);
            var strip = region.Fetch(0, y, normalized.Width, rows);
            hasher.AppendRows(strip);
        }

        return hasher.Finish(icc);
    }

    private static Image Normalize(Image img)
    {
        var colourBands = img.Bands - (img.HasAlpha() ? 1 : 0);
        Image cast = img.Format switch
        {
            Enums.BandFormat.Uchar or Enums.BandFormat.Ushort => img.Copy(),
            _ => img.Cast(Enums.BandFormat.Ushort),   // float/HDR/16-bit signed → ushort, deterministic
        };
        if (colourBands >= 3 || cast.Interpretation == Enums.Interpretation.Cmyk) return cast;
        using (cast)
        {
            return cast.Colourspace(cast.Format == Enums.BandFormat.Ushort ? Enums.Interpretation.Rgb16 : Enums.Interpretation.Srgb);
        }
    }
}
```

`Region.Fetch` returns samples in machine byte order; on Windows and Linux x64 that is little-endian, matching `PixelHasher`'s 16-bit rule. Add `if (!BitConverter.IsLittleEndian) throw new PlatformNotSupportedException()` at the top of `Compute`.

- [ ] **Step 4: Run** → PASS. **Step 5: Commit.**

---

### Task 10: pHash, low-detail measure and the Hamming index (spec §6.2, ST-M1-6)

**Files:**
- Create: `src/TagSystem.Media/Imaging/PHash.cs`, `PHashReader.cs`, `src/TagSystem.Core/Hashing/HammingIndex.cs`
- Test: `tests/TagSystem.Media.Tests/PHashTests.cs`, `tests/TagSystem.Core.Tests/HammingIndexTests.cs`

**Interfaces:**
- Produces:
  - `readonly record struct PHashResult(ulong Hash, double Detail)`; `static class PHash { PHashResult Compute(ReadOnlySpan<byte> grey32x32); }` — 2-D DCT-II of the 32×32 block; take the top-left 8×8; median of the 63 AC coefficients; bit `i` (row-major over 8×8, DC included) = coefficient > median; `Detail = sqrt(sum of AC²) / (32 * 255)`.
  - `static class PHashReader { PHashResult Compute(string path); }` — `Image.Thumbnail(path, 32, height: 32, size: Enums.Size.Force)` (shrink-on-load, auto-rotate, first frame), flatten alpha onto white, `Colourspace(B_w)`, `Cast(Uchar)`, `ExtractBand(0)`, `WriteToMemory()` → 1024 bytes → `PHash.Compute`.
  - `readonly record struct PHashRef(long? FileId, Hash256? Sha256)` — exactly one is set: a stored file, or a hash without a file (deleted, held for review, or not yet committed).
  - `sealed class HammingIndex(int capacity = 1024)` with `void Add(ulong hash, PHashRef r)`, `void Promote(Hash256 sha, long fileId)` (hash-only entry became a stored file), `void Demote(long fileId, Hash256 sha)` (purged file → deleted hash), `bool Remove(Hash256 sha)` (hash-only entries), `(PHashRef Ref, int Distance)? FindNearest(ulong hash, int maxDistance)`, `int Count`, `long ApproxBytes`. **16 bytes per entry** (plan stress-test): a `ulong[]` of pHashes and a `long[]` of keys, where a key > 0 is a file id and a key ≤ 0 is the negated slot of a SHA-256 in a small side list. Promote, Demote and Remove are idempotent (no-ops when the entry is absent). Thread-safe (reader/writer lock); scan uses `BitOperations.PopCount(a ^ b)`.

**Acceptance Criteria:**
- Resizing an image to half size and JPEG-recompressing it (Q 75) keeps the pHash within distance 8; an unrelated image is > 16 away (generated gradients vs noise).
- A flat image has `Detail` below 0.02; a gradient or noise image is above it; this pins the default `LowDetailFloor` (if the gradient lands below 0.02, lower the default and update `LibrarySettings` and spec §15 in the same commit).
- `HammingIndex.FindNearest` returns the closest entry within the limit and null otherwise; hash-only entries promote, demote and remove idempotently; 500k entries scan in < 5 ms and hold ≤ 9 MB (`ApproxBytes`, reported, `Category=Performance`).

- [ ] **Step 1: Write the failing tests**

```csharp
// tests/TagSystem.Media.Tests/PHashTests.cs
using System.Numerics;
using NetVips;
using TagSystem.Media.Imaging;

namespace TagSystem.Media.Tests;

public sealed class PHashTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("ts-ph-").FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    private static int D(ulong a, ulong b) => BitOperations.PopCount(a ^ b);

    private static Image Photoish(int w, int h, int seed)
    {
        using var noise = Image.Gaussnoise(w, h, sigma: 40, mean: 128, seed: seed);
        using var blurred = noise.Gaussblur(6);
        using var grad = Image.Xyz(w, h).ExtractBand(0).Linear(200.0 / w, 20);
        using var mix = blurred.Add(grad).Linear(0.5, 0);
        return mix.Cast(Enums.BandFormat.Uchar).Copy(interpretation: Enums.Interpretation.BW);
    }

    [Fact]
    public void Resized_recompressed_copy_stays_close_and_other_image_is_far()
    {
        using var a = Photoish(400, 300, 1);
        var pa = TestImages.Save(a, _dir, "a.png");
        using var half = a.Resize(0.5);
        var pb = Path.Combine(_dir, "b.jpg");
        half.Jpegsave(pb, q: 75);
        using var other = Photoish(400, 300, 99);
        var pc = TestImages.Save(other, _dir, "c.png");

        var ha = PHashReader.Compute(pa).Hash;
        Assert.InRange(D(ha, PHashReader.Compute(pb).Hash), 0, 8);
        Assert.True(D(ha, PHashReader.Compute(pc).Hash) > 16);
    }

    [Fact]
    public void Flat_images_are_low_detail()
    {
        using var flat = Image.Black(64, 64).Linear(1, 200).Cast(Enums.BandFormat.Uchar);
        using var photo = Photoish(64, 64, 3);
        Assert.True(PHashReader.Compute(TestImages.Save(flat, _dir, "f.png")).Detail < 0.02);
        Assert.True(PHashReader.Compute(TestImages.Save(photo, _dir, "p.png")).Detail >= 0.02);
    }
}
```

```csharp
// tests/TagSystem.Core.Tests/HammingIndexTests.cs
using System.Diagnostics;
using TagSystem.Core.Hashing;

namespace TagSystem.Core.Tests;

public class HammingIndexTests
{
    private static Hash256 Sha(int i) => new((ulong)i, 0, 0, 0);

    [Fact]
    public void Finds_nearest_within_limit()
    {
        var idx = new HammingIndex();
        idx.Add(0b1111UL, new PHashRef(1, null));
        idx.Add(0b0000UL, new PHashRef(null, Sha(2)));
        var hit = idx.FindNearest(0b0001UL, maxDistance: 2);
        Assert.Equal(Sha(2), hit!.Value.Ref.Sha256);
        Assert.Null(hit.Value.Ref.FileId);
        Assert.Equal(1, hit.Value.Distance);
        Assert.Null(idx.FindNearest(ulong.MaxValue, maxDistance: 3));
        Assert.True(idx.Remove(Sha(2)));
        Assert.Equal(1, idx.FindNearest(0b0001UL, 4)!.Value.Ref.FileId);
    }

    [Fact]
    public void Hash_only_entries_promote_demote_and_remove_idempotently()
    {
        var idx = new HammingIndex();
        idx.Add(0b0000UL, new PHashRef(null, Sha(7)));
        idx.Promote(Sha(7), 70);
        idx.Promote(Sha(7), 70);
        Assert.Equal(70, idx.FindNearest(0b0001UL, 2)!.Value.Ref.FileId);
        idx.Demote(70, Sha(7));
        idx.Demote(70, Sha(7));
        var r = idx.FindNearest(0b0001UL, 2)!.Value.Ref;
        Assert.Null(r.FileId);
        Assert.Equal(Sha(7), r.Sha256);
        Assert.True(idx.Remove(Sha(7)));
        Assert.False(idx.Remove(Sha(7)));
        Assert.Equal(0, idx.Count);
    }

    [Fact]
    [Trait("Category", "Performance")]
    public void Scans_500k_quickly()
    {
        var idx = new HammingIndex(500_000);
        var rng = new Random(1);
        for (var i = 1; i <= 500_000; i++) idx.Add((ulong)rng.NextInt64(), new PHashRef(i, null));
        idx.FindNearest(42, 8);
        var sw = Stopwatch.StartNew();
        for (var i = 0; i < 20; i++) idx.FindNearest((ulong)rng.NextInt64(), 8);
        var ms = sw.Elapsed.TotalMilliseconds / 20;
        TestContext.Current.SendDiagnosticMessage($"HammingIndex 500k scan: {ms:F2} ms, {idx.ApproxBytes / 1048576.0:F1} MB");
        Assert.True(ms < 5, $"{ms:F2} ms");
        Assert.True(idx.ApproxBytes <= 9_000_000, $"{idx.ApproxBytes} bytes");
    }
}
```

- [ ] **Step 2: Run** → FAIL.

- [ ] **Step 3: Implement.**

```csharp
// src/TagSystem.Media/Imaging/PHash.cs
namespace TagSystem.Media.Imaging;

public readonly record struct PHashResult(ulong Hash, double Detail);

/// <summary>Classic 64-bit DCT pHash plus a detail measure (spec §6.2, ST-M1-6).</summary>
public static class PHash
{
    private const int N = 32;
    private static readonly double[] Cos = BuildCos();

    private static double[] BuildCos()
    {
        var c = new double[N * N];
        for (var k = 0; k < N; k++)
            for (var n = 0; n < N; n++)
                c[k * N + n] = Math.Cos(Math.PI / N * (n + 0.5) * k);
        return c;
    }

    public static PHashResult Compute(ReadOnlySpan<byte> grey)
    {
        if (grey.Length != N * N) throw new ArgumentException("Expected 32x32 greyscale.", nameof(grey));
        var rows = new double[N * 8];                       // DCT along x, only the first 8 frequencies are needed
        for (var y = 0; y < N; y++)
            for (var k = 0; k < 8; k++)
            {
                double s = 0;
                for (var x = 0; x < N; x++) s += grey[y * N + x] * Cos[k * N + x];
                rows[y * 8 + k] = s;
            }

        Span<double> block = stackalloc double[64];          // then along y
        for (var v = 0; v < 8; v++)
            for (var u = 0; u < 8; u++)
            {
                double s = 0;
                for (var y = 0; y < N; y++) s += rows[y * 8 + u] * Cos[v * N + y];
                block[v * 8 + u] = s;
            }

        Span<double> ac = stackalloc double[63];
        block[1..].CopyTo(ac);
        double energy = 0;
        foreach (var a in ac) energy += a * a;
        ac.Sort();
        var median = ac[31];                                  // 63 values: the middle one
        ulong hash = 0;
        for (var i = 0; i < 64; i++)
            if (block[i] > median) hash |= 1UL << (63 - i);
        var detail = Math.Sqrt(energy) / (N * N * 255.0 / 4);
        return new PHashResult(hash, detail);
    }
}
```

The `Detail` normalization constant (`N*N*255/4`) is a starting point; Step 4 pins it against the flat/photo test. Keep whatever makes "flat < 0.02 ≤ photo-like" true with margin, and write the chosen constant into a comment with the measured values.

```csharp
// src/TagSystem.Media/Imaging/PHashReader.cs
using NetVips;

namespace TagSystem.Media.Imaging;

public static class PHashReader
{
    public static PHashResult Compute(string path)
    {
        VipsSetup.EnsureInitialized();
        using var thumb = Image.Thumbnail(path, 32, height: 32, size: Enums.Size.Force);
        using var flat = thumb.HasAlpha() ? thumb.Flatten(background: [255.0]) : thumb.Copy();
        using var grey = flat.Colourspace(Enums.Interpretation.BW);
        using var cast = grey.Cast(Enums.BandFormat.Uchar);
        using var band = cast.ExtractBand(0);
        return PHash.Compute(band.WriteToMemory());
    }
}
```

```csharp
// src/TagSystem.Core/Hashing/HammingIndex.cs
using System.Numerics;

namespace TagSystem.Core.Hashing;

/// <summary>A pHash owner: a stored file, or a hash without a file (deleted, held, or not yet committed).</summary>
public readonly record struct PHashRef(long? FileId, Hash256? Sha256);

/// <summary>
/// Near-match scan over every known pHash (spec §5 step 6). 16 bytes per entry: the pHash and a key that is a
/// file id (&gt; 0) or the negated slot of a SHA-256 in a small side list (≤ 0). Promote, Demote and Remove are
/// idempotent, so <c>NearMatchIndex</c> can replay them over a freshly loaded snapshot.
/// </summary>
public sealed class HammingIndex(int capacity = 1024)
{
    private readonly ReaderWriterLockSlim _lock = new();
    private ulong[] _hashes = new ulong[Math.Max(16, capacity)];
    private long[] _keys = new long[Math.Max(16, capacity)];
    private int _count;
    private readonly List<Hash256?> _side = [];
    private readonly Stack<int> _freeSide = new();

    public int Count { get { _lock.EnterReadLock(); try { return _count; } finally { _lock.ExitReadLock(); } } }

    public long ApproxBytes
    {
        get { _lock.EnterReadLock(); try { return (_hashes.LongLength + _keys.LongLength) * 8 + _side.Capacity * 40L; } finally { _lock.ExitReadLock(); } }
    }

    public void Add(ulong hash, PHashRef r)
    {
        _lock.EnterWriteLock();
        try
        {
            long key;
            if (r.FileId is long id) key = id;
            else if (_side.IndexOf(r.Sha256) >= 0) return;                 // already present
            else key = -NewSlot(r.Sha256 ?? throw new ArgumentException("PHashRef needs a file id or a SHA-256.", nameof(r)));
            if (_count == _hashes.Length)
            {
                Array.Resize(ref _hashes, _count * 2);
                Array.Resize(ref _keys, _count * 2);
            }

            _hashes[_count] = hash;
            _keys[_count] = key;
            _count++;
        }
        finally { _lock.ExitWriteLock(); }
    }

    public void Promote(Hash256 sha, long fileId)
    {
        _lock.EnterWriteLock();
        try
        {
            var slot = _side.IndexOf(sha);
            if (slot < 0) return;
            var i = Array.IndexOf(_keys, -(long)slot, 0, _count);
            if (i >= 0) _keys[i] = fileId;
            FreeSlot(slot);
        }
        finally { _lock.ExitWriteLock(); }
    }

    public void Demote(long fileId, Hash256 sha)
    {
        _lock.EnterWriteLock();
        try
        {
            var i = Array.IndexOf(_keys, fileId, 0, _count);
            if (i >= 0) _keys[i] = -NewSlot(sha);
        }
        finally { _lock.ExitWriteLock(); }
    }

    public bool Remove(Hash256 sha)
    {
        _lock.EnterWriteLock();
        try
        {
            var slot = _side.IndexOf(sha);
            if (slot < 0) return false;
            var i = Array.IndexOf(_keys, -(long)slot, 0, _count);
            if (i >= 0)
            {
                _count--;
                _hashes[i] = _hashes[_count];
                _keys[i] = _keys[_count];
            }

            FreeSlot(slot);
            return true;
        }
        finally { _lock.ExitWriteLock(); }
    }

    public (PHashRef Ref, int Distance)? FindNearest(ulong hash, int maxDistance)
    {
        _lock.EnterReadLock();
        try
        {
            var best = -1; var bestD = maxDistance + 1;
            var hashes = _hashes.AsSpan(0, _count);
            for (var i = 0; i < hashes.Length; i++)
            {
                var d = BitOperations.PopCount(hashes[i] ^ hash);
                if (d < bestD) { bestD = d; best = i; if (d == 0) break; }
            }

            if (best < 0) return null;
            var key = _keys[best];
            return (key > 0 ? new PHashRef(key, null) : new PHashRef(null, _side[(int)-key]), bestD);
        }
        finally { _lock.ExitReadLock(); }
    }

    private int NewSlot(Hash256 sha)
    {
        if (_freeSide.TryPop(out var slot)) { _side[slot] = sha; return slot; }
        _side.Add(sha);
        return _side.Count - 1;
    }

    private void FreeSlot(int slot)
    {
        _side[slot] = null;
        _freeSide.Push(slot);
    }
}
```

- [ ] **Step 4: Run** → PASS (tune the `Detail` constant as described). **Step 5: Commit.**

---

### Task 11: Media analyzer facade and poison-file quarantine (spec §5 step 4, §9.3)

**Files:**
- Create: `src/TagSystem.Core/Import/IMediaAnalyzer.cs`, `src/TagSystem.Media/Imaging/MediaAnalyzer.cs`, `src/TagSystem.Data/Maintenance/QuarantineMarkers.cs`
- Test: `tests/TagSystem.Media.Tests/MediaAnalyzerTests.cs`, `tests/TagSystem.Data.Tests/QuarantineMarkersTests.cs`

**Interfaces:**
- Produces (Core):
  - `enum DecodeState { Ok, Unsupported, Quarantined }`
  - `sealed record AnalysisLimits(long PixelLimit, long AnimationWorkCap, double LowDetailFloor)`
  - `sealed record ImageAnalysis(int? Width, int? Height, int? FrameCount, Hash256? PixelHash, string? PixelHashDecoder, ulong? PHash, bool LowDetail, DecodeState State)`
  - `interface IMediaAnalyzer { Task<ImageAnalysis> AnalyzeImageAsync(string path, string sniffedExt, AnalysisLimits limits, CancellationToken ct); }`
  - `interface IDecodeMarker { IDisposable Enter(string key); }` — written before native decoding, cleared on dispose.
- Produces (Media): `MediaAnalyzer(DecodeMemoryGate gate, IDecodeMarker marker) : IMediaAnalyzer` — marker (written **before** the header probe, which already parses untrusted bytes in native code) → probe → `VipsSetup.LoaderMatches(sniffedExt, header.Loader)` or `Unsupported` → pixel hash (with the gate when orientation ≠ 1) → pHash; any libvips exception → `DecodeState.Unsupported` with whatever header values were read.
- Produces (Data): `sealed class QuarantineMarkers(LibraryLayout layout) : IDecodeMarker` with `IDisposable Enter(string key)` (writes `key` to `.decoding/<thread-id>.marker`, no fsync; dispose deletes it) and `IReadOnlyList<string> CollectLeftovers()` (reads and deletes all marker files; called once at start-up before jobs resume).

**Acceptance Criteria:**
- A valid PNG yields dimensions, pixel hash, decoder id `libvips/8.x.y/pngload…`, pHash and `State = Ok`.
- A truncated PNG (first 100 bytes of a valid one) yields `State = Unsupported`, no exception.
- A valid PNG analyzed with `sniffedExt = "jpg"` (loader mismatch) yields `State = Unsupported` and no hashes.
- A marker left behind (simulated by not disposing) is returned by `CollectLeftovers` and removed.

- [ ] **Step 1: Write the failing tests**

```csharp
// tests/TagSystem.Media.Tests/MediaAnalyzerTests.cs
using NetVips;
using TagSystem.Core.Import;
using TagSystem.Media.Imaging;

namespace TagSystem.Media.Tests;

public sealed class MediaAnalyzerTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("ts-an-").FullName;
    public void Dispose() => Directory.Delete(_dir, true);
    private static readonly AnalysisLimits Limits = new(268_000_000, 2_000_000_000, 0.02);

    private sealed class NoMarker : IDecodeMarker
    {
        public IDisposable Enter(string key) => new Noop();
        private sealed class Noop : IDisposable { public void Dispose() { } }
    }

    [Fact]
    public async Task Analyzes_a_png()
    {
        using var img = Image.Gaussnoise(64, 48, seed: 2).Cast(Enums.BandFormat.Uchar);
        var p = TestImages.Save(img, _dir, "a.png");
        var a = await new MediaAnalyzer(new DecodeMemoryGate(), new NoMarker()).AnalyzeImageAsync(p, "png", Limits, default);
        Assert.Equal(DecodeState.Ok, a.State);
        Assert.Equal(64, a.Width);
        Assert.NotNull(a.PixelHash);
        Assert.StartsWith("libvips/8.", a.PixelHashDecoder);
        Assert.NotNull(a.PHash);
    }

    [Fact]
    public async Task Truncated_file_is_unsupported()
    {
        using var img = Image.Gaussnoise(64, 48, seed: 2).Cast(Enums.BandFormat.Uchar);
        var p = TestImages.Save(img, _dir, "b.png");
        var bytes = await File.ReadAllBytesAsync(p);
        await File.WriteAllBytesAsync(p, bytes[..100]);
        var a = await new MediaAnalyzer(new DecodeMemoryGate(), new NoMarker()).AnalyzeImageAsync(p, "png", Limits, default);
        Assert.Equal(DecodeState.Unsupported, a.State);
        Assert.Null(a.PixelHash);
    }

    [Fact]
    public async Task Loader_mismatch_is_unsupported()
    {
        using var img = Image.Gaussnoise(64, 48, seed: 2).Cast(Enums.BandFormat.Uchar);
        var p = TestImages.Save(img, _dir, "c.png");
        var a = await new MediaAnalyzer(new DecodeMemoryGate(), new NoMarker()).AnalyzeImageAsync(p, "jpg", Limits, default);
        Assert.Equal(DecodeState.Unsupported, a.State);
        Assert.Null(a.PixelHash);
        Assert.Null(a.PHash);
    }
}
```

```csharp
// tests/TagSystem.Data.Tests/QuarantineMarkersTests.cs
using TagSystem.Core.Library;
using TagSystem.Data.Maintenance;

namespace TagSystem.Data.Tests;

public class QuarantineMarkersTests
{
    [Fact]
    public void Leftover_markers_are_collected_once()
    {
        using var tmp = new TempDir();
        var layout = new LibraryLayout(tmp.Path, Path.Combine(tmp.Path, "files"), Path.Combine(tmp.Path, "backups"));
        var m = new QuarantineMarkers(layout);
        using (m.Enter("cleared")) { }
        _ = m.Enter("staged:abc");                       // simulates a crash: never disposed
        Assert.Equal(new[] { "staged:abc" }, m.CollectLeftovers());
        Assert.Empty(m.CollectLeftovers());
    }
}
```

- [ ] **Step 2: Run** → FAIL.

- [ ] **Step 3: Implement.**

```csharp
// src/TagSystem.Core/Import/IMediaAnalyzer.cs
using TagSystem.Core.Hashing;

namespace TagSystem.Core.Import;

public enum DecodeState { Ok, Unsupported, Quarantined }

public sealed record AnalysisLimits(long PixelLimit, long AnimationWorkCap, double LowDetailFloor);

public sealed record ImageAnalysis(int? Width, int? Height, int? FrameCount, Hash256? PixelHash, string? PixelHashDecoder,
    ulong? PHash, bool LowDetail, DecodeState State);

public interface IMediaAnalyzer
{
    Task<ImageAnalysis> AnalyzeImageAsync(string path, string sniffedExt, AnalysisLimits limits, CancellationToken ct);
}

public interface IDecodeMarker
{
    IDisposable Enter(string key);
}
```

```csharp
// src/TagSystem.Media/Imaging/MediaAnalyzer.cs
using NetVips;
using TagSystem.Core.Import;

namespace TagSystem.Media.Imaging;

public sealed class MediaAnalyzer(DecodeMemoryGate gate, IDecodeMarker marker) : IMediaAnalyzer
{
    public async Task<ImageAnalysis> AnalyzeImageAsync(string path, string sniffedExt, AnalysisLimits limits, CancellationToken ct)
    {
        using var _ = marker.Enter(path);   // before the probe: header parsing is native code on untrusted bytes
        ImageHeader header;
        try
        {
            header = ImageProbe.Read(path);
        }
        catch (VipsException)
        {
            return new ImageAnalysis(null, null, null, null, null, null, false, DecodeState.Unsupported);
        }

        if (!VipsSetup.LoaderMatches(sniffedExt, header.Loader))
        {
            return new ImageAnalysis(null, null, null, null, null, null, false, DecodeState.Unsupported);
        }

        IDisposable? lease = null;
        try
        {
            if (header.Orientation != 1)
                lease = await gate.EnterAsync((long)header.Width * header.Height * 4 * (header.BitDepth / 8), ct);
            var pixel = PixelHashReader.Compute(path, header, limits.PixelLimit, limits.AnimationWorkCap);
            lease?.Dispose();
            lease = null;
            PHashResult? ph = (long)header.Width * header.Height <= limits.PixelLimit || header.Loader.StartsWith("jpegload", StringComparison.Ordinal)
                ? PHashReader.Compute(path) : null;
            return new ImageAnalysis(header.Width, header.Height, header.Frames, pixel,
                pixel is null ? null : PixelHashReader.DecoderId(header.Loader),
                ph?.Hash, ph is { } p && p.Detail < limits.LowDetailFloor, DecodeState.Ok);
        }
        catch (VipsException)
        {
            return new ImageAnalysis(header.Width, header.Height, header.Frames, null, null, null, false, DecodeState.Unsupported);
        }
        finally
        {
            lease?.Dispose();
        }
    }
}
```

(Over-limit images get a pHash only when libvips can shrink on load: JPEG via `shrink`, matching spec §5 step 3; WebP also shrinks on load, add `webpload` to the condition.)

```csharp
// src/TagSystem.Data/Maintenance/QuarantineMarkers.cs
using TagSystem.Core.Import;
using TagSystem.Core.Library;

namespace TagSystem.Data.Maintenance;

/// <summary>Poison-file markers (spec §9.3): a process crash leaves the file behind; no fsync needed.</summary>
public sealed class QuarantineMarkers(LibraryLayout layout) : IDecodeMarker
{
    public IDisposable Enter(string key)
    {
        Directory.CreateDirectory(layout.DecodingDir);
        var path = Path.Combine(layout.DecodingDir, $"{Environment.CurrentManagedThreadId}-{Guid.NewGuid():N}.marker");
        File.WriteAllText(path, key);
        return new Marker(path);
    }

    public IReadOnlyList<string> CollectLeftovers()
    {
        if (!Directory.Exists(layout.DecodingDir)) return [];
        var keys = new List<string>();
        foreach (var f in Directory.GetFiles(layout.DecodingDir, "*.marker"))
        {
            var text = File.ReadAllText(f);
            if (text.Length > 0) keys.Add(text);
            File.Delete(f);
        }

        return keys;
    }

    private sealed class Marker(string path) : IDisposable
    {
        public void Dispose() => File.Delete(path);
    }
}
```

Marker keys are the staged file path (`MediaAnalyzer` passes the path it decodes). Task 13's start-up step maps a leftover staged path to its job and imports that file with `decode_state = quarantined`.

- [ ] **Step 4: Run** → PASS. **Step 5: Commit.**

---

### Task 12: Repositories for files, names, known hashes and Import review

**Files:**
- Create: `src/TagSystem.Data/Repositories/FilesRepository.cs`, `FileNamesRepository.cs`, `KnownHashesRepository.cs`, `ImportReviewRepository.cs`, `src/TagSystem.Core/Import/KnownHash.cs`
- Test: `tests/TagSystem.Data.Tests/RepositoriesTests.cs`

**Interfaces:**
- Produces (Core): `enum HashAlgo { Sha256, Md5, Pixel }`; `enum KnownHashStatus { InLibrary, Replaced, SamePixels, Deleted, Ignored }`; `sealed record KnownHash(HashAlgo Algo, byte[] Hash, KnownHashStatus Status, long? FileId, long? ReplacedByFileId, ulong? PHash, bool DoNotReimport)`.
- Produces (Data), all static and taking `(SqliteConnection c, SqliteTransaction? tx, …)` so several calls share one writer transaction:
  - `FilesRepository.Insert(c, tx, NewFile f, long nowMs) → long id`; `GetById(c, tx, long id) → FileRow?`; `GetBySha(c, tx, Hash256 sha) → FileRow?`; `ListShard(c, tx, byte shard) → IReadOnlyList<FileRow>`; `UpdateDiskMtime(c, tx, long id, long mtime)`; `SetStatus(…)` (Task 15 uses).
  - `sealed record NewFile(Hash256 Sha256, Md5Hash Md5, string Ext, long Size, string Mime, int? Width, int? Height, long? DurationMs, int? FrameCount, bool? HasAudio, ulong? PHash, Hash256? PixelHash, string? PixelHashDecoder, DecodeState DecodeState, long DiskMtime, int? MotwZone)`.
  - `sealed record FileRow(long Id, Hash256 Sha256, string Ext, long Size, string Status, string? RestoreStatus, long? TrashedAt, long DiskMtime, Hash256? PixelHash, string? PixelHashDecoder, ulong? PHash)`.
  - `FileNamesRepository.Add(c, tx, long fileId, string name, string source, long nowMs)` — `INSERT OR IGNORE`, name truncated to 1,024 chars (ST-M1-10).
  - `KnownHashesRepository.Get(c, tx, HashAlgo algo, ReadOnlySpan<byte> hash) → KnownHash?`; `Upsert(c, tx, KnownHash k, long nowMs)` (keeps `first_seen` on update); `LoadPHashes(c) → IEnumerable<(ulong PHash, PHashRef Ref)>` for `sha256` rows with a pHash and status `in_library` (as file entries) or `deleted` (hash-only), plus the newcomers held in `import_review` (hash-only), so held items still near-match after a restart.
  - `ImportReviewRepository.Add(c, tx, ReviewItem r, long nowMs) → long`; `Get(c, tx, long id) → ReviewItem?`; `Delete(c, tx, long id)`; `List(c) → IReadOnlyList<ReviewItem>`; `StagedNames(c) → IReadOnlySet<string>`; `HeldStagedName(c, tx, byte[] sha256) → string?` (uses `ix_import_review_sha`; Task 13 stops a held file from being held twice).
  - `sealed record ReviewItem(long Id, string Kind, string StagedName, NewFile File, string ArrivalName, string? SourcePath, long? MatchFileId, byte[]? MatchHash, int? Distance)`.
- Enum ↔ text mapping: `in_library`, `replaced`, `same_pixels`, `deleted`, `ignored`; `sha256`, `md5`, `pixel`; `ok`, `unsupported`, `quarantined` (helpers `ToDb`/`FromDb` in each repository).

**Acceptance Criteria:**
- Insert then `GetBySha` round-trips every column, including null pixel hash and `motw_zone`.
- Inserting a second stored file with the same SHA-256 throws `SqliteException` with `SqliteErrorCode == 19` (constraint).
- `FileNamesRepository.Add` twice with the same name adds one row; a 2,000-char name is stored as 1,024 chars; `file_names_fts` finds a 3-char substring of a Japanese name.
- `KnownHashesRepository.Upsert` updates status but keeps `first_seen`.
- `LoadPHashes` returns `in_library` rows as file entries, `deleted` rows and pending `import_review` newcomers as hash-only entries, and nothing else.
- `HeldStagedName` returns the staged name of the review row with that SHA-256, or null.

- [ ] **Step 1: Write the failing tests**

```csharp
// tests/TagSystem.Data.Tests/RepositoriesTests.cs
using Microsoft.Data.Sqlite;
using TagSystem.Core.Hashing;
using TagSystem.Core.Import;
using TagSystem.Data.Library;
using TagSystem.Data.Repositories;
using TagSystem.Data.Sql;
using TagSystem.Media.Files;

namespace TagSystem.Data.Tests;

public class RepositoriesTests
{
    internal static NewFile Sample(int seed, Hash256? pixel = null) => new(
        new Hash256((ulong)seed, 1, 2, 3), new Md5Hash((ulong)seed, 9), "png", 1234, "image/png",
        64, 48, null, 1, null, 0xF0F0UL, pixel, pixel is null ? null : "libvips/8.18.3/pngload", DecodeState.Ok, 1000, 3);

    [Fact]
    public async Task Files_round_trip_and_unique_sha()
    {
        using var tmp = new TempDir();
        await using var s = await LibrarySession.CreateAsync(tmp.Path, new FakeClock(7), new FileStore());
        var f = Sample(1, new Hash256(5, 5, 5, 5));
        var id = await s.Db.Writer.RunAsync((c, tx) => FilesRepository.Insert(c, tx, f, 7));
        using var r = s.Db.OpenReader();
        var row = FilesRepository.GetBySha(r, null, f.Sha256)!;
        Assert.Equal(id, row.Id);
        Assert.Equal(f.PixelHash, row.PixelHash);
        Assert.Equal(0xF0F0UL, row.PHash);
        Assert.Equal("inbox", row.Status);
        var e = await Assert.ThrowsAsync<SqliteException>(() => s.Db.Writer.RunAsync((c, tx) => FilesRepository.Insert(c, tx, f, 8)));
        Assert.Equal(19, e.SqliteErrorCode);
    }

    [Fact]
    public async Task Names_are_deduplicated_capped_and_searchable()
    {
        using var tmp = new TempDir();
        await using var s = await LibrarySession.CreateAsync(tmp.Path, new FakeClock(7), new FileStore());
        var id = await s.Db.Writer.RunAsync((c, tx) => FilesRepository.Insert(c, tx, Sample(2), 7));
        await s.Db.Writer.RunAsync((c, tx) =>
        {
            FileNamesRepository.Add(c, tx, id, "東京タワーの夜景.jpg", "import", 7);
            FileNamesRepository.Add(c, tx, id, "東京タワーの夜景.jpg", "import", 8);
            FileNamesRepository.Add(c, tx, id, new string('a', 2000), "import", 9);
            return 0;
        });
        using var r = s.Db.OpenReader();
        Assert.Equal(2L, (long)r.Cmd("SELECT count(*) FROM file_names").ExecuteScalar()!);
        Assert.Equal(1024L, (long)r.Cmd("SELECT max(length(name)) FROM file_names").ExecuteScalar()!);
        Assert.Equal(1L, (long)r.Cmd("SELECT count(*) FROM file_names_fts WHERE file_names_fts MATCH '\"タワー\"'").ExecuteScalar()!);
    }

    [Fact]
    public async Task Known_hash_upsert_keeps_first_seen_and_phash_load_filters()
    {
        using var tmp = new TempDir();
        await using var s = await LibrarySession.CreateAsync(tmp.Path, new FakeClock(7), new FileStore());
        var h = new byte[32]; h[0] = 1;
        var g = new byte[32]; g[0] = 2;
        await s.Db.Writer.RunAsync((c, tx) =>
        {
            KnownHashesRepository.Upsert(c, tx, new KnownHash(HashAlgo.Sha256, h, KnownHashStatus.InLibrary, null, null, 5UL, false), 100);
            KnownHashesRepository.Upsert(c, tx, new KnownHash(HashAlgo.Sha256, h, KnownHashStatus.Deleted, null, null, 5UL, true), 200);
            KnownHashesRepository.Upsert(c, tx, new KnownHash(HashAlgo.Sha256, g, KnownHashStatus.Ignored, null, null, 6UL, false), 300);
            return 0;
        });
        var held = Sample(9);                                     // a newcomer waiting in Import review
        await s.Db.Writer.RunAsync((c, tx) => ImportReviewRepository.Add(c, tx,
            new ReviewItem(0, "near_match", "held.png", held, "held.png", null, null, h, 3), 400));
        using var r = s.Db.OpenReader();
        var k = KnownHashesRepository.Get(r, null, HashAlgo.Sha256, h)!;
        Assert.Equal(KnownHashStatus.Deleted, k.Status);
        Assert.True(k.DoNotReimport);
        Assert.Equal(100L, (long)r.Cmd("SELECT first_seen FROM known_hashes WHERE hash=$h").P("$h", h).ExecuteScalar()!);
        var loaded = KnownHashesRepository.LoadPHashes(r).ToList();
        Assert.Equal(2, loaded.Count);
        Assert.Contains(loaded, e => e.PHash == 5UL && e.Ref == new PHashRef(null, Hash256.FromBytes(h)));
        Assert.Contains(loaded, e => e.PHash == 0xF0F0UL && e.Ref == new PHashRef(null, held.Sha256));
        Assert.Equal("held.png", ImportReviewRepository.HeldStagedName(r, null, held.Sha256.ToArray()));
        Assert.Null(ImportReviewRepository.HeldStagedName(r, null, g));
    }
}
```

- [ ] **Step 2: Run** → FAIL.

- [ ] **Step 3: Implement.**

```csharp
// src/TagSystem.Core/Import/KnownHash.cs
namespace TagSystem.Core.Import;

public enum HashAlgo { Sha256, Md5, Pixel }

public enum KnownHashStatus { InLibrary, Replaced, SamePixels, Deleted, Ignored }

public sealed record KnownHash(HashAlgo Algo, byte[] Hash, KnownHashStatus Status, long? FileId, long? ReplacedByFileId, ulong? PHash, bool DoNotReimport);
```

```csharp
// src/TagSystem.Data/Repositories/FilesRepository.cs
using Microsoft.Data.Sqlite;
using TagSystem.Core.Hashing;
using TagSystem.Core.Import;
using TagSystem.Data.Sql;

namespace TagSystem.Data.Repositories;

public sealed record NewFile(Hash256 Sha256, Md5Hash Md5, string Ext, long Size, string Mime, int? Width, int? Height,
    long? DurationMs, int? FrameCount, bool? HasAudio, ulong? PHash, Hash256? PixelHash, string? PixelHashDecoder,
    DecodeState DecodeState, long DiskMtime, int? MotwZone);

public sealed record FileRow(long Id, Hash256 Sha256, string Ext, long Size, string Status, string? RestoreStatus, long? TrashedAt,
    long DiskMtime, Hash256? PixelHash, string? PixelHashDecoder, ulong? PHash);

public static class FilesRepository
{
    private const string Columns = "id, sha256, ext, size, status, restore_status, trashed_at, disk_mtime, pixel_hash, pixel_hash_decoder, phash";

    public static string ToDb(DecodeState s) => s switch { DecodeState.Ok => "ok", DecodeState.Unsupported => "unsupported", _ => "quarantined" };

    public static long Insert(SqliteConnection c, SqliteTransaction? tx, NewFile f, long now) =>
        (long)c.Cmd("""
            INSERT INTO files(sha256, storage, ext, md5, size, mime, width, height, duration_ms, frame_count, has_audio,
                              phash, pixel_hash, pixel_hash_decoder, status, decode_state, imported_at, modified_at, disk_mtime, motw_zone)
            VALUES($sha, 'store', $ext, $md5, $size, $mime, $w, $h, $dur, $fc, $audio,
                   $ph, $px, $pxd, 'inbox', $ds, $now, $now, $mt, $motw)
            RETURNING id
            """, tx)
            .P("$sha", f.Sha256.ToArray()).P("$ext", f.Ext).P("$md5", f.Md5.ToArray()).P("$size", f.Size).P("$mime", f.Mime)
            .P("$w", f.Width).P("$h", f.Height).P("$dur", f.DurationMs).P("$fc", f.FrameCount)
            .P("$audio", f.HasAudio is null ? null : f.HasAudio.Value ? 1 : 0)
            .P("$ph", f.PHash is null ? null : unchecked((long)f.PHash.Value))
            .P("$px", f.PixelHash?.ToArray()).P("$pxd", f.PixelHashDecoder).P("$ds", ToDb(f.DecodeState))
            .P("$now", now).P("$mt", f.DiskMtime).P("$motw", f.MotwZone)
            .ExecuteScalar()!;

    public static FileRow? GetById(SqliteConnection c, SqliteTransaction? tx, long id) =>
        One(c.Cmd($"SELECT {Columns} FROM files WHERE id=$id", tx).P("$id", id));

    public static FileRow? GetBySha(SqliteConnection c, SqliteTransaction? tx, Hash256 sha) =>
        One(c.Cmd($"SELECT {Columns} FROM files WHERE sha256=$s AND storage='store'", tx).P("$s", sha.ToArray()));

    public static IReadOnlyList<FileRow> ListShard(SqliteConnection c, SqliteTransaction? tx, byte shard)
    {
        var lo = new byte[32]; lo[0] = shard;
        var cmd = c.Cmd($"SELECT {Columns} FROM files WHERE storage='store' AND sha256 >= $lo AND sha256 < $hi", tx).P("$lo", lo);
        if (shard == 0xFF) cmd.CommandText = $"SELECT {Columns} FROM files WHERE storage='store' AND sha256 >= $lo";
        else { var hi = new byte[32]; hi[0] = (byte)(shard + 1); cmd.P("$hi", hi); }
        return Many(cmd);
    }

    public static void UpdateDiskMtime(SqliteConnection c, SqliteTransaction? tx, long id, long mtime) =>
        c.Cmd("UPDATE files SET disk_mtime=$m WHERE id=$id", tx).P("$m", mtime).P("$id", id).ExecuteNonQuery();

    public static void SetStatus(SqliteConnection c, SqliteTransaction? tx, long id, string status, string? restoreStatus, long? trashedAt, long now) =>
        c.Cmd("UPDATE files SET status=$s, restore_status=$r, trashed_at=$t, modified_at=$now WHERE id=$id", tx)
            .P("$s", status).P("$r", restoreStatus).P("$t", trashedAt).P("$now", now).P("$id", id).ExecuteNonQuery();

    private static FileRow? One(SqliteCommand cmd) => Many(cmd).FirstOrDefault();

    private static List<FileRow> Many(SqliteCommand cmd)
    {
        using (cmd)
        using (var r = cmd.ExecuteReader())
        {
            var list = new List<FileRow>();
            while (r.Read())
            {
                var px = r.GetBlobOrNull(8);
                var ph = r.GetInt64OrNull(10);
                list.Add(new FileRow(r.GetInt64(0), Hash256.FromBytes(r.GetBlobOrNull(1)!), r.GetString(2), r.GetInt64(3), r.GetString(4),
                    r.GetStringOrNull(5), r.GetInt64OrNull(6), r.GetInt64(7), px is null ? null : Hash256.FromBytes(px), r.GetStringOrNull(9),
                    ph is null ? null : unchecked((ulong)ph.Value)));
            }

            return list;
        }
    }
}
```

```csharp
// src/TagSystem.Data/Repositories/FileNamesRepository.cs
using Microsoft.Data.Sqlite;
using TagSystem.Data.Sql;

namespace TagSystem.Data.Repositories;

public static class FileNamesRepository
{
    public const int MaxLength = 1024;

    public static void Add(SqliteConnection c, SqliteTransaction? tx, long fileId, string name, string source, long now)
    {
        var stored = name.Length > MaxLength ? name[..MaxLength] : name;
        c.Cmd("INSERT OR IGNORE INTO file_names(file_id, name, source, first_seen) VALUES($f, $n, $s, $now)", tx)
            .P("$f", fileId).P("$n", stored).P("$s", source).P("$now", now).ExecuteNonQuery();
    }
}
```

`INSERT OR IGNORE` skips the FTS trigger for ignored rows (no row inserted), so the FTS index stays consistent.

```csharp
// src/TagSystem.Data/Repositories/KnownHashesRepository.cs
using Microsoft.Data.Sqlite;
using TagSystem.Core.Hashing;
using TagSystem.Core.Import;
using TagSystem.Data.Sql;

namespace TagSystem.Data.Repositories;

public static class KnownHashesRepository
{
    public static string ToDb(HashAlgo a) => a switch { HashAlgo.Sha256 => "sha256", HashAlgo.Md5 => "md5", _ => "pixel" };

    public static string ToDb(KnownHashStatus s) => s switch
    {
        KnownHashStatus.InLibrary => "in_library", KnownHashStatus.Replaced => "replaced", KnownHashStatus.SamePixels => "same_pixels",
        KnownHashStatus.Deleted => "deleted", _ => "ignored",
    };

    public static KnownHashStatus StatusFromDb(string s) => s switch
    {
        "in_library" => KnownHashStatus.InLibrary, "replaced" => KnownHashStatus.Replaced, "same_pixels" => KnownHashStatus.SamePixels,
        "deleted" => KnownHashStatus.Deleted, _ => KnownHashStatus.Ignored,
    };

    public static KnownHash? Get(SqliteConnection c, SqliteTransaction? tx, HashAlgo algo, ReadOnlySpan<byte> hash)
    {
        using var cmd = c.Cmd("SELECT status, file_id, replaced_by_file_id, phash, do_not_reimport FROM known_hashes WHERE algo=$a AND hash=$h", tx)
            .P("$a", ToDb(algo)).P("$h", hash.ToArray());
        using var r = cmd.ExecuteReader();
        if (!r.Read()) return null;
        var ph = r.GetInt64OrNull(3);
        return new KnownHash(algo, hash.ToArray(), StatusFromDb(r.GetString(0)), r.GetInt64OrNull(1), r.GetInt64OrNull(2),
            ph is null ? null : unchecked((ulong)ph.Value), r.GetInt64(4) == 1);
    }

    public static void Upsert(SqliteConnection c, SqliteTransaction? tx, KnownHash k, long now) =>
        c.Cmd("""
            INSERT INTO known_hashes(algo, hash, status, file_id, replaced_by_file_id, phash, do_not_reimport, first_seen)
            VALUES($a, $h, $s, $f, $rb, $ph, $dn, $now)
            ON CONFLICT(algo, hash) DO UPDATE SET status=excluded.status, file_id=excluded.file_id,
                replaced_by_file_id=excluded.replaced_by_file_id, phash=coalesce(excluded.phash, known_hashes.phash),
                do_not_reimport=excluded.do_not_reimport
            """, tx)
            .P("$a", ToDb(k.Algo)).P("$h", k.Hash).P("$s", ToDb(k.Status)).P("$f", k.FileId).P("$rb", k.ReplacedByFileId)
            .P("$ph", k.PHash is null ? null : unchecked((long)k.PHash.Value)).P("$dn", k.DoNotReimport ? 1 : 0).P("$now", now)
            .ExecuteNonQuery();

    public static IEnumerable<(ulong PHash, PHashRef Ref)> LoadPHashes(SqliteConnection c)
    {
        using var cmd = c.Cmd("""
            SELECT phash, CASE status WHEN 'in_library' THEN file_id END, hash FROM known_hashes
             WHERE algo='sha256' AND phash IS NOT NULL AND status IN ('in_library','deleted')
            UNION ALL
            SELECT phash, NULL, sha256 FROM import_review WHERE phash IS NOT NULL
            """);
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            var ph = unchecked((ulong)r.GetInt64(0));
            yield return r.GetInt64OrNull(1) is long id
                ? (ph, new PHashRef(id, null))
                : (ph, new PHashRef(null, Hash256.FromBytes(r.GetBlobOrNull(2)!)));
        }
    }
}
```

```csharp
// src/TagSystem.Data/Repositories/ImportReviewRepository.cs
using Microsoft.Data.Sqlite;
using TagSystem.Core.Hashing;
using TagSystem.Core.Import;
using TagSystem.Data.Sql;

namespace TagSystem.Data.Repositories;

public sealed record ReviewItem(long Id, string Kind, string StagedName, NewFile File, string ArrivalName, string? SourcePath,
    long? MatchFileId, byte[]? MatchHash, int? Distance);

public static class ImportReviewRepository
{
    private const string Columns = "id, kind, staged_name, sha256, md5, size, mime, ext, width, height, duration_ms, frame_count, has_audio, phash, pixel_hash, pixel_hash_decoder, arrival_name, source_path, match_file_id, match_hash, distance";

    public static long Add(SqliteConnection c, SqliteTransaction? tx, ReviewItem r, long now)
    {
        var f = r.File;
        return (long)c.Cmd($"""
            INSERT INTO import_review(kind, staged_name, sha256, md5, size, mime, ext, width, height, duration_ms, frame_count, has_audio,
                                      phash, pixel_hash, pixel_hash_decoder, arrival_name, source_path, match_file_id, match_hash, distance, created_at)
            VALUES($k, $sn, $sha, $md5, $size, $mime, $ext, $w, $h, $dur, $fc, $audio, $ph, $px, $pxd, $an, $sp, $mf, $mh, $d, $now)
            RETURNING id
            """, tx)
            .P("$k", r.Kind).P("$sn", r.StagedName).P("$sha", f.Sha256.ToArray()).P("$md5", f.Md5.ToArray()).P("$size", f.Size)
            .P("$mime", f.Mime).P("$ext", f.Ext).P("$w", f.Width).P("$h", f.Height).P("$dur", f.DurationMs).P("$fc", f.FrameCount)
            .P("$audio", f.HasAudio is null ? null : f.HasAudio.Value ? 1 : 0)
            .P("$ph", f.PHash is null ? null : unchecked((long)f.PHash.Value)).P("$px", f.PixelHash?.ToArray()).P("$pxd", f.PixelHashDecoder)
            .P("$an", r.ArrivalName).P("$sp", r.SourcePath).P("$mf", r.MatchFileId).P("$mh", r.MatchHash).P("$d", r.Distance).P("$now", now)
            .ExecuteScalar()!;
    }

    public static ReviewItem? Get(SqliteConnection c, SqliteTransaction? tx, long id) =>
        Read(c.Cmd($"SELECT {Columns} FROM import_review WHERE id=$id", tx).P("$id", id)).FirstOrDefault();

    public static IReadOnlyList<ReviewItem> List(SqliteConnection c) => Read(c.Cmd($"SELECT {Columns} FROM import_review ORDER BY id"));

    public static void Delete(SqliteConnection c, SqliteTransaction? tx, long id) =>
        c.Cmd("DELETE FROM import_review WHERE id=$id", tx).P("$id", id).ExecuteNonQuery();

    public static string? HeldStagedName(SqliteConnection c, SqliteTransaction? tx, byte[] sha256) =>
        c.Cmd("SELECT staged_name FROM import_review WHERE sha256=$sha LIMIT 1", tx).P("$sha", sha256).ExecuteScalar() as string;

    public static IReadOnlySet<string> StagedNames(SqliteConnection c)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using var r = c.Cmd("SELECT staged_name FROM import_review").ExecuteReader();
        while (r.Read()) set.Add(r.GetString(0));
        return set;
    }

    private static List<ReviewItem> Read(SqliteCommand cmd)
    {
        using (cmd)
        using (var r = cmd.ExecuteReader())
        {
            var list = new List<ReviewItem>();
            while (r.Read())
            {
                var px = r.GetBlobOrNull(14);
                var ph = r.GetInt64OrNull(13);
                var audio = r.GetInt64OrNull(12);
                var file = new NewFile(Hash256.FromBytes(r.GetBlobOrNull(3)!), Md5Hash.FromBytes(r.GetBlobOrNull(4)!), r.GetString(7), r.GetInt64(5),
                    r.GetString(6), r.GetInt32OrNull(8), r.GetInt32OrNull(9), r.GetInt64OrNull(10), r.GetInt32OrNull(11),
                    audio is null ? null : audio == 1, ph is null ? null : unchecked((ulong)ph.Value),
                    px is null ? null : Hash256.FromBytes(px), r.GetStringOrNull(15), DecodeState.Ok, 0, null);
                list.Add(new ReviewItem(r.GetInt64(0), r.GetString(1), r.GetString(2), file, r.GetString(16), r.GetStringOrNull(17),
                    r.GetInt64OrNull(18), r.GetBlobOrNull(19), r.GetInt32OrNull(20)));
            }

            return list;
        }
    }
}
```

- [ ] **Step 4: Run** → PASS. **Step 5: Commit.**

---

### Task 13: The import pipeline (spec §5, ST-M1-1, ST-M1-2, ST-M1-6)

**Files:**
- Create: `src/TagSystem.Core/Import/ImportOutcome.cs`, `src/TagSystem.Core/Files/IRecycleBin.cs`, `src/TagSystem.Core/Files/IFreeSpace.cs`, `src/TagSystem.Core/Files/CrashPoints.cs`, `src/TagSystem.Media/Files/FreeSpace.cs`, `src/TagSystem.Data/Import/ImportPipeline.cs`, `InFlightSet.cs`, `CommitBatcher.cs`, `ImportServices.cs`, `DiskFull.cs`, `NearMatchIndex.cs`
- Test: `tests/TagSystem.Data.Tests/ImportPipelineTests.cs`, `CommitBatcherTests.cs`, `NearMatchIndexTests.cs`, `tests/TagSystem.Data.Tests/PipelineFixture.cs`

**Interfaces:**
- Consumes: everything from Tasks 2–12.
- Produces (Core):
  - `enum ImportOutcomeKind { Imported, AlreadyInLibrary, SamePixels, OriginalExists, HeldForReview, Skipped, Failed }`
  - `enum OriginalAction { None, Recycled, KeptNoRecycleBin }`
  - `sealed record ImportOutcome(ImportOutcomeKind Kind, long? FileId = null, string? Reason = null, OriginalAction Original = OriginalAction.None)`
  - `sealed record ImportRequest(string SourcePath, string ArrivalName, bool DeleteOriginal)`
  - `enum RecycleResult { Recycled, NoRecycleBin, Failed }`; `interface IRecycleBin { RecycleResult TryRecycle(string path); bool CanRecycleVolume(string path); }`
  - Crash points (spec §9.2, plan stress-test): `interface ICrashPoints { void Hit(string point); }`, `sealed class NoCrashPoints` (`Instance`, does nothing), `sealed class SimulatedCrashException(string point) : Exception(point)`, `static class CrashPoint` with constants `ImportAfterStage`, `ImportAfterCommit`, `ImportAfterRename`, `ReviewImportAfterCommit`, `TrashAfterDb`, `RestoreAfterDb`, `PurgeAfterCommit`. Every write path calls `session.Crash.Hit(…)` between its steps; when the hook throws, the code skips its `finally` cleanup, as a real crash would. `LibrarySession.Crash` (internal, Task 5 file) defaults to `NoCrashPoints.Instance`.
  - `interface IFreeSpace { long AvailableBytes(string directory); }` (Media: `FreeSpace` — Windows `GetDiskFreeSpaceExW` via `[LibraryImport]`, works for drive letters and UNC; other OSes `new DriveInfo(Path.GetPathRoot(dir)!).AvailableFreeSpace`).
- Produces (Data):
  - `sealed record ImportServices(IStagingCopier Copier, IFileTypeSniffer Sniffer, IMediaAnalyzer Analyzer, IMarkOfTheWeb Motw, IRecycleBin RecycleBin, IFreeSpace FreeSpace)`
  - `static class DiskFull { const long ReserveBytes = 256 MiB; bool Is(Exception e); }` — true for `IOException` with HResult `0x80070070` (ERROR_DISK_FULL), `0x80070027` (ERROR_HANDLE_DISK_FULL) or `28` (ENOSPC on Linux), and for `SqliteException` with `SqliteErrorCode == 13` (SQLITE_FULL).
  - `sealed class InFlightSet<TKey> where TKey : notnull` with `bool TryClaim(TKey key, out Task waitFor)` and `void Release(TKey key)`.
  - `sealed class CommitBatcher(WriteQueue writer, int maxItems = 64, int maxDelayMs = 200) : IAsyncDisposable` with `Task<T> CommitAsync<T>(Func<SqliteConnection, SqliteTransaction, T> work)` — items share one transaction; each runs inside its own `SAVEPOINT`, so a failing item rolls back alone and only its task faults.
  - `sealed class NearMatchIndex(SqliteDatabase db, IClock clock, long idleDropMs = 300_000)` with `IDisposable Lease()` (held for one import; starts loading the index in the background), `Task<HammingIndex> GetAsync()`, `void IfLoaded(Action<HammingIndex> mutate)` (applied now if loaded, queued and replayed if loading, skipped if unloaded since the DB is the truth), `bool DropIfIdle()` (drops the index when no lease is held and it was unused for `idleDropMs`; M1b calls it from a one-minute timer), `bool IsLoaded` (plan stress-test: the index costs no idle RAM).
  - `sealed class ImportPipeline(LibrarySession session, ImportServices services, NearMatchIndex nearMatch, IReadOnlySet<string> quarantinedPaths)` with `Task<ImportOutcome> ImportAsync(ImportRequest req, CancellationToken ct)` and `JobHandler AsJobHandler()` (deserializes `ImportJobPayload` with `JobJson.Default.ImportJobPayload` and returns the outcome kind as the job outcome string).

**Algorithm** (`ImportAsync`), mirroring spec §5:
0. Free space (spec §9.1): if `FreeSpace.AvailableBytes(layout.FilesRoot)` < source size + `DiskFull.ReserveBytes`, or `AvailableBytes(layout.LibraryRoot)` < `ReserveBytes`, throw `PauseQueueException("disk_full")` before copying. The 256 MB reserve keeps SQLite and Windows working.
1. Under `Io` gate: `Copier.CopyAndHashAsync(source, layout.StagingTempPath(Guid.NewGuid()))`.
2. `type = Sniffer.Sniff(head)`; `ext = ExtensionPolicy.ForStorage(type?.Ext, arrivalName)`; `mime = type?.Mime ?? "application/octet-stream"`.
3. Loop: `if (!shaFlight.TryClaim(sha, out wait)) { await wait; continue; }` — after the other job finishes, the known-hash lookup sees its result.
4. Move the temp file to `layout.StagedPath(sha, ext)` (if that exists, delete the temp; same bytes) — ST-M1-1.
5. Already held: a row in `import_review` with this SHA-256 (`ImportReviewRepository.HeldStagedName`) → `HeldForReview("already_held")`; that row and its staged file stay, and this staged copy is deleted if its name differs. Known SHA-256: `InLibrary`/`SamePixels` → add arrival name to `FileId`, delete staged → `AlreadyInLibrary`/`SamePixels`. `Replaced` → delete staged → `OriginalExists(ReplacedByFileId)`. `Deleted && DoNotReimport` → review row `previously_deleted` → `HeldForReview`. `Ignored` → delete staged → `Skipped("ignored")`.
6. Images (`type.Kind == Image`): if the staged path is in `quarantinedPaths` → `DecodeState.Quarantined`, no hashes; else under `Cpu` gate `Analyzer.AnalyzeImageAsync(stagedPath, type.Ext, limits)`.
7. Pixel hash present: claim it in `pixelFlight` (same wait-and-retry loop); `known(pixel)` is `InLibrary` → upsert sha256 + md5 as `SamePixels` → its file, add name, delete staged → `SamePixels`.
8. pHash present and not low-detail: `index = await nearMatch.GetAsync()` (the lease taken at the start of `ImportAsync` began loading it while the file was copied); `index.FindNearest(phash, settings.NearMatchDistance)` hit → review row `near_match` (match file id or match sha) → `HeldForReview`. Then (hit or not) `index.Add(phash, new PHashRef(null, sha))` so later twins in the batch see it. If the import later fails or turns out to be a duplicate, that hash-only entry is removed again.
9. `CommitBatcher.CommitAsync`: insert `files`, `file_names`, upsert `known_hashes` (sha256 with pHash, md5, pixel) as `InLibrary`. A constraint failure (code 19) → treat as a duplicate: re-run step 5. Then `MoveAtomic(staged, layout.StoredPath(sha, ext))`; `nearMatch.IfLoaded(i => i.Promote(sha, id))`.
10. Delete original when requested and the outcome is `Imported`, `AlreadyInLibrary`, `SamePixels` or `HeldForReview`: `RecycleBin.TryRecycle(source)` → `Recycled` or `KeptNoRecycleBin` (`Failed` also keeps it).
11. `finally`: release claims; delete the `.part` temp if it still exists. `PauseQueueException` propagates; any exception for which `DiskFull.Is` is true becomes `PauseQueueException("disk_full")` (the staged file is kept, so the resumed job finds it); any other exception → `Failed(message)` (staged file is left for the library check).

**Acceptance Criteria:**
- New PNG → `Imported`; file at `StoredPath`; rows in `files`, `file_names`, three `known_hashes`.
- Same bytes again (other name) → `AlreadyInLibrary`, second name added, no second file.
- Same pixels, different bytes (PNG re-saved with a text chunk) → `SamePixels`; newcomer's SHA-256 recorded as `same_pixels`.
- Resized JPEG of an imported photo-like image → `HeldForReview` with distance ≤ 8, bytes in `.staging/<sha>.jpg`.
- A flat image near another flat image → `Imported` (low-detail skip).
- 10 parallel imports of the same file → exactly one `Imported`, nine `AlreadyInLibrary`, no `Failed` (ST-M1-2).
- Two near-twins (original + resized copy) imported in parallel → one `Imported`, one `HeldForReview`.
- `.exe` arrival → stored as `.bin`; `motw_zone` recorded when the fake MOTW reader returns 3.
- The same bytes as a held item (near match or previously deleted) → `HeldForReview` with Reason `already_held`; still one review row, one staged file, and the held item's near-match entry stays in the index.
- A resumed import job (`Attempts > 0`) whose original is gone → job outcome `Skipped` (original_removed); a never-started job with a missing source → outcome `Failed`.
- An SVG arrival → `Imported` with mime `image/svg+xml`, ext `svg`, no pHash and no pixel hash (rendering is M1b, spec §7.6); nothing is passed to the image analyzer.
- DeleteOriginal with a fake bin: recycled for `Imported`, kept and reported for a bin that returns `NoRecycleBin`, never touched for `Skipped`.
- Disk full (spec §9.1): with `FakeFreeSpace` below size + 256 MB, `ImportAsync` throws `PauseQueueException` and nothing is staged; a copier that throws `IOException(HResult 0x80070070)` → `PauseQueueException`, no `.part` left; through `JobScheduler` the job ends `Queued` and type `import` is paused.
- `NearMatchIndex`: after an import it is loaded; `DropIfIdle()` is false right away and true after the fake clock moves 5 minutes; `GetAsync()` then reloads it from the DB with the same entry count; a held newcomer is still in the reloaded index.
- `CommitBatcher`: one failing item among 10 faults only that item; all others committed in a single transaction (assert one `WriteQueue` call via a counter).

- [ ] **Step 1: Write `PipelineFixture`** (`tests/TagSystem.Data.Tests/PipelineFixture.cs`): creates a `LibrarySession` in a `TempDir`, real `StagingCopier`, `FileTypeSniffer`, `MediaAnalyzer(new DecodeMemoryGate(), new QuarantineMarkers(layout))`, a `FakeMotw` (returns a configurable zone), a `FakeRecycleBin` (records paths; configurable `RecycleResult`), creates a `NearMatchIndex`, and exposes `Pipeline`, `NearMatch`, `Session`, `Bin`, `Motw`, `Src(string name)` (a source folder path) and `Count(string sql)`. Image helpers reuse NetVips generation (`Photoish` from Task 10; copy the method into the fixture).

```csharp
// tests/TagSystem.Data.Tests/PipelineFixture.cs
using NetVips;
using TagSystem.Core.Files;
using TagSystem.Core.Import;
using TagSystem.Data.Import;
using TagSystem.Data.Library;
using TagSystem.Data.Maintenance;
using TagSystem.Data.Sql;
using TagSystem.Media.Files;
using TagSystem.Media.Imaging;

namespace TagSystem.Data.Tests;

public sealed class FakeMotw : IMarkOfTheWeb { public int? Zone { get; set; } public int? ReadZone(string path) => Zone; }

public sealed class FakeRecycleBin : IRecycleBin
{
    public RecycleResult Result { get; set; } = RecycleResult.Recycled;
    public List<string> Recycled { get; } = [];
    public RecycleResult TryRecycle(string path)
    {
        if (Result == RecycleResult.Recycled) { Recycled.Add(path); File.Delete(path); }
        return Result;
    }
    public bool CanRecycleVolume(string path) => Result == RecycleResult.Recycled;
}

public sealed class FakeFreeSpace : IFreeSpace { public long Bytes { get; set; } = long.MaxValue; public long AvailableBytes(string directory) => Bytes; }

public sealed class FullDiskCopier : IStagingCopier
{
    public Task<StagedCopy> CopyAndHashAsync(string sourcePath, string tempPath, CancellationToken ct) =>
        throw new IOException("There is not enough space on the disk.", unchecked((int)0x80070070));
}

public sealed class PipelineFixture : IAsyncDisposable
{
    private readonly TempDir _tmp = new();
    public FakeFreeSpace Space { get; } = new();
    public LibrarySession Session { get; private set; } = null!;
    public ImportPipeline Pipeline { get; private set; } = null!;
    public FakeRecycleBin Bin { get; } = new();
    public FakeMotw Motw { get; } = new();
    public NearMatchIndex NearMatch { get; private set; } = null!;
    public string SrcDir => Path.Combine(_tmp.Path, "src");

    public static async Task<PipelineFixture> CreateAsync(IStagingCopier? copier = null)
    {
        var f = new PipelineFixture();
        Directory.CreateDirectory(f.SrcDir);
        f.Session = await LibrarySession.CreateAsync(Path.Combine(f._tmp.Path, "lib"), new FakeClock(1_000), new FileStore());
        var services = new ImportServices(copier ?? new StagingCopier(f.Session.Files), new FileTypeSniffer(),
            new MediaAnalyzer(new DecodeMemoryGate(), new QuarantineMarkers(f.Session.Layout)), f.Motw, f.Bin, f.Space);
        f.NearMatch = new NearMatchIndex(f.Session.Db, f.Session.Clock);
        f.Pipeline = new ImportPipeline(f.Session, services, f.NearMatch, new HashSet<string>());
        return f;
    }

    public string Src(string name) => Path.Combine(SrcDir, name);

    public long Count(string sql)
    {
        using var c = Session.Db.OpenReader();
        return (long)c.Cmd(sql).ExecuteScalar()!;
    }

    public Task<ImportOutcome> Import(string path, bool deleteOriginal = false) =>
        Pipeline.ImportAsync(new ImportRequest(path, Path.GetFileName(path), deleteOriginal), default);

    public static Image Photoish(int w, int h, int seed)
    {
        VipsSetup.EnsureInitialized();
        using var noise = Image.Gaussnoise(w, h, sigma: 40, mean: 128, seed: seed);
        using var blurred = noise.Gaussblur(6);
        using var grad = Image.Xyz(w, h).ExtractBand(0).Linear(200.0 / w, 20);
        using var mix = blurred.Add(grad).Linear(0.5, 0);
        using var grey = mix.Cast(Enums.BandFormat.Uchar);
        return grey.Bandjoin(grey, grey).Copy(interpretation: Enums.Interpretation.Srgb);
    }

    public async ValueTask DisposeAsync()
    {
        await Pipeline.DisposeAsync();
        await Session.DisposeAsync();
        _tmp.Dispose();
    }
}
```

- [ ] **Step 2: Write the failing tests**

```csharp
// tests/TagSystem.Data.Tests/ImportPipelineTests.cs
using NetVips;
using TagSystem.Core.Files;
using TagSystem.Core.Import;
using TagSystem.Core.Jobs;
using TagSystem.Data.Repositories;
using TagSystem.Data.Sql;

namespace TagSystem.Data.Tests;

public class ImportPipelineTests
{
    [Fact]
    public async Task Imports_then_recognizes_bytes_and_pixels()
    {
        await using var f = await PipelineFixture.CreateAsync();
        using var img = PipelineFixture.Photoish(120, 80, 1);
        img.WriteToFile(f.Src("a.png"));
        var first = await f.Import(f.Src("a.png"));
        Assert.Equal(ImportOutcomeKind.Imported, first.Kind);
        Assert.Equal(1, f.Count("SELECT count(*) FROM files"));
        Assert.Equal(3, f.Count("SELECT count(*) FROM known_hashes"));

        File.Copy(f.Src("a.png"), f.Src("renamed.png"));
        var again = await f.Import(f.Src("renamed.png"));
        Assert.Equal(ImportOutcomeKind.AlreadyInLibrary, again.Kind);
        Assert.Equal(2, f.Count("SELECT count(*) FROM file_names"));

        using (var copy = img.Copy())
        {
            copy.Set("vips-test-comment", "different bytes");
            copy.Pngsave(f.Src("resaved.png"), compression: 1);   // other compression → other bytes, same pixels
        }

        var same = await f.Import(f.Src("resaved.png"));
        Assert.Equal(ImportOutcomeKind.SamePixels, same.Kind);
        Assert.Equal(first.FileId, same.FileId);
        Assert.Equal(1, f.Count("SELECT count(*) FROM known_hashes WHERE status='same_pixels' AND algo='sha256'"));
    }

    [Fact]
    public async Task Near_match_is_held_low_detail_is_not()
    {
        await using var f = await PipelineFixture.CreateAsync();
        using var img = PipelineFixture.Photoish(400, 300, 4);
        img.WriteToFile(f.Src("orig.png"));
        await f.Import(f.Src("orig.png"));
        using (var half = img.Resize(0.5)) half.Jpegsave(f.Src("small.jpg"), q: 75);
        var held = await f.Import(f.Src("small.jpg"));
        Assert.Equal(ImportOutcomeKind.HeldForReview, held.Kind);
        Assert.Equal(1, f.Count("SELECT count(*) FROM import_review WHERE kind='near_match' AND distance <= 8"));
        Assert.Single(Directory.GetFiles(f.Session.Layout.StagingDir, "*.jpg"));

        using var flat1 = Image.Black(64, 64, bands: 3).Linear(1, 200).Cast(Enums.BandFormat.Uchar);
        using var flat2 = Image.Black(64, 64, bands: 3).Linear(1, 205).Cast(Enums.BandFormat.Uchar);
        flat1.WriteToFile(f.Src("f1.png")); flat2.WriteToFile(f.Src("f2.png"));
        Assert.Equal(ImportOutcomeKind.Imported, (await f.Import(f.Src("f1.png"))).Kind);
        Assert.Equal(ImportOutcomeKind.Imported, (await f.Import(f.Src("f2.png"))).Kind);
    }

    [Fact]
    public async Task Parallel_duplicates_resolve_cleanly()
    {
        await using var f = await PipelineFixture.CreateAsync();
        using var img = PipelineFixture.Photoish(200, 150, 7);
        img.WriteToFile(f.Src("x.png"));
        var paths = Enumerable.Range(0, 10).Select(i => { var p = f.Src($"x{i}.png"); File.Copy(f.Src("x.png"), p); return p; }).ToList();
        var outcomes = await Task.WhenAll(paths.Select(p => Task.Run(() => f.Import(p))));
        Assert.Equal(1, outcomes.Count(o => o.Kind == ImportOutcomeKind.Imported));
        Assert.Equal(9, outcomes.Count(o => o.Kind == ImportOutcomeKind.AlreadyInLibrary));

        using (var half = img.Resize(0.5)) half.Jpegsave(f.Src("twin.jpg"), q: 80);
        using var img2 = PipelineFixture.Photoish(200, 150, 8);
        img2.WriteToFile(f.Src("y.png"));
        using (var half2 = img2.Resize(0.5)) half2.Jpegsave(f.Src("ytwin.jpg"), q: 80);
        var pair = await Task.WhenAll(Task.Run(() => f.Import(f.Src("y.png"))), Task.Run(() => f.Import(f.Src("ytwin.jpg"))));
        Assert.Single(pair, o => o.Kind == ImportOutcomeKind.Imported);
        Assert.Single(pair, o => o.Kind == ImportOutcomeKind.HeldForReview);
    }

    [Fact]
    public async Task Executables_are_stored_as_bin_with_motw()
    {
        await using var f = await PipelineFixture.CreateAsync();
        await File.WriteAllBytesAsync(f.Src("tool.exe"), [0x4D, 0x5A, 0x90, 0, 3, 0, 0, 0]);
        f.Motw.Zone = 3;
        var o = await f.Import(f.Src("tool.exe"));
        Assert.Equal(ImportOutcomeKind.Imported, o.Kind);
        Assert.Equal(1, f.Count("SELECT count(*) FROM files WHERE ext='bin' AND motw_zone=3"));
        Assert.Single(Directory.GetFiles(f.Session.Layout.FilesRoot, "*.bin", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task Delete_original_only_when_safe()
    {
        await using var f = await PipelineFixture.CreateAsync();
        await File.WriteAllTextAsync(f.Src("a.txt"), "hello");
        var o = await f.Import(f.Src("a.txt"), deleteOriginal: true);
        Assert.Equal(OriginalAction.Recycled, o.Original);
        Assert.False(File.Exists(f.Src("a.txt")));

        f.Bin.Result = RecycleResult.NoRecycleBin;
        await File.WriteAllTextAsync(f.Src("b.txt"), "world");
        var k = await f.Import(f.Src("b.txt"), deleteOriginal: true);
        Assert.Equal(OriginalAction.KeptNoRecycleBin, k.Original);
        Assert.True(File.Exists(f.Src("b.txt")));
    }

    [Fact]
    public async Task Importing_a_held_file_again_keeps_one_review_row()
    {
        await using var f = await PipelineFixture.CreateAsync();
        using var img = PipelineFixture.Photoish(400, 300, 5);
        img.WriteToFile(f.Src("orig.png"));
        await f.Import(f.Src("orig.png"));
        using (var half = img.Resize(0.5)) half.Jpegsave(f.Src("small.jpg"), q: 75);
        Assert.Equal(ImportOutcomeKind.HeldForReview, (await f.Import(f.Src("small.jpg"))).Kind);
        var entries = (await f.NearMatch.GetAsync()).Count;

        File.Copy(f.Src("small.jpg"), f.Src("small again.jpg"));
        var again = await f.Import(f.Src("small again.jpg"));
        Assert.Equal(ImportOutcomeKind.HeldForReview, again.Kind);
        Assert.Equal("already_held", again.Reason);
        Assert.Equal(1, f.Count("SELECT count(*) FROM import_review"));
        Assert.Single(Directory.GetFiles(f.Session.Layout.StagingDir, "*.jpg"));
        Assert.Equal(entries, (await f.NearMatch.GetAsync()).Count);   // the held item's entry was not removed

        await File.WriteAllTextAsync(f.Src("old.txt"), "deleted before");
        var sha = System.Security.Cryptography.SHA256.HashData(await File.ReadAllBytesAsync(f.Src("old.txt")));
        await f.Session.Db.Writer.RunAsync((c, tx) =>
        {
            KnownHashesRepository.Upsert(c, tx, new KnownHash(HashAlgo.Sha256, sha, KnownHashStatus.Deleted, null, null, null, true), 1);
            return 0;
        });
        Assert.Equal(ImportOutcomeKind.HeldForReview, (await f.Import(f.Src("old.txt"))).Kind);
        Assert.Equal("already_held", (await f.Import(f.Src("old.txt"))).Reason);
        Assert.Equal(1, f.Count("SELECT count(*) FROM import_review WHERE kind='previously_deleted'"));
    }

    [Fact]
    public async Task A_resumed_job_whose_original_is_gone_is_skipped()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var store = new JobStore(f.Session.Db, f.Session.Clock);
        var payload = System.Text.Json.JsonSerializer.Serialize(new ImportJobPayload(f.Src("gone.txt"), "gone.txt", true), JobJson.Default.ImportJobPayload);
        var interrupted = await store.AddAsync("import", payload, 0, null);
        await store.SetStateAsync(interrupted, JobState.Running);        // the app stopped while this job ran

        await using var jobs = new JobScheduler(store, 1);
        jobs.Register("import", f.Pipeline.AsJobHandler());
        await jobs.ResumeAsync();
        await jobs.WhenIdleAsync();
        var fresh = await jobs.EnqueueAsync("import", payload);          // never started: a missing source is a failure
        await jobs.WhenIdleAsync();

        using var c = f.Session.Db.OpenReader();
        string Outcome(long id) => (string)c.Cmd("SELECT outcome FROM jobs WHERE id=$id").P("$id", id).ExecuteScalar()!;
        Assert.Equal("Skipped", Outcome(interrupted));
        Assert.Equal("Failed", Outcome(fresh));
    }

    [Fact]
    public async Task Low_free_space_pauses_before_copying()
    {
        await using var f = await PipelineFixture.CreateAsync();
        await File.WriteAllTextAsync(f.Src("a.txt"), "hello");
        f.Space.Bytes = 100L * 1024 * 1024;                       // below the 256 MB reserve
        var e = await Assert.ThrowsAsync<PauseQueueException>(() => f.Import(f.Src("a.txt")));
        Assert.Equal("disk_full", e.Reason);
        Assert.Empty(Directory.GetFiles(f.Session.Layout.StagingDir));
    }

    [Fact]
    public async Task Disk_full_while_copying_pauses_the_import_queue()
    {
        await using var f = await PipelineFixture.CreateAsync(new FullDiskCopier());
        await File.WriteAllTextAsync(f.Src("a.txt"), "hello");
        await Assert.ThrowsAsync<PauseQueueException>(() => f.Import(f.Src("a.txt")));
        Assert.Empty(Directory.GetFiles(f.Session.Layout.StagingDir, "*.part"));

        var store = new JobStore(f.Session.Db, f.Session.Clock);
        await using var jobs = new JobScheduler(store, 1);
        jobs.Register("import", f.Pipeline.AsJobHandler());
        var payload = System.Text.Json.JsonSerializer.Serialize(new ImportJobPayload(f.Src("a.txt"), "a.txt", false), JobJson.Default.ImportJobPayload);
        var id = await jobs.EnqueueAsync("import", payload);
        await jobs.WhenIdleAsync();
        Assert.True(jobs.IsPaused("import"));
        Assert.Equal(JobState.Queued, (await store.LoadUnfinishedAsync()).Single(j => j.Id == id).State);
    }
}
```

```csharp
// tests/TagSystem.Data.Tests/CommitBatcherTests.cs
using TagSystem.Data.Import;
using TagSystem.Data.Sql;

namespace TagSystem.Data.Tests;

public class CommitBatcherTests
{
    [Fact]
    public async Task A_failing_item_rolls_back_alone()
    {
        using var tmp = new TempDir();
        await using var db = new SqliteDatabase(tmp.File("b.db"));
        await db.Writer.RunAsync((c, tx) => c.Cmd("CREATE TABLE t(x INTEGER UNIQUE)", tx).ExecuteNonQuery());
        await using var batcher = new CommitBatcher(db.Writer, maxItems: 64, maxDelayMs: 50);
        var tasks = Enumerable.Range(0, 10).Select(i => batcher.CommitAsync((c, tx) =>
            c.Cmd("INSERT INTO t VALUES($x)", tx).P("$x", i == 3 ? 2 : i).ExecuteNonQuery())).ToList();   // item 3 duplicates item 2
        await Assert.ThrowsAnyAsync<Exception>(() => tasks[3]);
        await Task.WhenAll(tasks.Where((_, i) => i != 3));
        Assert.Equal(1, batcher.TransactionsForTests);
        Assert.Equal(9L, await db.Writer.RunAsync((c, tx) => (long)c.Cmd("SELECT count(*) FROM t", tx).ExecuteScalar()!));
    }
}
```

- [ ] **Step 3: Run** → FAIL.

- [ ] **Step 4: Implement.**

```csharp
// src/TagSystem.Core/Import/ImportOutcome.cs
namespace TagSystem.Core.Import;

public enum ImportOutcomeKind { Imported, AlreadyInLibrary, SamePixels, OriginalExists, HeldForReview, Skipped, Failed }

public enum OriginalAction { None, Recycled, KeptNoRecycleBin }

public sealed record ImportOutcome(ImportOutcomeKind Kind, long? FileId = null, string? Reason = null, OriginalAction Original = OriginalAction.None);

public sealed record ImportRequest(string SourcePath, string ArrivalName, bool DeleteOriginal);
```

```csharp
// src/TagSystem.Core/Files/IRecycleBin.cs
namespace TagSystem.Core.Files;

public enum RecycleResult { Recycled, NoRecycleBin, Failed }

/// <summary>Sends a user's original to the Recycle Bin, never deleting it permanently (ST-M1-3).</summary>
public interface IRecycleBin
{
    RecycleResult TryRecycle(string path);
    bool CanRecycleVolume(string path);
}
```

```csharp
// src/TagSystem.Data/Import/InFlightSet.cs
using System.Collections.Concurrent;

namespace TagSystem.Data.Import;

/// <summary>Hashes currently being imported (ST-M1-2). A second claimant waits for the first to finish.</summary>
public sealed class InFlightSet<TKey> where TKey : notnull
{
    private readonly ConcurrentDictionary<TKey, TaskCompletionSource> _map = new();

    public bool TryClaim(TKey key, out Task waitFor)
    {
        var mine = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var existing = _map.GetOrAdd(key, mine);
        waitFor = existing.Task;
        return ReferenceEquals(existing, mine);
    }

    public void Release(TKey key)
    {
        if (_map.TryRemove(key, out var tcs)) tcs.TrySetResult();
    }
}
```

```csharp
// src/TagSystem.Data/Import/CommitBatcher.cs
using System.Threading.Channels;
using Microsoft.Data.Sqlite;
using TagSystem.Data.Sql;

namespace TagSystem.Data.Import;

/// <summary>Groups commits (up to N items or T ms) into one transaction; each item has its own savepoint (spec §5 step 7).</summary>
public sealed class CommitBatcher : IAsyncDisposable
{
    private readonly WriteQueue _writer;
    private readonly int _maxItems, _maxDelayMs;
    private readonly Channel<Action<SqliteConnection, SqliteTransaction>> _channel = Channel.CreateUnbounded<Action<SqliteConnection, SqliteTransaction>>();
    private readonly Task _loop;
    private int _transactions;

    public CommitBatcher(WriteQueue writer, int maxItems = 64, int maxDelayMs = 200)
    {
        _writer = writer;
        _maxItems = maxItems;
        _maxDelayMs = maxDelayMs;
        _loop = Task.Run(LoopAsync);
    }

    internal int TransactionsForTests => _transactions;

    public Task<T> CommitAsync<T>(Func<SqliteConnection, SqliteTransaction, T> work)
    {
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        _channel.Writer.TryWrite((c, tx) =>
        {
            c.Cmd("SAVEPOINT item", tx).ExecuteNonQuery();
            try
            {
                var r = work(c, tx);
                c.Cmd("RELEASE item", tx).ExecuteNonQuery();
                PendingResults.Value!.Add(() => tcs.TrySetResult(r));
            }
            catch (Exception e)
            {
                c.Cmd("ROLLBACK TO item; RELEASE item;", tx).ExecuteNonQuery();
                tcs.TrySetException(e);
            }
        });
        return tcs.Task;
    }

    // Results are published only after the outer transaction commits.
    private static readonly ThreadLocal<List<Action>?> PendingResults = new(() => null);

    private async Task LoopAsync()
    {
        var reader = _channel.Reader;
        while (await reader.WaitToReadAsync())
        {
            var batch = new List<Action<SqliteConnection, SqliteTransaction>>();
            var deadline = Task.Delay(_maxDelayMs);
            while (batch.Count < _maxItems)
            {
                if (reader.TryRead(out var item)) { batch.Add(item); continue; }
                var more = reader.WaitToReadAsync().AsTask();
                if (await Task.WhenAny(more, deadline) == deadline || !await more) break;
            }

            var published = await _writer.RunAsync((c, tx) =>
            {
                PendingResults.Value = [];
                foreach (var item in batch) item(c, tx);
                var list = PendingResults.Value;
                PendingResults.Value = null;
                return list;
            });
            Interlocked.Increment(ref _transactions);
            foreach (var publish in published) publish();
        }
    }

    public async ValueTask DisposeAsync()
    {
        _channel.Writer.TryComplete();
        await _loop;
    }
}
```

If the outer transaction itself fails (disk full), `RunAsync` throws; wrap the `await _writer.RunAsync` in `try/catch` and fault every item's task with that exception (track the `TaskCompletionSource`s alongside the actions: store `(Action<…> Run, Action<Exception> Fail)` pairs instead of bare actions). Write the test `Outer_failure_faults_every_item` by closing the DB file's directory permissions — or simpler, by making one item call `c.Cmd("SELECT RAISE(FAIL,'x')")` outside a savepoint is not possible; instead inject `Func<Exception?> FailOuterForTests`.

```csharp
// src/TagSystem.Data/Import/ImportServices.cs
using TagSystem.Core.Files;
using TagSystem.Core.Import;

namespace TagSystem.Data.Import;

public sealed record ImportServices(IStagingCopier Copier, IFileTypeSniffer Sniffer, IMediaAnalyzer Analyzer, IMarkOfTheWeb Motw, IRecycleBin RecycleBin, IFreeSpace FreeSpace);
```

```csharp
// src/TagSystem.Core/Files/CrashPoints.cs
namespace TagSystem.Core.Files;

/// <summary>Named points between write steps where tests simulate a crash (spec §9.2).</summary>
public interface ICrashPoints
{
    void Hit(string point);
}

public sealed class NoCrashPoints : ICrashPoints
{
    public static readonly NoCrashPoints Instance = new();

    public void Hit(string point)
    {
    }
}

public sealed class SimulatedCrashException(string point) : Exception(point)
{
    public string Point { get; } = point;
}

public static class CrashPoint
{
    public const string ImportAfterStage = "import.after-stage";
    public const string ImportAfterCommit = "import.after-commit";
    public const string ImportAfterRename = "import.after-rename";
    public const string ReviewImportAfterCommit = "review.import-after-commit";
    public const string TrashAfterDb = "trash.after-db";
    public const string RestoreAfterDb = "restore.after-db";
    public const string PurgeAfterCommit = "purge.after-commit";
}
```

```csharp
// src/TagSystem.Core/Files/IFreeSpace.cs
namespace TagSystem.Core.Files;

public interface IFreeSpace
{
    long AvailableBytes(string directory);
}
```

```csharp
// src/TagSystem.Media/Files/FreeSpace.cs
using System.Runtime.InteropServices;
using TagSystem.Core.Files;

namespace TagSystem.Media.Files;

/// <summary>Free bytes available to the user on the volume holding <c>directory</c> (spec §9.1).</summary>
public sealed partial class FreeSpace : IFreeSpace
{
    public long AvailableBytes(string directory)
    {
        if (OperatingSystem.IsWindows())
        {
            return GetDiskFreeSpaceExW(directory, out var free, out _, out _) ? (long)free : long.MaxValue;
        }

        return new DriveInfo(Path.GetPathRoot(Path.GetFullPath(directory))!).AvailableFreeSpace;
    }

    [LibraryImport("kernel32.dll", EntryPoint = "GetDiskFreeSpaceExW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetDiskFreeSpaceExW(string directory, out ulong freeToCaller, out ulong total, out ulong totalFree);
}
```

```csharp
// src/TagSystem.Data/Import/DiskFull.cs
using Microsoft.Data.Sqlite;

namespace TagSystem.Data.Import;

/// <summary>Recognises "the disk is full" across Windows, Linux and SQLite (spec §9.1).</summary>
public static class DiskFull
{
    public const long ReserveBytes = 256L * 1024 * 1024;

    public static bool Is(Exception e) => e switch
    {
        SqliteException s => s.SqliteErrorCode == 13,                                   // SQLITE_FULL
        IOException io => io.HResult is unchecked((int)0x80070070) or unchecked((int)0x80070027) or 28,
        _ => false,
    };
}
```

```csharp
// src/TagSystem.Data/Import/NearMatchIndex.cs
using TagSystem.Core.Hashing;
using TagSystem.Core.Time;
using TagSystem.Data.Repositories;
using TagSystem.Data.Sql;

namespace TagSystem.Data.Import;

/// <summary>
/// Owns the near-match index only while imports need it (plan stress-test: no idle RAM). A lease starts a background
/// load; mutations made while unloaded are skipped (the DB is the truth), while loading they are replayed afterwards.
/// </summary>
public sealed class NearMatchIndex(SqliteDatabase db, IClock clock, long idleDropMs = 300_000)
{
    private readonly object _lock = new();
    private readonly List<Action<HammingIndex>> _pending = [];
    private Task<HammingIndex>? _loading;
    private HammingIndex? _loaded;
    private int _active;
    private long _lastUseMs;

    public bool IsLoaded { get { lock (_lock) return _loaded is not null; } }

    public IDisposable Lease()
    {
        lock (_lock)
        {
            _active++;
            _lastUseMs = clock.NowMs;
            _ = StartLoadLocked();
        }

        return new LeaseHandle(this);
    }

    public Task<HammingIndex> GetAsync()
    {
        lock (_lock)
        {
            _lastUseMs = clock.NowMs;
            return StartLoadLocked();
        }
    }

    public void IfLoaded(Action<HammingIndex> mutate)
    {
        lock (_lock)
        {
            if (_loaded is not null) mutate(_loaded);
            else if (_loading is not null) _pending.Add(mutate);
        }
    }

    public bool DropIfIdle()
    {
        lock (_lock)
        {
            if (_loaded is null || _active > 0 || clock.NowMs - _lastUseMs < idleDropMs) return false;
            _loaded = null;
            _loading = null;
            return true;
        }
    }

    private Task<HammingIndex> StartLoadLocked()
    {
        if (_loaded is not null) return Task.FromResult(_loaded);
        if (_loading is { IsFaulted: true }) _loading = null;               // retry after a failed load
        return _loading ??= Task.Run(Load);
    }

    private HammingIndex Load()
    {
        using var c = db.OpenReader();
        var n = (long)c.Cmd("SELECT (SELECT count(*) FROM known_hashes WHERE algo='sha256' AND phash IS NOT NULL) + (SELECT count(*) FROM import_review WHERE phash IS NOT NULL)").ExecuteScalar()!;
        var index = new HammingIndex((int)Math.Min(n + 1024, int.MaxValue));
        foreach (var (ph, r) in KnownHashesRepository.LoadPHashes(c)) index.Add(ph, r);
        lock (_lock)
        {
            foreach (var m in _pending) m(index);
            _pending.Clear();
            _loaded = index;
        }

        return index;
    }

    private void Release()
    {
        lock (_lock)
        {
            _active--;
            _lastUseMs = clock.NowMs;
        }
    }

    private sealed class LeaseHandle(NearMatchIndex owner) : IDisposable
    {
        private int _done;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _done, 1) == 0) owner.Release();
        }
    }
}
```

```csharp
// tests/TagSystem.Data.Tests/NearMatchIndexTests.cs
using TagSystem.Core.Import;

namespace TagSystem.Data.Tests;

public class NearMatchIndexTests
{
    [Fact]
    public async Task Loads_for_imports_drops_when_idle_and_reloads_held_items()
    {
        await using var f = await PipelineFixture.CreateAsync();
        using (var a = PipelineFixture.Photoish(512, 384, 1)) a.WriteToFile(f.Src("a.png"));
        using (var a = PipelineFixture.Photoish(512, 384, 1))
        using (var half = a.Resize(0.5)) half.WriteToFile(f.Src("b.jpg"), new NetVips.VOption { { "Q", 75 } });
        Assert.Equal(ImportOutcomeKind.Imported, (await f.Import(f.Src("a.png"))).Kind);
        Assert.Equal(ImportOutcomeKind.HeldForReview, (await f.Import(f.Src("b.jpg"))).Kind);

        Assert.True(f.NearMatch.IsLoaded);
        Assert.False(f.NearMatch.DropIfIdle());
        ((FakeClock)f.Session.Clock).NowMs += 300_000;
        Assert.True(f.NearMatch.DropIfIdle());
        Assert.False(f.NearMatch.IsLoaded);

        var index = await f.NearMatch.GetAsync();
        Assert.Equal(2, index.Count);                    // the stored file and the held newcomer
    }
}
```

```csharp
// src/TagSystem.Data/Import/ImportPipeline.cs
using Microsoft.Data.Sqlite;
using TagSystem.Core.Files;
using TagSystem.Core.Hashing;
using TagSystem.Core.Import;
using TagSystem.Core.Jobs;
using TagSystem.Core.Library;
using TagSystem.Data.Library;
using TagSystem.Data.Repositories;
using TagSystem.Data.Sql;

namespace TagSystem.Data.Import;

/// <summary>Spec §5: copy+hash → known? → sniff → analyze → same pixels? → near-match? → commit → rename → recycle.</summary>
public sealed class ImportPipeline : IAsyncDisposable
{
    private readonly LibrarySession _s;
    private readonly ImportServices _svc;
    private readonly NearMatchIndex _near;
    private readonly IReadOnlySet<string> _quarantined;
    private readonly InFlightSet<Hash256> _shaFlight = new(), _pixelFlight = new();
    private readonly SemaphoreSlim _io = new(2), _cpu = new(Environment.ProcessorCount);
    private readonly CommitBatcher _batcher;

    public ImportPipeline(LibrarySession session, ImportServices services, NearMatchIndex nearMatch, IReadOnlySet<string> quarantinedPaths)
    {
        _s = session;
        _svc = services;
        _near = nearMatch;
        _quarantined = quarantinedPaths;
        _batcher = new CommitBatcher(session.Db.Writer);
    }

    public JobHandler AsJobHandler() => async (job, _, ct) =>
    {
        var p = System.Text.Json.JsonSerializer.Deserialize(job.Payload, JobJson.Default.ImportJobPayload)
                ?? throw new InvalidOperationException("Bad import payload.");
        // original_removed: an interrupted job whose original is gone most likely finished before the app stopped
        // (recycling the original is its last step), so it is skipped instead of failing.
        if (job.Attempts > 0 && !_s.Files.Exists(p.SourcePath)) return ImportOutcomeKind.Skipped.ToString();
        var o = await ImportAsync(new ImportRequest(p.SourcePath, p.ArrivalName, p.DeleteOriginal), ct);
        return o.Kind.ToString();
    };

    public async Task<ImportOutcome> ImportAsync(ImportRequest req, CancellationToken ct)
    {
        var layout = _s.Layout;
        var temp = layout.StagingTempPath(Guid.NewGuid());
        Hash256? claimedSha = null, claimedPixel = null, sideEntry = null;
        var crashed = false;
        using var lease = _near.Lease();
        try
        {
            var size = new FileInfo(req.SourcePath).Length;
            if (_svc.FreeSpace.AvailableBytes(layout.FilesRoot) < size + DiskFull.ReserveBytes
                || _svc.FreeSpace.AvailableBytes(layout.LibraryRoot) < DiskFull.ReserveBytes)
            {
                throw new PauseQueueException("disk_full");
            }

            StagedCopy copy;
            await _io.WaitAsync(ct);
            try { copy = await _svc.Copier.CopyAndHashAsync(req.SourcePath, temp, ct); }
            finally { _io.Release(); }

            var type = _svc.Sniffer.Sniff(copy.Head);
            var ext = ExtensionPolicy.ForStorage(type?.Ext, req.ArrivalName);
            var mime = type?.Mime ?? "application/octet-stream";

            while (!_shaFlight.TryClaim(copy.Sha256, out var wait)) await wait.WaitAsync(ct);
            claimedSha = copy.Sha256;

            var staged = layout.StagedPath(copy.Sha256, ext);
            if (_s.Files.Exists(staged)) _s.Files.Delete(temp);
            else _s.Files.MoveAtomic(temp, staged);
            _s.Crash.Hit(CrashPoint.ImportAfterStage);

            var early = await ResolveAsync(copy.Sha256, req, staged, copy, mime, ext);
            if (early is not null) return await WithOriginal(early, req);

            var analysis = new ImageAnalysis(null, null, null, null, null, null, false, DecodeState.Ok);
            if (type?.Kind == MediaKind.Image)
            {
                if (_quarantined.Contains(staged))
                {
                    analysis = analysis with { State = DecodeState.Quarantined };
                }
                else
                {
                    await _cpu.WaitAsync(ct);
                    try
                    {
                        var st = _s.Settings;
                        analysis = await _svc.Analyzer.AnalyzeImageAsync(staged, type!.Ext, new AnalysisLimits(st.PixelLimit, st.AnimationWorkCap, st.LowDetailFloor), ct);
                    }
                    finally { _cpu.Release(); }
                }
            }
            else if (type is null)
            {
                analysis = analysis with { State = DecodeState.Unsupported };
            }

            var newFile = new NewFile(copy.Sha256, copy.Md5, ext, copy.Size, mime, analysis.Width, analysis.Height, null, analysis.FrameCount,
                null, analysis.PHash, analysis.PixelHash, analysis.PixelHashDecoder, analysis.State,
                _s.Files.Stat(staged)?.LastWriteMs ?? _s.Clock.NowMs, _svc.Motw.ReadZone(req.SourcePath));

            if (analysis.PixelHash is { } px)
            {
                while (!_pixelFlight.TryClaim(px, out var wait)) await wait.WaitAsync(ct);
                claimedPixel = px;
                var samePixels = await SamePixelsAsync(newFile, req, staged);
                if (samePixels is not null) return await WithOriginal(samePixels, req);
            }

            if (analysis.PHash is { } ph && !analysis.LowDetail)
            {
                var index = await _near.GetAsync();
                var hit = index.FindNearest(ph, _s.Settings.NearMatchDistance);
                index.Add(ph, new PHashRef(null, copy.Sha256));
                sideEntry = copy.Sha256;
                if (hit is { } h)
                {
                    await _batcher.CommitAsync((c, tx) => ImportReviewRepository.Add(c, tx,
                        new ReviewItem(0, "near_match", Path.GetFileName(staged), newFile, req.ArrivalName, req.SourcePath,
                            h.Ref.FileId, h.Ref.Sha256?.ToArray(), h.Distance), _s.Clock.NowMs));
                    sideEntry = null;                                   // held: the entry stays
                    return await WithOriginal(new ImportOutcome(ImportOutcomeKind.HeldForReview, h.Ref.FileId), req);
                }
            }
            else if (analysis.PHash is { } lowPh)
            {
                _near.IfLoaded(i => i.Add(lowPh, new PHashRef(null, copy.Sha256)));
                sideEntry = copy.Sha256;
            }

            long id;
            try
            {
                id = await _batcher.CommitAsync((c, tx) => CommitNew(c, tx, newFile, req.ArrivalName));
            }
            catch (SqliteException e) when (e.SqliteErrorCode == 19)
            {
                if (sideEntry is { } dupSide) { _near.IfLoaded(i => i.Remove(dupSide)); sideEntry = null; }
                var dup = await ResolveAsync(copy.Sha256, req, staged, copy, mime, ext);
                return await WithOriginal(dup ?? new ImportOutcome(ImportOutcomeKind.Failed, Reason: e.Message), req);
            }

            _s.Crash.Hit(CrashPoint.ImportAfterCommit);
            _s.Files.MoveAtomic(staged, layout.StoredPath(copy.Sha256, ext));
            _s.Crash.Hit(CrashPoint.ImportAfterRename);
            if (sideEntry is { } committed) { _near.IfLoaded(i => i.Promote(committed, id)); sideEntry = null; }

            return await WithOriginal(new ImportOutcome(ImportOutcomeKind.Imported, id), req);
        }
        catch (OperationCanceledException) { throw; }
        catch (PauseQueueException) { throw; }
        catch (SimulatedCrashException) { crashed = true; throw; }
        catch (Exception e) when (DiskFull.Is(e))
        {
            throw new PauseQueueException("disk_full");
        }
        catch (Exception e)
        {
            if (sideEntry is { } failed) _near.IfLoaded(i => i.Remove(failed));
            return new ImportOutcome(ImportOutcomeKind.Failed, Reason: e.Message);
        }
        finally
        {
            if (!crashed)   // a simulated crash leaves everything as a real one would
            {
                if (claimedPixel is { } p) _pixelFlight.Release(p);
                if (claimedSha is { } s) _shaFlight.Release(s);
                if (_s.Files.Exists(temp)) _s.Files.Delete(temp);
            }
        }
    }

    /// <summary>Step 5: decisions driven by a SHA-256 the library already knows. Returns the outcome when the import ends here, else null.</summary>
    private async Task<ImportOutcome?> ResolveAsync(Hash256 sha, ImportRequest req, string staged, StagedCopy copy, string mime, string ext)
    {
        string? heldName;
        KnownHash? k;
        using (var c = _s.Db.OpenReader())
        {
            heldName = ImportReviewRepository.HeldStagedName(c, null, sha.ToArray());
            k = KnownHashesRepository.Get(c, null, HashAlgo.Sha256, sha.ToArray());
        }

        if (heldName is not null)
        {
            // Already waiting in Import review: that row and its staged bytes stay as they are.
            // A copy staged under another extension (unknown type, other arrival name) is not needed.
            if (!string.Equals(heldName, Path.GetFileName(staged), StringComparison.OrdinalIgnoreCase)) _s.Files.Delete(staged);
            return new ImportOutcome(ImportOutcomeKind.HeldForReview, Reason: "already_held");
        }

        if (k is null) return null;
        var now = _s.Clock.NowMs;
        switch (k.Status)
        {
            case KnownHashStatus.InLibrary or KnownHashStatus.SamePixels when k.FileId is long fid:
                await _s.Db.Writer.RunAsync((c, tx) => { FileNamesRepository.Add(c, tx, fid, req.ArrivalName, "import", now); return 0; });
                _s.Files.Delete(staged);
                return new ImportOutcome(k.Status == KnownHashStatus.InLibrary ? ImportOutcomeKind.AlreadyInLibrary : ImportOutcomeKind.SamePixels, fid);
            case KnownHashStatus.Replaced:
                _s.Files.Delete(staged);
                return new ImportOutcome(ImportOutcomeKind.OriginalExists, k.ReplacedByFileId);
            case KnownHashStatus.Deleted when k.DoNotReimport:
                var nf = new NewFile(sha, copy.Md5, ext, copy.Size, mime, null, null, null, null, null, k.PHash, null, null, DecodeState.Ok, 0, null);
                await _s.Db.Writer.RunAsync((c, tx) => ImportReviewRepository.Add(c, tx,
                    new ReviewItem(0, "previously_deleted", Path.GetFileName(staged), nf, req.ArrivalName, req.SourcePath, null, sha.ToArray(), 0), now));
                return new ImportOutcome(ImportOutcomeKind.HeldForReview);
            case KnownHashStatus.Ignored:
                _s.Files.Delete(staged);
                return new ImportOutcome(ImportOutcomeKind.Skipped, Reason: "ignored");
            default:
                return null;   // deleted without do-not-reimport: import it again
        }
    }

    private async Task<ImportOutcome?> SamePixelsAsync(NewFile f, ImportRequest req, string staged)
    {
        KnownHash? k;
        using (var c = _s.Db.OpenReader()) k = KnownHashesRepository.Get(c, null, HashAlgo.Pixel, f.PixelHash!.Value.ToArray());
        if (k is not { Status: KnownHashStatus.InLibrary, FileId: long target }) return null;
        var now = _s.Clock.NowMs;
        await _batcher.CommitAsync((c, tx) =>
        {
            KnownHashesRepository.Upsert(c, tx, new KnownHash(HashAlgo.Sha256, f.Sha256.ToArray(), KnownHashStatus.SamePixels, target, null, f.PHash, false), now);
            KnownHashesRepository.Upsert(c, tx, new KnownHash(HashAlgo.Md5, f.Md5.ToArray(), KnownHashStatus.SamePixels, target, null, null, false), now);
            FileNamesRepository.Add(c, tx, target, req.ArrivalName, "import", now);
            return 0;
        });
        _s.Files.Delete(staged);
        return new ImportOutcome(ImportOutcomeKind.SamePixels, target);
    }

    private long CommitNew(SqliteConnection c, SqliteTransaction tx, NewFile f, string arrivalName)
    {
        var now = _s.Clock.NowMs;
        var id = FilesRepository.Insert(c, tx, f, now);
        FileNamesRepository.Add(c, tx, id, arrivalName, "import", now);
        KnownHashesRepository.Upsert(c, tx, new KnownHash(HashAlgo.Sha256, f.Sha256.ToArray(), KnownHashStatus.InLibrary, id, null, f.PHash, false), now);
        KnownHashesRepository.Upsert(c, tx, new KnownHash(HashAlgo.Md5, f.Md5.ToArray(), KnownHashStatus.InLibrary, id, null, null, false), now);
        if (f.PixelHash is { } px)
            KnownHashesRepository.Upsert(c, tx, new KnownHash(HashAlgo.Pixel, px.ToArray(), KnownHashStatus.InLibrary, id, null, null, false), now);
        return id;
    }

    private Task<ImportOutcome> WithOriginal(ImportOutcome o, ImportRequest req)
    {
        if (!req.DeleteOriginal || o.Kind is not (ImportOutcomeKind.Imported or ImportOutcomeKind.AlreadyInLibrary
                or ImportOutcomeKind.SamePixels or ImportOutcomeKind.HeldForReview))
            return Task.FromResult(o);
        var r = _svc.RecycleBin.TryRecycle(req.SourcePath);
        return Task.FromResult(o with { Original = r == RecycleResult.Recycled ? OriginalAction.Recycled : OriginalAction.KeptNoRecycleBin });
    }

    public ValueTask DisposeAsync() => _batcher.DisposeAsync();
}
```

Notes for the implementer:
- `ResolveAsync` awaits the writer; shipping code never blocks on a task (no `.GetAwaiter().GetResult()`).
- A file already waiting in Import review keeps its first arrival name; the second name is not recorded (one name per review row). "Import anyway" in M1b records that first name.
- The quarantine set holds **staged paths**; `QuarantineMarkers` keys are the paths `MediaAnalyzer` decoded, which are the staged paths, so they match after a restart.

- [ ] **Step 5: Run** `dotnet test tests/TagSystem.Data.Tests` → PASS. **Step 6: Commit.**

---

### Task 14: Import review actions and the Recycle Bin (spec §5, ST-M1-3)

**Files:**
- Create: `src/TagSystem.Data/Import/ImportReviewActions.cs`, `src/TagSystem.Media/Platform/RecycleBin.Windows.cs`, `RecycleBin.Unsupported.cs`, `RecycleBinFactory.cs`
- Test: `tests/TagSystem.Data.Tests/ImportReviewActionsTests.cs`, `tests/TagSystem.Media.Tests/RecycleBinTests.cs`

**Interfaces:**
- Produces:
  - `sealed class ImportReviewActions(LibrarySession session, NearMatchIndex nearMatch)` with `Task<ImportOutcome> ImportAnywayAsync(long reviewId)` (commits the staged bytes as a new file exactly like pipeline step 9, renames into the store, deletes the review row, promotes the index entry with `nearMatch.IfLoaded(i => i.Promote(sha, id))`) and `Task SkipAsync(long reviewId)` (deletes the staged file, upserts the SHA-256 as `Ignored`, removes it from the index, deletes the row).
  - `static class RecycleBinFactory { IRecycleBin Create(); }` → `WindowsRecycleBin` on Windows, else `UnsupportedRecycleBin` (always `NoRecycleBin`, so originals are kept on Linux dev machines).
  - `WindowsRecycleBin : IRecycleBin` — `CanRecycleVolume(path)` = `SHQueryRecycleBinW(root)` succeeds; `TryRecycle(path)`: if `!CanRecycleVolume` → `NoRecycleBin`; else on a dedicated STA thread: `IFileOperation` with flags `FOF_NO_UI | FOF_ALLOWUNDO | FOFX_RECYCLEONDELETE | FOFX_EARLYFAILURE`, one item per operation, and an `IFileOperationProgressSink` whose `PreDeleteItem` returns `HRESULT_FROM_WIN32(ERROR_CANCELLED)` when `dwFlags` lacks `TSF_DELETE_RECYCLE_IF_POSSIBLE (0x80)`. Microsoft's docs do not promise that `FOFX_RECYCLEONDELETE` fails rather than deletes, so the sink is the guard: a cancelled operation → `NoRecycleBin`; `PostDeleteItem` with a null `psiNewlyCreated` is treated as an unexpected permanent delete and logged as an error (it should never happen).

**Acceptance Criteria:**
- Import anyway → `Imported`; review row gone; file in store; index entry has the new file id.
- Skip → staged file gone; `known_hashes` SHA-256 is `ignored`; importing the same bytes again → `Skipped("ignored")`.
- Linux: `RecycleBinFactory.Create().TryRecycle(x)` returns `NoRecycleBin` and `x` still exists.
- Windows CI: a temp file is recycled (gone from disk, `Recycled`); the same file reached through `\\localhost\C$\…` (no Recycle Bin on UNC paths) → `NoRecycleBin` and still exists. Test skips with `Assert.SkipUnless(OperatingSystem.IsWindows(), …)` elsewhere.

- [ ] **Step 1: Write the failing tests**

```csharp
// tests/TagSystem.Data.Tests/ImportReviewActionsTests.cs
using TagSystem.Core.Import;
using TagSystem.Data.Import;
using TagSystem.Data.Repositories;

namespace TagSystem.Data.Tests;

public class ImportReviewActionsTests
{
    private static async Task<(PipelineFixture F, long ReviewId)> HeldAsync()
    {
        var f = await PipelineFixture.CreateAsync();
        using var img = PipelineFixture.Photoish(400, 300, 11);
        img.WriteToFile(f.Src("orig.png"));
        await f.Import(f.Src("orig.png"));
        using (var half = img.Resize(0.5)) half.Jpegsave(f.Src("small.jpg"), q: 75);
        Assert.Equal(ImportOutcomeKind.HeldForReview, (await f.Import(f.Src("small.jpg"))).Kind);
        using var c = f.Session.Db.OpenReader();
        return (f, ImportReviewRepository.List(c).Single().Id);
    }

    [Fact]
    public async Task Import_anyway_commits_the_staged_file()
    {
        var (f, id) = await HeldAsync();
        await using var _ = f;
        var o = await new ImportReviewActions(f.Session, f.NearMatch).ImportAnywayAsync(id);
        Assert.Equal(ImportOutcomeKind.Imported, o.Kind);
        Assert.Equal(0, f.Count("SELECT count(*) FROM import_review"));
        Assert.Equal(2, f.Count("SELECT count(*) FROM files"));
        Assert.Empty(Directory.GetFiles(f.Session.Layout.StagingDir));
    }

    [Fact]
    public async Task Skip_remembers_the_hash_as_ignored()
    {
        var (f, id) = await HeldAsync();
        await using var _ = f;
        await new ImportReviewActions(f.Session, f.NearMatch).SkipAsync(id);
        Assert.Equal(1, f.Count("SELECT count(*) FROM known_hashes WHERE status='ignored'"));
        File.Copy(f.Src("small.jpg"), f.Src("again.jpg"));
        Assert.Equal(ImportOutcomeKind.Skipped, (await f.Import(f.Src("again.jpg"))).Kind);
    }
}
```

```csharp
// tests/TagSystem.Media.Tests/RecycleBinTests.cs
using TagSystem.Core.Files;
using TagSystem.Media.Platform;

namespace TagSystem.Media.Tests;

public sealed class RecycleBinTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("ts-bin-").FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    [Fact]
    public void Non_windows_never_deletes()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Linux/macOS behaviour");
        var p = Path.Combine(_dir, "a.txt"); File.WriteAllText(p, "x");
        Assert.Equal(RecycleResult.NoRecycleBin, RecycleBinFactory.Create().TryRecycle(p));
        Assert.True(File.Exists(p));
    }

    [Fact]
    public void Windows_recycles_local_files_and_keeps_unc_files()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows only");
        var bin = RecycleBinFactory.Create();
        var local = Path.Combine(_dir, "local.txt"); File.WriteAllText(local, "x");
        Assert.Equal(RecycleResult.Recycled, bin.TryRecycle(local));
        Assert.False(File.Exists(local));

        var kept = Path.Combine(_dir, "kept.txt"); File.WriteAllText(kept, "y");
        var full = Path.GetFullPath(kept);
        var unc = $@"\\localhost\{full[0]}$\{full[3..]}";
        Assert.Equal(RecycleResult.NoRecycleBin, bin.TryRecycle(unc));
        Assert.True(File.Exists(kept));
    }
}
```

- [ ] **Step 2: Run** → FAIL.

- [ ] **Step 3: Implement `ImportReviewActions`.**

```csharp
// src/TagSystem.Data/Import/ImportReviewActions.cs
using TagSystem.Core.Hashing;
using TagSystem.Core.Import;
using TagSystem.Data.Library;
using TagSystem.Data.Repositories;

namespace TagSystem.Data.Import;

public sealed class ImportReviewActions(LibrarySession session, NearMatchIndex nearMatch)
{
    public async Task<ImportOutcome> ImportAnywayAsync(long reviewId)
    {
        ReviewItem item;
        using (var c = session.Db.OpenReader()) item = ImportReviewRepository.Get(c, null, reviewId) ?? throw new KeyNotFoundException();
        var staged = Path.Combine(session.Layout.StagingDir, item.StagedName);
        var f = item.File with { DiskMtime = session.Files.Stat(staged)?.LastWriteMs ?? session.Clock.NowMs };
        var now = session.Clock.NowMs;
        var id = await session.Db.Writer.RunAsync((c, tx) =>
        {
            var newId = FilesRepository.Insert(c, tx, f, now);
            FileNamesRepository.Add(c, tx, newId, item.ArrivalName, "import", now);
            KnownHashesRepository.Upsert(c, tx, new KnownHash(HashAlgo.Sha256, f.Sha256.ToArray(), KnownHashStatus.InLibrary, newId, null, f.PHash, false), now);
            KnownHashesRepository.Upsert(c, tx, new KnownHash(HashAlgo.Md5, f.Md5.ToArray(), KnownHashStatus.InLibrary, newId, null, null, false), now);
            if (f.PixelHash is { } px)
                KnownHashesRepository.Upsert(c, tx, new KnownHash(HashAlgo.Pixel, px.ToArray(), KnownHashStatus.InLibrary, newId, null, null, false), now);
            ImportReviewRepository.Delete(c, tx, reviewId);
            return newId;
        });
        session.Crash.Hit(CrashPoint.ReviewImportAfterCommit);
        session.Files.MoveAtomic(staged, session.Layout.StoredPath(f.Sha256, f.Ext));
        nearMatch.IfLoaded(i => i.Promote(f.Sha256, id));

        return new ImportOutcome(ImportOutcomeKind.Imported, id);
    }

    public async Task SkipAsync(long reviewId)
    {
        ReviewItem item;
        using (var c = session.Db.OpenReader()) item = ImportReviewRepository.Get(c, null, reviewId) ?? throw new KeyNotFoundException();
        var now = session.Clock.NowMs;
        await session.Db.Writer.RunAsync((c, tx) =>
        {
            KnownHashesRepository.Upsert(c, tx, new KnownHash(HashAlgo.Sha256, item.File.Sha256.ToArray(), KnownHashStatus.Ignored, null, null, item.File.PHash, false), now);
            ImportReviewRepository.Delete(c, tx, reviewId);
            return 0;
        });
        var staged = Path.Combine(session.Layout.StagingDir, item.StagedName);
        if (session.Files.Exists(staged)) session.Files.Delete(staged);
        nearMatch.IfLoaded(i => i.Remove(item.File.Sha256));
    }
}
```

(DB first, then the file: if the app dies between, the library check deletes the now-unreferenced staged file.)

- [ ] **Step 4: Implement the Recycle Bin.**

```csharp
// src/TagSystem.Media/Platform/RecycleBinFactory.cs
using TagSystem.Core.Files;

namespace TagSystem.Media.Platform;

public static class RecycleBinFactory
{
    public static IRecycleBin Create() => OperatingSystem.IsWindows() ? new WindowsRecycleBin() : new UnsupportedRecycleBin();
}

public sealed class UnsupportedRecycleBin : IRecycleBin
{
    public RecycleResult TryRecycle(string path) => RecycleResult.NoRecycleBin;
    public bool CanRecycleVolume(string path) => false;
}
```

```csharp
// src/TagSystem.Media/Platform/RecycleBin.Windows.cs
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using System.Runtime.Versioning;
using TagSystem.Core.Files;

namespace TagSystem.Media.Platform;

[SupportedOSPlatform("windows")]
public sealed partial class WindowsRecycleBin : IRecycleBin
{
    private const uint FOF_NO_UI = 0x0614, FOF_ALLOWUNDO = 0x40, FOFX_RECYCLEONDELETE = 0x00080000, FOFX_EARLYFAILURE = 0x00100000;
    private const uint TSF_DELETE_RECYCLE_IF_POSSIBLE = 0x80;
    private const int HR_CANCELLED = unchecked((int)0x800704C7);
    private static readonly Guid ClsidFileOperation = new("3ad05575-8857-4850-9277-11b85bdb8e09");
    private static readonly Guid IidFileOperation = new("947aab5f-0a5c-4c13-b4d6-4bf7836fc9f8");
    private static readonly Guid IidShellItem = new("43826d1e-e718-42ee-bc55-a1e261c37bfe");

    public bool CanRecycleVolume(string path)
    {
        var root = Path.GetPathRoot(Path.GetFullPath(path));
        if (string.IsNullOrEmpty(root) || root.StartsWith(@"\\", StringComparison.Ordinal)) return false;
        var info = new SHQUERYRBINFO { cbSize = Marshal.SizeOf<SHQUERYRBINFO>() };
        return SHQueryRecycleBinW(root, ref info) == 0;
    }

    public RecycleResult TryRecycle(string path)
    {
        if (!CanRecycleVolume(path)) return RecycleResult.NoRecycleBin;
        var result = RecycleResult.Failed;
        var t = new Thread(() => result = RecycleOnSta(Path.GetFullPath(path)));
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();
        return result;
    }

    private static RecycleResult RecycleOnSta(string path)
    {
        var cw = new StrategyBasedComWrappers();
        if (CoCreateInstance(ClsidFileOperation, 0, 1 /* CLSCTX_INPROC_SERVER */, IidFileOperation, out var opPtr) != 0) return RecycleResult.Failed;
        var op = (IFileOperation)cw.GetOrCreateObjectForComInstance(opPtr, CreateObjectFlags.None);
        Marshal.Release(opPtr);
        if (SHCreateItemFromParsingName(path, 0, IidShellItem, out var item) != 0) return RecycleResult.Failed;
        try
        {
            var sink = new GuardSink();
            op.SetOperationFlags(FOF_NO_UI | FOF_ALLOWUNDO | FOFX_RECYCLEONDELETE | FOFX_EARLYFAILURE);
            op.Advise(sink, out var cookie);
            op.DeleteItem(item, 0);
            var hr = op.PerformOperations();
            op.Unadvise(cookie);
            if (sink.WouldNuke) return RecycleResult.NoRecycleBin;
            return hr == 0 && sink.Recycled ? RecycleResult.Recycled : RecycleResult.Failed;
        }
        finally
        {
            Marshal.Release(item);
        }
    }

    [GeneratedComClass]
    private sealed partial class GuardSink : IFileOperationProgressSink
    {
        public bool WouldNuke { get; private set; }
        public bool Recycled { get; private set; }
        public int PreDeleteItem(uint dwFlags, nint psiItem)
        {
            if ((dwFlags & TSF_DELETE_RECYCLE_IF_POSSIBLE) == 0) { WouldNuke = true; return HR_CANCELLED; }
            return 0;
        }
        public int PostDeleteItem(uint dwFlags, nint psiItem, int hrDelete, nint psiNewlyCreated)
        {
            Recycled = hrDelete == 0 && psiNewlyCreated != 0;
            return 0;
        }
        public int StartOperations() => 0;
        public int FinishOperations(int hrResult) => 0;
        public int PreRenameItem(uint f, nint i, string n) => 0;
        public int PostRenameItem(uint f, nint i, string n, int hr, nint c) => 0;
        public int PreMoveItem(uint f, nint i, nint d, string n) => 0;
        public int PostMoveItem(uint f, nint i, nint d, string n, int hr, nint c) => 0;
        public int PreCopyItem(uint f, nint i, nint d, string n) => 0;
        public int PostCopyItem(uint f, nint i, nint d, string n, int hr, nint c) => 0;
        public int PreNewItem(uint f, nint d, string n) => 0;
        public int PostNewItem(uint f, nint d, string n, string t, uint a, int hr, nint c) => 0;
        public int UpdateProgress(uint total, uint soFar) => 0;
        public int ResetTimer() => 0;
        public int PauseTimer() => 0;
        public int ResumeTimer() => 0;
    }

    [GeneratedComInterface(StringMarshalling = StringMarshalling.Utf16)]
    [Guid("04b0f1a7-9490-44bc-96e1-4296a31252e2")]
    internal partial interface IFileOperationProgressSink
    {
        [PreserveSig] int StartOperations();
        [PreserveSig] int FinishOperations(int hrResult);
        [PreserveSig] int PreRenameItem(uint dwFlags, nint psiItem, string pszNewName);
        [PreserveSig] int PostRenameItem(uint dwFlags, nint psiItem, string pszNewName, int hrRename, nint psiNewlyCreated);
        [PreserveSig] int PreMoveItem(uint dwFlags, nint psiItem, nint psiDestinationFolder, string pszNewName);
        [PreserveSig] int PostMoveItem(uint dwFlags, nint psiItem, nint psiDestinationFolder, string pszNewName, int hrMove, nint psiNewlyCreated);
        [PreserveSig] int PreCopyItem(uint dwFlags, nint psiItem, nint psiDestinationFolder, string pszNewName);
        [PreserveSig] int PostCopyItem(uint dwFlags, nint psiItem, nint psiDestinationFolder, string pszNewName, int hrCopy, nint psiNewlyCreated);
        [PreserveSig] int PreDeleteItem(uint dwFlags, nint psiItem);
        [PreserveSig] int PostDeleteItem(uint dwFlags, nint psiItem, int hrDelete, nint psiNewlyCreated);
        [PreserveSig] int PreNewItem(uint dwFlags, nint psiDestinationFolder, string pszNewName);
        [PreserveSig] int PostNewItem(uint dwFlags, nint psiDestinationFolder, string pszNewName, string pszTemplateName, uint dwFileAttributes, int hrNew, nint psiNewItem);
        [PreserveSig] int UpdateProgress(uint iWorkTotal, uint iWorkSoFar);
        [PreserveSig] int ResetTimer();
        [PreserveSig] int PauseTimer();
        [PreserveSig] int ResumeTimer();
    }

    [GeneratedComInterface(StringMarshalling = StringMarshalling.Utf16)]
    [Guid("947aab5f-0a5c-4c13-b4d6-4bf7836fc9f8")]
    internal partial interface IFileOperation
    {
        void Advise(IFileOperationProgressSink pfops, out uint pdwCookie);
        void Unadvise(uint dwCookie);
        void SetOperationFlags(uint dwOperationFlags);
        void SetProgressMessage(string pszMessage);
        void SetProgressDialog(nint popd);
        void SetProperties(nint pproparray);
        void SetOwnerWindow(nint hwndOwner);
        void ApplyPropertiesToItem(nint psiItem);
        void ApplyPropertiesToItems(nint punkItems);
        void RenameItem(nint psiItem, string pszNewName, nint pfopsItem);
        void RenameItems(nint pUnkItems, string pszNewName);
        void MoveItem(nint psiItem, nint psiDestinationFolder, string pszNewName, nint pfopsItem);
        void MoveItems(nint punkItems, nint psiDestinationFolder);
        void CopyItem(nint psiItem, nint psiDestinationFolder, string pszCopyName, nint pfopsItem);
        void CopyItems(nint punkItems, nint psiDestinationFolder);
        void DeleteItem(nint psiItem, nint pfopsItem);
        void DeleteItems(nint punkItems);
        void NewItem(nint psiDestinationFolder, uint dwFileAttributes, string pszName, string pszTemplateName, nint pfopsItem);
        [PreserveSig] int PerformOperations();
        void GetAnyOperationsAborted(out int pfAnyOperationsAborted);
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct SHQUERYRBINFO { public int cbSize; public long i64Size; public long i64NumItems; }

    [LibraryImport("shell32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int SHQueryRecycleBinW(string pszRootPath, ref SHQUERYRBINFO pSHQueryRBInfo);

    [LibraryImport("shell32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int SHCreateItemFromParsingName(string pszPath, nint pbc, in Guid riid, out nint ppv);

    [LibraryImport("ole32.dll")]
    private static partial int CoCreateInstance(in Guid rclsid, nint pUnkOuter, uint dwClsContext, in Guid riid, out nint ppv);
}
```

The Windows CI job is the only place this compiles against real behaviour; if `SHQueryRecycleBinW` succeeds for a volume whose bin is disabled, the sink still prevents the permanent delete.

- [ ] **Step 5: Run** (Linux locally, Windows in CI) → PASS. **Step 6: Commit.**

- [ ] **Step 7: CI checkpoint 2 of 3:** push the session branch; the Windows job must be green (Recycle Bin and Mark of the Web tests run there) before Task 15 starts.

---

### Task 15: Trash, restore and purge (spec §8)

**Files:**
- Create: `src/TagSystem.Data/Maintenance/TrashService.cs`, `src/TagSystem.Data/Library/MaintenanceGate.cs`
- Modify: `src/TagSystem.Data/Library/LibrarySession.cs` (add `public MaintenanceGate Maintenance { get; } = new();`)
- Test: `tests/TagSystem.Data.Tests/TrashServiceTests.cs`

**Interfaces:**
- Produces:
  - `sealed class MaintenanceGate` with `IDisposable? TryEnterShared()` (trash/restore; null while a files-root move holds it exclusively), `Task<IDisposable> EnterExclusiveAsync(CancellationToken)` (Task 17), `Task<IDisposable> EnterSharedAsync(CancellationToken)` (library check slices).
  - `sealed class LibraryBusyException() : Exception("The library is busy moving its files.")`
  - `sealed class TrashService(LibrarySession session, NearMatchIndex nearMatch)` with `Task TrashAsync(long fileId)`, `Task RestoreAsync(long fileId)`, `Task<int> PurgeAsync()` (removes files trashed longer than `Settings.TrashDays`; returns the count).
- Rule (DB is the truth, files follow): trash = set status in DB, then move store → `.trash`; restore = set status in DB, then move `.trash` → store; purge = in one transaction delete the `files` row and set its `known_hashes` rows to `deleted` (`do_not_reimport` = `Settings.RememberDeleted`), then delete the file from `.trash`. The index keeps the pHash with `FileId = null`.

**Acceptance Criteria:**
- Trash moves the file and sets `status='trashed'`, `restore_status` = previous status, `trashed_at` = now; restore reverses both.
- Purge after 31 days (fake clock) removes the row and file, marks hashes `deleted` with `do_not_reimport=1`; re-importing the bytes → `HeldForReview` (`previously_deleted`).
- `TryEnterShared` returning null makes `TrashAsync` throw `LibraryBusyException`.
- A purged image still near-matches: with the index loaded, a resized copy imported after the purge is held as `near_match` with no match file id and the purged file's SHA-256 as `match_hash` (the entry was demoted, not removed).

- [ ] **Step 1: Write the failing tests**

```csharp
// tests/TagSystem.Data.Tests/TrashServiceTests.cs
using TagSystem.Core.Hashing;
using TagSystem.Core.Import;
using TagSystem.Data.Import;
using TagSystem.Data.Library;
using TagSystem.Data.Maintenance;
using TagSystem.Data.Repositories;

namespace TagSystem.Data.Tests;

public class TrashServiceTests
{
    [Fact]
    public async Task Trash_restore_purge_cycle()
    {
        await using var f = await PipelineFixture.CreateAsync();
        await File.WriteAllTextAsync(f.Src("a.txt"), "hello trash");
        var id = (await f.Import(f.Src("a.txt"))).FileId!.Value;
        var trash = new TrashService(f.Session, f.NearMatch);

        await trash.TrashAsync(id);
        Assert.Equal(1, f.Count("SELECT count(*) FROM files WHERE status='trashed' AND restore_status='inbox'"));
        Assert.Single(Directory.GetFiles(f.Session.Layout.TrashDir));

        await trash.RestoreAsync(id);
        Assert.Equal(1, f.Count("SELECT count(*) FROM files WHERE status='inbox' AND trashed_at IS NULL"));
        Assert.Empty(Directory.GetFiles(f.Session.Layout.TrashDir));

        await trash.TrashAsync(id);
        ((FakeClock)f.Session.Clock).NowMs += 31L * 24 * 3600 * 1000;
        Assert.Equal(1, await trash.PurgeAsync());
        Assert.Equal(0, f.Count("SELECT count(*) FROM files"));
        Assert.Equal(2, f.Count("SELECT count(*) FROM known_hashes WHERE status='deleted' AND do_not_reimport=1"));
        Assert.Empty(Directory.GetFiles(f.Session.Layout.TrashDir));

        await File.WriteAllTextAsync(f.Src("b.txt"), "hello trash");
        Assert.Equal(ImportOutcomeKind.HeldForReview, (await f.Import(f.Src("b.txt"))).Kind);
    }

    [Fact]
    public async Task Purged_image_still_near_matches()
    {
        await using var f = await PipelineFixture.CreateAsync();
        using var img = PipelineFixture.Photoish(400, 300, 11);
        img.WriteToFile(f.Src("p.png"));
        var id = (await f.Import(f.Src("p.png"))).FileId!.Value;   // loads the index
        var sha = Hash256.FromBytes(System.Security.Cryptography.SHA256.HashData(await File.ReadAllBytesAsync(f.Src("p.png"))));
        var trash = new TrashService(f.Session, f.NearMatch);
        await trash.TrashAsync(id);
        ((FakeClock)f.Session.Clock).NowMs += 31L * 24 * 3600 * 1000;
        Assert.Equal(1, await trash.PurgeAsync());
        Assert.True(f.NearMatch.IsLoaded);

        using (var half = img.Resize(0.5)) half.Jpegsave(f.Src("p-small.jpg"), q: 75);
        Assert.Equal(ImportOutcomeKind.HeldForReview, (await f.Import(f.Src("p-small.jpg"))).Kind);
        using var c = f.Session.Db.OpenReader();
        var item = ImportReviewRepository.List(c).Single();
        Assert.Equal("near_match", item.Kind);
        Assert.Null(item.MatchFileId);
        Assert.Equal(sha.ToArray(), item.MatchHash);
    }

    [Fact]
    public async Task Busy_library_refuses_trash()
    {
        await using var f = await PipelineFixture.CreateAsync();
        await File.WriteAllTextAsync(f.Src("a.txt"), "x");
        var id = (await f.Import(f.Src("a.txt"))).FileId!.Value;
        using var hold = await f.Session.Maintenance.EnterExclusiveAsync(default);
        var trash = new TrashService(f.Session, f.NearMatch);
        await Assert.ThrowsAsync<LibraryBusyException>(() => trash.TrashAsync(id));
    }
}
```

- [ ] **Step 2: Run** → FAIL.

- [ ] **Step 3: Implement.**

```csharp
// src/TagSystem.Data/Library/MaintenanceGate.cs
namespace TagSystem.Data.Library;

public sealed class LibraryBusyException() : Exception("The library is busy moving its files.");

/// <summary>Shared for trash/restore/check, exclusive for a files-root move (ST-M1-11).</summary>
public sealed class MaintenanceGate
{
    private readonly SemaphoreSlim _exclusive = new(1, 1);
    private int _shared;

    public IDisposable? TryEnterShared()
    {
        if (!_exclusive.Wait(0)) return null;
        Interlocked.Increment(ref _shared);
        _exclusive.Release();
        return new Releaser(() => Interlocked.Decrement(ref _shared));
    }

    public async Task<IDisposable> EnterSharedAsync(CancellationToken ct)
    {
        await _exclusive.WaitAsync(ct);
        Interlocked.Increment(ref _shared);
        _exclusive.Release();
        return new Releaser(() => Interlocked.Decrement(ref _shared));
    }

    public async Task<IDisposable> EnterExclusiveAsync(CancellationToken ct)
    {
        await _exclusive.WaitAsync(ct);
        while (Volatile.Read(ref _shared) > 0) await Task.Delay(20, ct);
        return new Releaser(() => _exclusive.Release());
    }

    private sealed class Releaser(Action release) : IDisposable
    {
        private int _done;
        public void Dispose() { if (Interlocked.Exchange(ref _done, 1) == 0) release(); }
    }
}
```

```csharp
// src/TagSystem.Data/Maintenance/TrashService.cs
using TagSystem.Core.Hashing;
using TagSystem.Core.Import;
using TagSystem.Data.Library;
using TagSystem.Data.Repositories;
using TagSystem.Data.Sql;

namespace TagSystem.Data.Maintenance;

public sealed class TrashService(LibrarySession session, NearMatchIndex nearMatch)
{
    public async Task TrashAsync(long fileId)
    {
        using var gate = session.Maintenance.TryEnterShared() ?? throw new LibraryBusyException();
        var now = session.Clock.NowMs;
        var row = await session.Db.Writer.RunAsync((c, tx) =>
        {
            var r = FilesRepository.GetById(c, tx, fileId) ?? throw new KeyNotFoundException();
            if (r.Status == "trashed") return r;
            FilesRepository.SetStatus(c, tx, fileId, "trashed", r.Status, now, now);
            return r;
        });
        session.Crash.Hit(CrashPoint.TrashAfterDb);
        var from = session.Layout.StoredPath(row.Sha256, row.Ext);
        if (session.Files.Exists(from)) session.Files.MoveAtomic(from, session.Layout.TrashPath(row.Sha256, row.Ext));
    }

    public async Task RestoreAsync(long fileId)
    {
        using var gate = session.Maintenance.TryEnterShared() ?? throw new LibraryBusyException();
        var now = session.Clock.NowMs;
        var row = await session.Db.Writer.RunAsync((c, tx) =>
        {
            var r = FilesRepository.GetById(c, tx, fileId) ?? throw new KeyNotFoundException();
            FilesRepository.SetStatus(c, tx, fileId, r.RestoreStatus ?? "inbox", null, null, now);
            return r;
        });
        session.Crash.Hit(CrashPoint.RestoreAfterDb);
        var from = session.Layout.TrashPath(row.Sha256, row.Ext);
        if (session.Files.Exists(from)) session.Files.MoveAtomic(from, session.Layout.StoredPath(row.Sha256, row.Ext));
    }

    public async Task<int> PurgeAsync()
    {
        using var gate = session.Maintenance.TryEnterShared() ?? throw new LibraryBusyException();
        var cutoff = session.Clock.NowMs - session.Settings.TrashDays * 24L * 3600 * 1000;
        var remember = session.Settings.RememberDeleted ? 1 : 0;
        var purged = await session.Db.Writer.RunAsync((c, tx) =>
        {
            var rows = new List<(long Id, Hash256 Sha, string Ext)>();
            using (var r = c.Cmd("SELECT id, sha256, ext FROM files WHERE status='trashed' AND trashed_at < $cut", tx).P("$cut", cutoff).ExecuteReader())
                while (r.Read()) rows.Add((r.GetInt64(0), Hash256.FromBytes((byte[])r.GetValue(1)), r.GetString(2)));
            foreach (var (id, _, _) in rows)
            {
                c.Cmd("UPDATE known_hashes SET status='deleted', do_not_reimport=$dn WHERE file_id=$id AND status IN ('in_library','same_pixels')", tx)
                    .P("$dn", remember).P("$id", id).ExecuteNonQuery();
                c.Cmd("DELETE FROM files WHERE id=$id", tx).P("$id", id).ExecuteNonQuery();
            }

            return rows;
        });
        session.Crash.Hit(CrashPoint.PurgeAfterCommit);
        foreach (var (id, sha, ext) in purged)
        {
            var p = session.Layout.TrashPath(sha, ext);
            if (session.Files.Exists(p)) session.Files.Delete(p);
            nearMatch.IfLoaded(i => i.Demote(id, sha));    // deleted hashes still near-match (spec §5 step 6)
        }

        return purged.Count;
    }
}
```

`same_pixels` rows point at the purged file too; marking them `deleted` keeps "you deleted this" true for every version of it.

- [ ] **Step 4: Run** → PASS. **Step 5: Commit.**

---

### Task 16: Library check, start-up repair and crash tests (spec §8, §9.2, ST-M1-1)

**Files:**
- Modify: `src/TagSystem.Data/Migrations/Library/0001_initial.sql` (append the `findings` table from spec §4; nothing has shipped, so no second migration), `src/TagSystem.Data/Import/ImportPipeline.cs` (add `AdoptStoredAsync`), `src/TagSystem.Data/TagSystem.Data.csproj` (`<InternalsVisibleTo Include="TagSystem.Data.Tests" />` if not present), `tests/TagSystem.Data.Tests/PipelineFixture.cs` (`Clock`, `ReopenAndRepairAsync`, `AssertConsistent`)
- Create: `src/TagSystem.Data/Repositories/FindingsRepository.cs`, `src/TagSystem.Data/Maintenance/LibraryCheck.cs`
- Test: `tests/TagSystem.Data.Tests/LibraryCheckTests.cs`, `tests/TagSystem.Data.Tests/CrashSafetyTests.cs`

**Interfaces:**
- Consumes: `LibrarySession` (`Layout`, `Db`, `Files`, `Clock`, `Maintenance`, `Crash`), `ImportPipeline`, `FilesRepository.GetBySha/ListShard/UpdateDiskMtime`, `KnownHashesRepository.Get`, `TrashService`, `ImportReviewActions`, `CrashPoint` constants (Task 13).
- Produces:
  - `sealed record Finding(long Id, string Kind, long? FileId, string? Path, string? Detail)`; `static class FindingsRepository` with `Add(c, tx, string kind, long? fileId, string? path, string? detail, long now)` (`INSERT OR IGNORE`), `ClearFile(c, tx, long fileId)`, `ClearKind(c, tx, string kind)`, `HashSet<long> FileIdsWithFindings(c)`, `IReadOnlyList<Finding> List(c)`.
  - `sealed record StagingRepairResult(int Finished, int Deleted, int Kept)`.
  - `sealed class LibraryCheck(LibrarySession session, ImportPipeline pipeline)` with `Task<StagingRepairResult> RepairStagingAsync()` (**runs at start-up before jobs resume**), `Task CheckShardAsync(byte shard, CancellationToken ct)`, `Task CheckTrashAsync(CancellationToken ct)`, `Task RunStartupSlicesAsync(CancellationToken ct)`, `Task VerifyAllAsync(IProgress<double> progress, CancellationToken ct)`, `IReadOnlyList<Finding> ListFindings()`, `static Task<Hash256> Sha256Async(IFileStore files, string path, CancellationToken ct)`, `internal static bool TryParseStoreName(string name, out Hash256 sha, out string ext)`.
  - `ImportPipeline.AdoptStoredAsync(string storedPath, CancellationToken ct) → Task<ImportOutcome>` — hashes the stored file, refuses it (`Failed`) when the SHA-256 is not its name, sniffs and analyzes it, commits a row for it in place (no copy, no rename); arrival name = the stored file name.

**Acceptance Criteria:**
- Hand-built states (one test each): *commit done, rename not* → `RepairStagingAsync` moves the staged file into the store; *copy done, no row, no review* → staged file and `.part` files deleted; *held review* → staged file kept; *trash DB update done, move not* → `CheckShardAsync` moves the file to `.trash`; *purge committed, delete not* → `CheckTrashAsync` deletes the orphan, while an unknown file in `.trash` becomes an `unknown_in_trash` finding; *stored file without a row* → adopted with matching hashes; *changed bytes* → `hash_mismatch`, *mtime only* → no finding and `disk_mtime` updated.
- Crash tests (spec §9.2): for each of `ImportAfterStage`, `ImportAfterCommit`, `ImportAfterRename`, `ReviewImportAfterCommit`, `TrashAfterDb`, `RestoreAfterDb`, `PurgeAfterCommit`, the real code is stopped dead at that point, the library is reopened, `RepairStagingAsync` and `RunStartupSlicesAsync` run, and `AssertConsistent` holds: every row's file is where its status says, no stored or trashed file lacks a row, staging holds only review items, and there are no findings. Re-running the interrupted import afterwards ends `Imported` or `AlreadyInLibrary` with exactly one row.
- Nothing is ever deleted except `.part` files, staged copies nobody references, and trash files whose purge already committed. Files in the files root whose names are not `<sha256>.<ext>` are left alone.

- [ ] **Step 1: Add the `findings` table** to the end of `0001_initial.sql` (spec §4 already lists it):

```sql
CREATE TABLE findings (
  id       INTEGER PRIMARY KEY,
  kind     TEXT    NOT NULL CHECK (kind IN ('missing', 'hash_mismatch', 'unknown_in_trash', 'check_failed')),
  file_id  INTEGER REFERENCES files(id) ON DELETE CASCADE,
  path     TEXT,
  detail   TEXT,
  found_at INTEGER NOT NULL
) STRICT;
CREATE UNIQUE INDEX ux_findings ON findings(kind, ifnull(file_id, -1), ifnull(path, ''));
```

Extend `MigratorTests`' table list with `findings`.

- [ ] **Step 2: Extend `PipelineFixture`** (keep everything from Task 13; add these members and build services through `BuildServices()` so a reopen can rebuild them):

```csharp
    public FakeClock Clock { get; } = new(1_000);
    private IStagingCopier? _copier;

    private ImportServices BuildServices() => new(_copier ?? new StagingCopier(Session.Files), new FileTypeSniffer(),
        new MediaAnalyzer(new DecodeMemoryGate(), new QuarantineMarkers(Session.Layout)), Motw, Bin, Space);

    /// <summary>A restart after a crash: abandon the pipeline, reopen the library, run start-up repair.</summary>
    public async Task ReopenAndRepairAsync()
    {
        var root = Session.Layout.LibraryRoot;
        await Pipeline.DisposeAsync();
        await Session.DisposeAsync();
        Session = await LibrarySession.OpenAsync(root, Clock, new FileStore());
        NearMatch = new NearMatchIndex(Session.Db, Session.Clock);
        Pipeline = new ImportPipeline(Session, BuildServices(), NearMatch, new HashSet<string>());
        var check = new LibraryCheck(Session, Pipeline);
        await check.RepairStagingAsync();
        await check.RunStartupSlicesAsync(default);
    }

    /// <summary>Every row's file is where its status says; nothing on disk lacks a row; staging holds only review items; no findings.</summary>
    public void AssertConsistent()
    {
        var layout = Session.Layout;
        var expected = new HashSet<string>(StringComparer.Ordinal);
        var review = new HashSet<string>(StringComparer.Ordinal);
        using var c = Session.Db.OpenReader();
        using (var r = c.Cmd("SELECT sha256, ext, status FROM files WHERE storage='store'").ExecuteReader())
        {
            while (r.Read())
            {
                var sha = Hash256.FromBytes((byte[])r[0]);
                var path = r.GetString(2) == "trashed" ? layout.TrashPath(sha, r.GetString(1)) : layout.StoredPath(sha, r.GetString(1));
                Assert.True(File.Exists(path), $"missing {path}");
                expected.Add(Path.GetFullPath(path));
            }
        }

        using (var r = c.Cmd("SELECT staged_name FROM import_review").ExecuteReader())
        {
            while (r.Read()) review.Add(r.GetString(0));
        }

        var staging = Path.GetFullPath(layout.StagingDir);
        foreach (var file in Directory.EnumerateFiles(layout.FilesRoot, "*", SearchOption.AllDirectories).Select(Path.GetFullPath))
        {
            if (Path.GetDirectoryName(file) == staging) Assert.Contains(Path.GetFileName(file), review);
            else Assert.Contains(file, expected);
        }

        Assert.Equal(0L, (long)c.Cmd("SELECT count(*) FROM findings").ExecuteScalar()!);
    }
```

In `CreateAsync`, use `f.Clock` instead of `new FakeClock(1_000)`, set `f._copier = copier`, and pass `f.BuildServices()` to the pipeline. Add `using TagSystem.Core.Hashing;` and `using TagSystem.Data.Maintenance;`.

- [ ] **Step 3: Write the failing hand-built tests**

```csharp
// tests/TagSystem.Data.Tests/LibraryCheckTests.cs
using System.Security.Cryptography;
using TagSystem.Core.Hashing;
using TagSystem.Core.Import;
using TagSystem.Data.Maintenance;
using TagSystem.Data.Repositories;
using TagSystem.Data.Sql;

namespace TagSystem.Data.Tests;

public class LibraryCheckTests
{
    private static FileRow Row(PipelineFixture f, long id)
    {
        using var c = f.Session.Db.OpenReader();
        return FilesRepository.GetById(c, null, id)!;
    }

    private static async Task<FileRow> ImportText(PipelineFixture f, string name, string text)
    {
        await File.WriteAllTextAsync(f.Src(name), text);
        return Row(f, (await f.Import(f.Src(name))).FileId!.Value);
    }

    [Fact]
    public async Task Interrupted_commit_is_finished_by_staging_repair()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var row = await ImportText(f, "a.txt", "content");
        var stored = f.Session.Layout.StoredPath(row.Sha256, row.Ext);
        var staged = f.Session.Layout.StagedPath(row.Sha256, row.Ext);
        File.Move(stored, staged);

        var result = await new LibraryCheck(f.Session, f.Pipeline).RepairStagingAsync();

        Assert.Equal(1, result.Finished);
        Assert.True(File.Exists(stored));
        Assert.False(File.Exists(staged));
    }

    [Fact]
    public async Task Unreferenced_staged_files_and_part_files_are_deleted()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var layout = f.Session.Layout;
        Directory.CreateDirectory(layout.StagingDir);
        var bytes = "orphan"u8.ToArray();
        var orphan = layout.StagedPath(Hash256.FromBytes(SHA256.HashData(bytes)), "txt");
        await File.WriteAllBytesAsync(orphan, bytes);
        var part = layout.StagingTempPath(Guid.NewGuid());
        await File.WriteAllTextAsync(part, "half");

        var result = await new LibraryCheck(f.Session, f.Pipeline).RepairStagingAsync();

        Assert.Equal(2, result.Deleted);
        Assert.False(File.Exists(orphan));
        Assert.False(File.Exists(part));
    }

    [Fact]
    public async Task Held_review_file_survives_repair()
    {
        await using var f = await PipelineFixture.CreateAsync();
        using (var img = PipelineFixture.Photoish(512, 384, 1)) img.WriteToFile(f.Src("a.png"));
        using (var img = PipelineFixture.Photoish(512, 384, 1))
        using (var half = img.Resize(0.5)) half.WriteToFile(f.Src("b.jpg"), new NetVips.VOption { { "Q", 75 } });
        await f.Import(f.Src("a.png"));
        Assert.Equal(ImportOutcomeKind.HeldForReview, (await f.Import(f.Src("b.jpg"))).Kind);
        var staged = Assert.Single(Directory.GetFiles(f.Session.Layout.StagingDir));

        var result = await new LibraryCheck(f.Session, f.Pipeline).RepairStagingAsync();

        Assert.Equal(1, result.Kept);
        Assert.True(File.Exists(staged));
    }

    [Fact]
    public async Task Trashed_row_with_its_file_still_in_the_store_is_moved_to_trash()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var row = await ImportText(f, "a.txt", "content");
        await f.Session.Db.Writer.RunAsync((c, tx) => { FilesRepository.SetStatus(c, tx, row.Id, "trashed", "inbox", 1, 1); return 0; });

        await new LibraryCheck(f.Session, f.Pipeline).CheckShardAsync(row.Sha256.ToArray()[0], default);

        Assert.True(File.Exists(f.Session.Layout.TrashPath(row.Sha256, row.Ext)));
        Assert.False(File.Exists(f.Session.Layout.StoredPath(row.Sha256, row.Ext)));
    }

    [Fact]
    public async Task Trash_orphans_are_deleted_after_a_committed_purge_and_reported_otherwise()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var layout = f.Session.Layout;
        Directory.CreateDirectory(layout.TrashDir);
        var purgedBytes = "purged"u8.ToArray();
        var purgedSha = Hash256.FromBytes(SHA256.HashData(purgedBytes));
        var purged = layout.TrashPath(purgedSha, "txt");
        await File.WriteAllBytesAsync(purged, purgedBytes);
        await f.Session.Db.Writer.RunAsync((c, tx) =>
        {
            KnownHashesRepository.Upsert(c, tx, new KnownHash(HashAlgo.Sha256, purgedSha.ToArray(), KnownHashStatus.Deleted, null, null, null, true), 1);
            return 0;
        });
        var unknownBytes = "unknown"u8.ToArray();
        var unknown = layout.TrashPath(Hash256.FromBytes(SHA256.HashData(unknownBytes)), "txt");
        await File.WriteAllBytesAsync(unknown, unknownBytes);
        var check = new LibraryCheck(f.Session, f.Pipeline);

        await check.CheckTrashAsync(default);

        Assert.False(File.Exists(purged));
        Assert.True(File.Exists(unknown));
        Assert.Equal("unknown_in_trash", Assert.Single(check.ListFindings()).Kind);
    }

    [Fact]
    public async Task Stored_file_without_a_row_is_adopted()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var row = await ImportText(f, "a.txt", "content");
        await f.Session.Db.Writer.RunAsync((c, tx) => c.Cmd("DELETE FROM files WHERE id=$id", tx).P("$id", row.Id).ExecuteNonQuery());

        await new LibraryCheck(f.Session, f.Pipeline).CheckShardAsync(row.Sha256.ToArray()[0], default);

        using var c = f.Session.Db.OpenReader();
        var adopted = FilesRepository.GetBySha(c, null, row.Sha256);
        Assert.NotNull(adopted);
        Assert.Equal(row.Size, adopted.Size);
        Assert.Equal(1L, f.Count("SELECT count(*) FROM file_names"));
    }

    [Fact]
    public async Task Changed_bytes_are_reported_mtime_only_is_not()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var row = await ImportText(f, "a.txt", "aaaa");
        var stored = f.Session.Layout.StoredPath(row.Sha256, row.Ext);
        var check = new LibraryCheck(f.Session, f.Pipeline);

        File.SetLastWriteTimeUtc(stored, DateTime.UtcNow.AddMinutes(5));
        await check.CheckShardAsync(row.Sha256.ToArray()[0], default);
        Assert.Empty(check.ListFindings());
        Assert.NotEqual(row.DiskMtime, Row(f, row.Id).DiskMtime);

        await File.WriteAllTextAsync(stored, "bbbb");
        await check.CheckShardAsync(row.Sha256.ToArray()[0], default);
        Assert.Equal("hash_mismatch", Assert.Single(check.ListFindings()).Kind);
    }
}
```

- [ ] **Step 4: Write the failing crash tests**

```csharp
// tests/TagSystem.Data.Tests/CrashSafetyTests.cs
using TagSystem.Core.Files;
using TagSystem.Core.Import;
using TagSystem.Data.Import;
using TagSystem.Data.Maintenance;

namespace TagSystem.Data.Tests;

/// <summary>Stops the real code dead at one point, like a power cut (spec §9.2).</summary>
public sealed class CrashAt(string point) : ICrashPoints
{
    public void Hit(string p)
    {
        if (p == point) throw new SimulatedCrashException(p);
    }
}

public class CrashSafetyTests
{
    [Theory]
    [InlineData(CrashPoint.ImportAfterStage)]
    [InlineData(CrashPoint.ImportAfterCommit)]
    [InlineData(CrashPoint.ImportAfterRename)]
    public async Task Import_crash_then_repair_loses_nothing(string point)
    {
        await using var f = await PipelineFixture.CreateAsync();
        await File.WriteAllTextAsync(f.Src("a.txt"), "content");
        f.Session.Crash = new CrashAt(point);
        await Assert.ThrowsAsync<SimulatedCrashException>(() => f.Import(f.Src("a.txt")));

        await f.ReopenAndRepairAsync();
        f.AssertConsistent();

        var again = await f.Import(f.Src("a.txt"));
        Assert.Contains(again.Kind, new[] { ImportOutcomeKind.Imported, ImportOutcomeKind.AlreadyInLibrary });
        f.AssertConsistent();
        Assert.Equal(1L, f.Count("SELECT count(*) FROM files"));
    }

    [Fact]
    public async Task Import_anyway_crash_then_repair_loses_nothing()
    {
        await using var f = await PipelineFixture.CreateAsync();
        using (var img = PipelineFixture.Photoish(512, 384, 1)) img.WriteToFile(f.Src("a.png"));
        using (var img = PipelineFixture.Photoish(512, 384, 1))
        using (var half = img.Resize(0.5)) half.WriteToFile(f.Src("b.jpg"), new NetVips.VOption { { "Q", 75 } });
        await f.Import(f.Src("a.png"));
        await f.Import(f.Src("b.jpg"));
        var reviewId = f.Count("SELECT id FROM import_review");
        f.Session.Crash = new CrashAt(CrashPoint.ReviewImportAfterCommit);
        await Assert.ThrowsAsync<SimulatedCrashException>(() => new ImportReviewActions(f.Session, f.NearMatch).ImportAnywayAsync(reviewId));

        await f.ReopenAndRepairAsync();
        f.AssertConsistent();
        Assert.Equal(2L, f.Count("SELECT count(*) FROM files"));
    }

    [Theory]
    [InlineData(CrashPoint.TrashAfterDb)]
    [InlineData(CrashPoint.RestoreAfterDb)]
    [InlineData(CrashPoint.PurgeAfterCommit)]
    public async Task Trash_crash_then_repair_loses_nothing(string point)
    {
        await using var f = await PipelineFixture.CreateAsync();
        await File.WriteAllTextAsync(f.Src("a.txt"), "content");
        var id = (await f.Import(f.Src("a.txt"))).FileId!.Value;
        var trash = new TrashService(f.Session, f.NearMatch);
        if (point != CrashPoint.TrashAfterDb) await trash.TrashAsync(id);
        if (point == CrashPoint.PurgeAfterCommit) f.Clock.NowMs += 31L * 24 * 3600 * 1000;

        f.Session.Crash = new CrashAt(point);
        Func<Task> act = point switch
        {
            CrashPoint.TrashAfterDb => () => trash.TrashAsync(id),
            CrashPoint.RestoreAfterDb => () => trash.RestoreAsync(id),
            _ => () => trash.PurgeAsync(),
        };
        await Assert.ThrowsAsync<SimulatedCrashException>(act);

        await f.ReopenAndRepairAsync();
        f.AssertConsistent();
        Assert.Equal(point == CrashPoint.PurgeAfterCommit ? 0L : 1L, f.Count("SELECT count(*) FROM files"));
    }
}
```

- [ ] **Step 5: Run** `dotnet test tests/TagSystem.Data.Tests --filter "FullyQualifiedName~LibraryCheck|FullyQualifiedName~CrashSafety"` → FAIL (types missing).

- [ ] **Step 6: Implement `FindingsRepository`**

```csharp
// src/TagSystem.Data/Repositories/FindingsRepository.cs
using Microsoft.Data.Sqlite;
using TagSystem.Data.Sql;

namespace TagSystem.Data.Repositories;

public sealed record Finding(long Id, string Kind, long? FileId, string? Path, string? Detail);

public static class FindingsRepository
{
    public static void Add(SqliteConnection c, SqliteTransaction? tx, string kind, long? fileId, string? path, string? detail, long now) =>
        c.Cmd("INSERT OR IGNORE INTO findings(kind, file_id, path, detail, found_at) VALUES($k, $f, $p, $d, $now)", tx)
            .P("$k", kind).P("$f", fileId).P("$p", path).P("$d", detail).P("$now", now).ExecuteNonQuery();

    public static void ClearFile(SqliteConnection c, SqliteTransaction? tx, long fileId) =>
        c.Cmd("DELETE FROM findings WHERE file_id=$f", tx).P("$f", fileId).ExecuteNonQuery();

    public static void ClearKind(SqliteConnection c, SqliteTransaction? tx, string kind) =>
        c.Cmd("DELETE FROM findings WHERE kind=$k", tx).P("$k", kind).ExecuteNonQuery();

    public static HashSet<long> FileIdsWithFindings(SqliteConnection c)
    {
        var ids = new HashSet<long>();
        using var r = c.Cmd("SELECT DISTINCT file_id FROM findings WHERE file_id IS NOT NULL").ExecuteReader();
        while (r.Read()) ids.Add(r.GetInt64(0));
        return ids;
    }

    public static IReadOnlyList<Finding> List(SqliteConnection c)
    {
        var list = new List<Finding>();
        using var r = c.Cmd("SELECT id, kind, file_id, path, detail FROM findings ORDER BY id").ExecuteReader();
        while (r.Read()) list.Add(new Finding(r.GetInt64(0), r.GetString(1), r.GetInt64OrNull(2), r.GetStringOrNull(3), r.GetStringOrNull(4)));
        return list;
    }
}
```

- [ ] **Step 7: Implement `LibraryCheck`**

```csharp
// src/TagSystem.Data/Maintenance/LibraryCheck.cs
using System.Security.Cryptography;
using TagSystem.Core.Files;
using TagSystem.Core.Hashing;
using TagSystem.Core.Import;
using TagSystem.Data.Import;
using TagSystem.Data.Library;
using TagSystem.Data.Repositories;
using TagSystem.Data.Sql;

namespace TagSystem.Data.Maintenance;

public sealed record StagingRepairResult(int Finished, int Deleted, int Kept);

/// <summary>Start-up repair and the library check (spec §8). Deletes only .part files, unreferenced staged copies and purged trash.</summary>
public sealed class LibraryCheck(LibrarySession session, ImportPipeline pipeline)
{
    public async Task<StagingRepairResult> RepairStagingAsync()
    {
        var layout = session.Layout;
        var files = session.Files;
        int finished = 0, deleted = 0, kept = 0;
        var review = new HashSet<string>(StringComparer.Ordinal);
        using (var c = session.Db.OpenReader())
        using (var r = c.Cmd("SELECT staged_name FROM import_review").ExecuteReader())
        {
            while (r.Read()) review.Add(r.GetString(0));
        }

        foreach (var st in files.Enumerate(layout.StagingDir).ToList())
        {
            var name = Path.GetFileName(st.Path);
            if (name.EndsWith(".part", StringComparison.Ordinal)) { files.Delete(st.Path); deleted++; continue; }
            if (review.Contains(name) || !TryParseStoreName(name, out var sha, out _)) { kept++; continue; }
            FileRow? row;
            using (var c = session.Db.OpenReader()) row = FilesRepository.GetBySha(c, null, sha);
            if (row is null) { files.Delete(st.Path); deleted++; continue; }        // its job re-copies on resume
            var target = row.Status == "trashed" ? layout.TrashPath(sha, row.Ext) : layout.StoredPath(sha, row.Ext);
            if (files.Exists(target)) { files.Delete(st.Path); deleted++; }
            else { files.MoveAtomic(st.Path, target); finished++; }
        }

        await Task.CompletedTask;
        return new StagingRepairResult(finished, deleted, kept);
    }

    public async Task CheckShardAsync(byte shard, CancellationToken ct)
    {
        using var gate = await session.Maintenance.EnterSharedAsync(ct);
        var layout = session.Layout;
        var files = session.Files;
        var onDisk = files.Enumerate(Path.Combine(layout.FilesRoot, shard.ToString("x2")))
            .ToDictionary(f => Path.GetFileName(f.Path), StringComparer.Ordinal);
        IReadOnlyList<FileRow> rows;
        HashSet<long> flagged;
        using (var c = session.Db.OpenReader())
        {
            rows = FilesRepository.ListShard(c, null, shard);
            flagged = FindingsRepository.FileIdsWithFindings(c);
        }

        foreach (var row in rows)
        {
            ct.ThrowIfCancellationRequested();
            var stored = layout.StoredPath(row.Sha256, row.Ext);
            var trashed = layout.TrashPath(row.Sha256, row.Ext);
            var inStore = onDisk.Remove($"{row.Sha256.ToHex()}.{row.Ext}", out var stat);
            if (row.Status == "trashed")
            {
                if (inStore && !files.Exists(trashed)) files.MoveAtomic(stored, trashed);   // trash interrupted after its DB update
                else if (!inStore && !files.Exists(trashed)) await AddFindingAsync("missing", row.Id, trashed, null);
                continue;
            }

            if (!inStore)
            {
                if (!files.Exists(trashed)) { await AddFindingAsync("missing", row.Id, stored, null); continue; }
                files.MoveAtomic(trashed, stored);                                         // restore interrupted after its DB update
                stat = files.Stat(stored)!.Value;
            }

            if (stat.Size != row.Size || stat.LastWriteMs != row.DiskMtime)
            {
                var actual = await Sha256Async(files, stored, ct);
                if (actual != row.Sha256) { await AddFindingAsync("hash_mismatch", row.Id, stored, actual.ToHex()); continue; }
                await session.Db.Writer.RunAsync((c, tx) => { FilesRepository.UpdateDiskMtime(c, tx, row.Id, stat.LastWriteMs); return 0; }, ct);
            }

            if (flagged.Contains(row.Id))
                await session.Db.Writer.RunAsync((c, tx) => { FindingsRepository.ClearFile(c, tx, row.Id); return 0; }, ct);
        }

        foreach (var (name, st) in onDisk)
        {
            if (!TryParseStoreName(name, out _, out _)) continue;                          // not ours: leave it
            var adopted = await pipeline.AdoptStoredAsync(st.Path, ct);
            if (adopted.Kind == ImportOutcomeKind.Failed) await AddFindingAsync("hash_mismatch", null, st.Path, adopted.Reason);
        }
    }

    public async Task CheckTrashAsync(CancellationToken ct)
    {
        using var gate = await session.Maintenance.EnterSharedAsync(ct);
        foreach (var st in session.Files.Enumerate(session.Layout.TrashDir).ToList())
        {
            if (!TryParseStoreName(Path.GetFileName(st.Path), out var sha, out _)) continue;
            FileRow? row;
            KnownHash? known;
            using (var c = session.Db.OpenReader())
            {
                row = FilesRepository.GetBySha(c, null, sha);
                known = KnownHashesRepository.Get(c, null, HashAlgo.Sha256, sha.ToArray());
            }

            if (row is not null) continue;                                                // the shard check owns rows
            if (known?.Status == KnownHashStatus.Deleted) session.Files.Delete(st.Path);   // purge interrupted after its commit
            else await AddFindingAsync("unknown_in_trash", null, st.Path, null);
        }
    }

    public async Task RunStartupSlicesAsync(CancellationToken ct)
    {
        for (var shard = 0; shard < 256; shard++)
        {
            await CheckShardAsync((byte)shard, ct);
            await Task.Yield();
        }

        await CheckTrashAsync(ct);
        string result;
        using (var c = session.Db.OpenReader()) result = (string)c.Cmd("PRAGMA quick_check").ExecuteScalar()!;
        await session.Db.Writer.RunAsync((c, tx) =>
        {
            FindingsRepository.ClearKind(c, tx, "check_failed");
            if (result != "ok") FindingsRepository.Add(c, tx, "check_failed", null, null, result, session.Clock.NowMs);
            return 0;
        }, ct);
    }

    public async Task VerifyAllAsync(IProgress<double> progress, CancellationToken ct)
    {
        using var gate = await session.Maintenance.EnterSharedAsync(ct);
        var all = new List<(long Id, Hash256 Sha, string Ext, string Status)>();
        using (var c = session.Db.OpenReader())
        using (var r = c.Cmd("SELECT id, sha256, ext, status FROM files WHERE storage='store'").ExecuteReader())
        {
            while (r.Read()) all.Add((r.GetInt64(0), Hash256.FromBytes((byte[])r[1]), r.GetString(2), r.GetString(3)));
        }

        for (var i = 0; i < all.Count; i++)
        {
            var (id, sha, ext, status) = all[i];
            var path = status == "trashed" ? session.Layout.TrashPath(sha, ext) : session.Layout.StoredPath(sha, ext);
            if (!session.Files.Exists(path)) await AddFindingAsync("missing", id, path, null);
            else if (await Sha256Async(session.Files, path, ct) is var actual && actual != sha) await AddFindingAsync("hash_mismatch", id, path, actual.ToHex());
            progress.Report((i + 1) / (double)all.Count);
        }
    }

    public IReadOnlyList<Finding> ListFindings()
    {
        using var c = session.Db.OpenReader();
        return FindingsRepository.List(c);
    }

    public static async Task<Hash256> Sha256Async(IFileStore files, string path, CancellationToken ct)
    {
        await using var s = files.OpenRead(path);
        return Hash256.FromBytes(await SHA256.HashDataAsync(s, ct));
    }

    internal static bool TryParseStoreName(string name, out Hash256 sha, out string ext)
    {
        sha = default;
        ext = "";
        if (name.Length < 66 || name[64] != '.') return false;
        foreach (var ch in name.AsSpan(0, 64))
        {
            if (!char.IsAsciiHexDigitLower(ch)) return false;
        }

        sha = Hash256.FromBytes(Convert.FromHexString(name.AsSpan(0, 64)));
        ext = name[65..];
        return true;
    }

    private Task AddFindingAsync(string kind, long? fileId, string? path, string? detail) =>
        session.Db.Writer.RunAsync((c, tx) => { FindingsRepository.Add(c, tx, kind, fileId, path, detail, session.Clock.NowMs); return 0; });
}
```

- [ ] **Step 8: Implement `ImportPipeline.AdoptStoredAsync`** (add `using System.Security.Cryptography;`):

```csharp
    /// <summary>Library check: a stored file without a row (e.g. after restoring an older backup). No copy, no rename.</summary>
    public async Task<ImportOutcome> AdoptStoredAsync(string storedPath, CancellationToken ct)
    {
        var name = Path.GetFileName(storedPath);
        var ext = Path.GetExtension(name).TrimStart('.');
        var head = new byte[4096];
        var headLen = 0;
        long size = 0;
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var md5 = IncrementalHash.CreateHash(HashAlgorithmName.MD5);
        await using (var s = _s.Files.OpenRead(storedPath))
        {
            var buffer = new byte[1 << 20];
            int n;
            while ((n = await s.ReadAsync(buffer, ct)) > 0)
            {
                if (headLen < head.Length)
                {
                    var take = Math.Min(head.Length - headLen, n);
                    buffer.AsSpan(0, take).CopyTo(head.AsSpan(headLen));
                    headLen += take;
                }

                sha.AppendData(buffer, 0, n);
                md5.AppendData(buffer, 0, n);
                size += n;
            }
        }

        var sha256 = Hash256.FromBytes(sha.GetHashAndReset());
        if ($"{sha256.ToHex()}.{ext}" != name) return new ImportOutcome(ImportOutcomeKind.Failed, Reason: "content does not match its name");

        var type = _svc.Sniffer.Sniff(head.AsSpan(0, headLen));
        var analysis = new ImageAnalysis(null, null, null, null, null, null, false, DecodeState.Ok);
        if (type?.Kind == MediaKind.Image)
        {
            await _cpu.WaitAsync(ct);
            try
            {
                var st = _s.Settings;
                analysis = await _svc.Analyzer.AnalyzeImageAsync(storedPath, type.Ext, new AnalysisLimits(st.PixelLimit, st.AnimationWorkCap, st.LowDetailFloor), ct);
            }
            finally { _cpu.Release(); }
        }

        var file = new NewFile(sha256, Md5Hash.FromBytes(md5.GetHashAndReset()), ext, size, type?.Mime ?? "application/octet-stream",
            analysis.Width, analysis.Height, null, analysis.FrameCount, null, analysis.PHash, analysis.PixelHash, analysis.PixelHashDecoder,
            analysis.State, _s.Files.Stat(storedPath)?.LastWriteMs ?? _s.Clock.NowMs, null);
        var id = await _batcher.CommitAsync((c, tx) => CommitNew(c, tx, file, name));
        if (file.PHash is { } ph) _near.IfLoaded(i => i.Add(ph, new PHashRef(id, null)));
        return new ImportOutcome(ImportOutcomeKind.Imported, id);
    }
```

- [ ] **Step 9: Run** the Step 5 command → PASS. Then the whole Data suite: `dotnet test tests/TagSystem.Data.Tests --filter "Category!=Performance"` → PASS.

- [ ] **Step 10: Commit** — `bash scripts/bd-save.sh && git add -A && git commit -m "M1a: library check, start-up repair, crash tests (ts-4oq)"`

---

### Task 17: Move files root (spec §3, ST-M1-11)

**Files:**
- Create: `src/TagSystem.Core/Files/ISyncFolderDetector.cs` (the interface lives here so this task does not wait for Task 18), `src/TagSystem.Data/Maintenance/MoveFilesRoot.cs`
- Modify: `src/TagSystem.Core/Jobs/JobScheduler.cs` (add `HoldAsync`), `src/TagSystem.Data/Library/LibrarySession.cs` (add `SwitchFilesRoot`)
- Test: `tests/TagSystem.Data.Tests/MoveFilesRootTests.cs`, `tests/TagSystem.Core.Tests/JobSchedulerTests.cs` (hold test)

**Interfaces:**
- Produces:
  - `enum SyncHitKind { CloudFilesSyncRoot, KnownClient, NetworkDrive, FolderName }`; `sealed record SyncFolderHit(SyncHitKind Kind, string Provider)`; `interface ISyncFolderDetector { SyncFolderHit? Detect(string path); }` (implemented in Task 18).
  - `JobScheduler.HoldAsync(string type) → Task<IAsyncDisposable>` — matching jobs stay queued (they count as not runnable for `WhenIdleAsync`), waits until no job of that type runs; disposing releases the hold. Holds nest and are independent of `Pause`.
  - `LibrarySession.SwitchFilesRoot(string newRoot)` (internal) — swaps `Layout` and `Settings.FilesRoot`.
  - `sealed class MoveFilesRoot(LibrarySession session, JobScheduler scheduler, ISyncFolderDetector detector)` with `Task RunAsync(string newRoot, IProgress<double> progress, CancellationToken ct)` and `Task<bool> ResumePendingAsync(IProgress<double> progress, CancellationToken ct)`; test hooks `internal int ThrowAfterFilesForTests` (−1 = off) and `internal Func<Task>? WhileHeldForTests`.
  - Settings keys (raw rows, not in `LibrarySettings`): `files_root_move_pending` (target of an unfinished copy) and `files_root_move_cleanup` (old root whose copies still need deleting).
- Moves only what the library owns: the shard folders `00`–`ff`, `.staging` and `.trash`. Anything else in the old root stays where it is.

**Acceptance Criteria:**
- After a move, every stored, staged and trashed file is under the new root with identical bytes (`AssertConsistent` holds), the old root has no library files left, and `Settings.FilesRoot` is the new root after reopening.
- While moving, a queued import job does not start, and `TrashAsync` throws `LibraryBusyException`; both work again afterwards.
- Interrupting the copy (`ThrowAfterFilesForTests = 1`) and calling `ResumePendingAsync` completes the move with every file present exactly once.
- A target inside the current root (or containing it), a network path (`ISyncFolderDetector` → `NetworkDrive`), or a non-empty folder that is not the pending target → `ArgumentException` whose message is a string key (`move_files_root.nested`, `.network`, `.not_empty`), localized by M1b.

- [ ] **Step 1: Write the failing tests**

```csharp
// tests/TagSystem.Core.Tests/JobSchedulerTests.cs — add to the class
    [Fact]
    public async Task Hold_keeps_jobs_queued_until_released()
    {
        var store = new MemoryJobStore();
        await using var s = new JobScheduler(store, 2);
        s.Register("import", (_, _, _) => Task.FromResult<string?>("ok"));
        var hold = await s.HoldAsync("import");
        var id = await s.EnqueueAsync("import", "a");
        await s.WhenIdleAsync();
        Assert.Equal(JobState.Queued, store.Get(id).State);

        await hold.DisposeAsync();
        await s.WhenIdleAsync();
        Assert.Equal(JobState.Done, store.Get(id).State);
    }
```

```csharp
// tests/TagSystem.Data.Tests/MoveFilesRootTests.cs
using TagSystem.Core.Files;
using TagSystem.Core.Jobs;
using TagSystem.Data.Import;
using TagSystem.Data.Maintenance;
using TagSystem.Data.Repositories;

namespace TagSystem.Data.Tests;

public class MoveFilesRootTests
{
    private sealed class NoSync : ISyncFolderDetector
    {
        public SyncFolderHit? Detect(string path) => null;
    }

    private sealed class AlwaysNetwork : ISyncFolderDetector
    {
        public SyncFolderHit? Detect(string path) => new(SyncHitKind.NetworkDrive, "Network");
    }

    private static async Task<(long Trashed, long Plain)> SeedAsync(PipelineFixture f)
    {
        await File.WriteAllTextAsync(f.Src("a.txt"), "plain");
        await File.WriteAllTextAsync(f.Src("b.txt"), "trashed");
        using (var img = PipelineFixture.Photoish(512, 384, 1)) img.WriteToFile(f.Src("c.png"));
        using (var img = PipelineFixture.Photoish(512, 384, 1))
        using (var half = img.Resize(0.5)) half.WriteToFile(f.Src("d.jpg"), new NetVips.VOption { { "Q", 75 } });
        var plain = (await f.Import(f.Src("a.txt"))).FileId!.Value;
        var trashed = (await f.Import(f.Src("b.txt"))).FileId!.Value;
        await f.Import(f.Src("c.png"));
        await f.Import(f.Src("d.jpg"));                                    // held in review: lives in .staging
        await new TrashService(f.Session, f.NearMatch).TrashAsync(trashed);
        return (trashed, plain);
    }

    private static string NewRoot(PipelineFixture f) => Path.Combine(Path.GetDirectoryName(f.Session.Layout.LibraryRoot)!, "moved-files");

    [Fact]
    public async Task Moves_stored_staged_and_trashed_files_and_switches_the_root()
    {
        await using var f = await PipelineFixture.CreateAsync();
        await SeedAsync(f);
        var oldRoot = f.Session.Layout.FilesRoot;
        await using var jobs = new JobScheduler(new JobStore(f.Session.Db, f.Session.Clock), 1);

        await new MoveFilesRoot(f.Session, jobs, new NoSync()).RunAsync(NewRoot(f), new Progress<double>(), default);

        Assert.Equal(Path.GetFullPath(NewRoot(f)), f.Session.Layout.FilesRoot);
        f.AssertConsistent();
        Assert.False(Directory.Exists(oldRoot) && Directory.EnumerateFiles(oldRoot, "*", SearchOption.AllDirectories).Any());
        await f.ReopenAndRepairAsync();
        Assert.Equal(Path.GetFullPath(NewRoot(f)), f.Session.Settings.FilesRoot);
        f.AssertConsistent();
    }

    [Fact]
    public async Task Imports_wait_and_trash_is_refused_while_moving()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var (_, plain) = await SeedAsync(f);
        var store = new JobStore(f.Session.Db, f.Session.Clock);
        await using var jobs = new JobScheduler(store, 1);
        jobs.Register("import", f.Pipeline.AsJobHandler());
        await File.WriteAllTextAsync(f.Src("late.txt"), "late");
        var trash = new TrashService(f.Session, f.NearMatch);
        long jobId = 0;
        var move = new MoveFilesRoot(f.Session, jobs, new NoSync())
        {
            WhileHeldForTests = async () =>
            {
                var payload = System.Text.Json.JsonSerializer.Serialize(new ImportJobPayload(f.Src("late.txt"), "late.txt", false), JobJson.Default.ImportJobPayload);
                jobId = await jobs.EnqueueAsync("import", payload);
                await jobs.WhenIdleAsync();
                Assert.Equal(JobState.Queued, (await store.LoadUnfinishedAsync()).Single(j => j.Id == jobId).State);
                await Assert.ThrowsAsync<LibraryBusyException>(() => trash.TrashAsync(plain));
            },
        };

        await move.RunAsync(NewRoot(f), new Progress<double>(), default);
        await jobs.WhenIdleAsync();

        Assert.DoesNotContain(await store.LoadUnfinishedAsync(), j => j.Id == jobId);
        await trash.TrashAsync(plain);
        f.AssertConsistent();
    }

    [Fact]
    public async Task Interrupted_move_resumes_without_duplicates()
    {
        await using var f = await PipelineFixture.CreateAsync();
        await SeedAsync(f);
        await using var jobs = new JobScheduler(new JobStore(f.Session.Db, f.Session.Clock), 1);
        var move = new MoveFilesRoot(f.Session, jobs, new NoSync()) { ThrowAfterFilesForTests = 1 };
        await Assert.ThrowsAsync<IOException>(() => move.RunAsync(NewRoot(f), new Progress<double>(), default));

        move.ThrowAfterFilesForTests = -1;
        Assert.True(await move.ResumePendingAsync(new Progress<double>(), default));

        f.AssertConsistent();
        Assert.Equal(4, Directory.EnumerateFiles(NewRoot(f), "*", SearchOption.AllDirectories).Count());
        Assert.False(await move.ResumePendingAsync(new Progress<double>(), default));
    }

    [Fact]
    public async Task Refuses_nested_network_and_non_empty_targets()
    {
        await using var f = await PipelineFixture.CreateAsync();
        await using var jobs = new JobScheduler(new JobStore(f.Session.Db, f.Session.Clock), 1);
        var move = new MoveFilesRoot(f.Session, jobs, new NoSync());
        var nested = Path.Combine(f.Session.Layout.FilesRoot, "sub");
        Assert.Equal("move_files_root.nested", (await Assert.ThrowsAsync<ArgumentException>(() => move.RunAsync(nested, new Progress<double>(), default))).Message.Split(' ')[0]);

        var busy = NewRoot(f);
        Directory.CreateDirectory(busy);
        await File.WriteAllTextAsync(Path.Combine(busy, "someone-elses.txt"), "x");
        Assert.StartsWith("move_files_root.not_empty", (await Assert.ThrowsAsync<ArgumentException>(() => move.RunAsync(busy, new Progress<double>(), default))).Message);

        var net = new MoveFilesRoot(f.Session, jobs, new AlwaysNetwork());
        Assert.StartsWith("move_files_root.network", (await Assert.ThrowsAsync<ArgumentException>(() => net.RunAsync(busy + "2", new Progress<double>(), default))).Message);
    }
}
```

(`ArgumentException.Message` appends " (Parameter 'newRoot')"; the tests compare the key prefix only.)

- [ ] **Step 2: Run** `dotnet test --filter "FullyQualifiedName~MoveFilesRoot|FullyQualifiedName~Hold_keeps"` → FAIL.

- [ ] **Step 3: Implement the detector interface**

```csharp
// src/TagSystem.Core/Files/ISyncFolderDetector.cs
namespace TagSystem.Core.Files;

public enum SyncHitKind { CloudFilesSyncRoot, KnownClient, NetworkDrive, FolderName }

public sealed record SyncFolderHit(SyncHitKind Kind, string Provider);

/// <summary>Is a folder synced by a cloud client or on a network drive? (spec §3). Implemented in Media (Task 18).</summary>
public interface ISyncFolderDetector
{
    SyncFolderHit? Detect(string path);
}
```

- [ ] **Step 4: Add `HoldAsync` to `JobScheduler`.** Add the fields and members below, then change the three places that test `_paused.ContainsKey(job.Type)` (in `Pump` and `HasRunnable`) to `IsBlocked(job.Type)`, record the type when a job starts (`_runningTypes[job.Id] = job.Type;` next to `_running[job.Id] = cts;`) and remove it wherever `_running.Remove(job.Id)` runs.

```csharp
    private readonly Dictionary<string, int> _holds = new(StringComparer.Ordinal);
    private readonly Dictionary<long, string> _runningTypes = new();

    private bool IsBlocked(string type) => _paused.ContainsKey(type) || _holds.GetValueOrDefault(type) > 0;

    public async Task<IAsyncDisposable> HoldAsync(string type)
    {
        lock (_lock)
        {
            _holds[type] = _holds.GetValueOrDefault(type) + 1;
            if (_running.Count == 0 && !HasRunnable()) _idle.TrySetResult();
        }

        while (true)
        {
            lock (_lock)
            {
                if (!_runningTypes.ContainsValue(type)) break;
            }

            await Task.Delay(20);
        }

        return new Hold(this, type);
    }

    private void Release(string type)
    {
        lock (_lock)
        {
            if (--_holds[type] == 0) _holds.Remove(type);
            if (_idle.Task.IsCompleted && HasRunnable()) _idle = NewIdle(false);
            Pump();
        }
    }

    private sealed class Hold(JobScheduler owner, string type) : IAsyncDisposable
    {
        private int _done;

        public ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _done, 1) == 0) owner.Release(type);
            return ValueTask.CompletedTask;
        }
    }
```

- [ ] **Step 5: Add `SwitchFilesRoot` to `LibrarySession`**

```csharp
    /// <summary>Only <c>MoveFilesRoot</c> calls this, after its commit (spec §3).</summary>
    internal void SwitchFilesRoot(string newRoot)
    {
        Settings = Settings with { FilesRoot = newRoot };
        Layout = new LibraryLayout(Layout.LibraryRoot, newRoot, Layout.BackupFolder);
        Backups = new BackupService(Layout, Db, Clock, Files);
    }
```

- [ ] **Step 6: Implement `MoveFilesRoot`**

```csharp
// src/TagSystem.Data/Maintenance/MoveFilesRoot.cs
using System.Security.Cryptography;
using TagSystem.Core.Files;
using TagSystem.Core.Jobs;
using TagSystem.Data.Library;
using TagSystem.Data.Sql;

namespace TagSystem.Data.Maintenance;

/// <summary>Copy-verify-switch-delete move of the files root, resumable at every step (spec §3, ST-M1-11).</summary>
public sealed class MoveFilesRoot(LibrarySession session, JobScheduler scheduler, ISyncFolderDetector detector)
{
    private const string PendingKey = "files_root_move_pending";
    private const string CleanupKey = "files_root_move_cleanup";

    internal int ThrowAfterFilesForTests { get; set; } = -1;

    internal Func<Task>? WhileHeldForTests { get; init; }

    public async Task RunAsync(string newRoot, IProgress<double> progress, CancellationToken ct)
    {
        var oldRoot = Path.GetFullPath(session.Layout.FilesRoot);
        newRoot = Path.GetFullPath(newRoot);
        Validate(oldRoot, newRoot, ReadSetting(PendingKey));
        await WriteSettingAsync(PendingKey, newRoot);

        await using (await scheduler.HoldAsync("import"))
        using (await session.Maintenance.EnterExclusiveAsync(ct))
        {
            if (WhileHeldForTests is { } hook) await hook();
            var copied = 0;
            for (var pass = 0; pass < 2; pass++)                      // pass 2 picks up late arrivals
            {
                var all = OwnedFiles(oldRoot).ToList();
                for (var i = 0; i < all.Count; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    var target = Path.Combine(newRoot, Path.GetRelativePath(oldRoot, all[i]));
                    if (await CopyVerifiedAsync(all[i], target, ct)) copied++;
                    if (ThrowAfterFilesForTests >= 0 && copied >= ThrowAfterFilesForTests) throw new IOException("test: move interrupted");
                    if (pass == 0) progress.Report(0.9 * (i + 1) / all.Count);
                }
            }

            await session.Db.Writer.RunAsync((c, tx) =>
            {
                Put(c, tx, "files_root", newRoot);
                Put(c, tx, CleanupKey, oldRoot);
                c.Cmd("DELETE FROM settings WHERE key=$k", tx).P("$k", PendingKey).ExecuteNonQuery();
                return 0;
            }, ct);
            session.SwitchFilesRoot(newRoot);
            await CleanupAsync(oldRoot, newRoot);
        }

        progress.Report(1);
    }

    public async Task<bool> ResumePendingAsync(IProgress<double> progress, CancellationToken ct)
    {
        if (ReadSetting(PendingKey) is { } pending)
        {
            await RunAsync(pending, progress, ct);
            return true;
        }

        if (ReadSetting(CleanupKey) is { } old)
        {
            await CleanupAsync(old, Path.GetFullPath(session.Layout.FilesRoot));
            return true;
        }

        return false;
    }

    private void Validate(string oldRoot, string newRoot, string? pending)
    {
        static bool Inside(string child, string parent) =>
            child.StartsWith(parent.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        if (string.Equals(oldRoot, newRoot, StringComparison.OrdinalIgnoreCase) || Inside(newRoot, oldRoot) || Inside(oldRoot, newRoot))
            throw new ArgumentException("move_files_root.nested", nameof(newRoot));
        if (detector.Detect(newRoot) is { Kind: SyncHitKind.NetworkDrive })
            throw new ArgumentException("move_files_root.network", nameof(newRoot));
        if (Directory.Exists(newRoot) && Directory.EnumerateFileSystemEntries(newRoot).Any()
            && !string.Equals(pending, newRoot, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("move_files_root.not_empty", nameof(newRoot));
    }

    private IEnumerable<string> OwnedFiles(string root)
    {
        var dirs = Enumerable.Range(0, 256).Select(i => Path.Combine(root, i.ToString("x2")))
            .Append(Path.Combine(root, ".staging")).Append(Path.Combine(root, ".trash"));
        return dirs.SelectMany(d => session.Files.Enumerate(d)).Select(s => s.Path)
            .Where(p => !p.EndsWith(".partial", StringComparison.Ordinal));
    }

    private async Task<bool> CopyVerifiedAsync(string from, string to, CancellationToken ct)
    {
        var files = session.Files;
        var source = await LibraryCheck.Sha256Async(files, from, ct);
        if (files.Stat(to) is { } existing && existing.Size == files.Stat(from)!.Value.Size
            && await LibraryCheck.Sha256Async(files, to, ct) == source)
            return false;                                              // copied by an earlier, interrupted run
        if (files.Exists(to)) files.Delete(to);                        // a different copy can only be ours from that run
        var partial = to + ".partial";
        if (files.Exists(partial)) files.Delete(partial);
        await using (var s = files.OpenRead(from))
        await using (var d = files.CreateNew(partial))
        {
            await s.CopyToAsync(d, 1 << 20, ct);
            files.Flush(d);
        }

        if (await LibraryCheck.Sha256Async(files, partial, ct) != source)
        {
            files.Delete(partial);
            throw new IOException($"Copy verification failed: {from}");
        }

        files.MoveAtomic(partial, to);
        return true;
    }

    private async Task CleanupAsync(string oldRoot, string newRoot)
    {
        foreach (var path in OwnedFiles(oldRoot).ToList())
        {
            var copy = Path.Combine(newRoot, Path.GetRelativePath(oldRoot, path));
            if (session.Files.Stat(copy) is { } c && c.Size == session.Files.Stat(path)!.Value.Size) session.Files.Delete(path);
        }

        foreach (var dir in Enumerable.Range(0, 256).Select(i => Path.Combine(oldRoot, i.ToString("x2")))
                     .Append(Path.Combine(oldRoot, ".staging")).Append(Path.Combine(oldRoot, ".trash")))
        {
            if (Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir);
        }

        if (Directory.Exists(oldRoot) && !Directory.EnumerateFileSystemEntries(oldRoot).Any()) Directory.Delete(oldRoot);
        await session.Db.Writer.RunAsync((c, tx) => c.Cmd("DELETE FROM settings WHERE key=$k", tx).P("$k", CleanupKey).ExecuteNonQuery());
    }

    private string? ReadSetting(string key)
    {
        using var c = session.Db.OpenReader();
        return c.Cmd("SELECT value FROM settings WHERE key=$k").P("$k", key).ExecuteScalar() as string;
    }

    private Task WriteSettingAsync(string key, string value) =>
        session.Db.Writer.RunAsync((c, tx) => { Put(c, tx, key, value); return 0; });

    private static void Put(Microsoft.Data.Sqlite.SqliteConnection c, Microsoft.Data.Sqlite.SqliteTransaction tx, string key, string value) =>
        c.Cmd("INSERT INTO settings(key, value) VALUES($k, $v) ON CONFLICT(key) DO UPDATE SET value=excluded.value", tx)
            .P("$k", key).P("$v", value).ExecuteNonQuery();
}
```

Removing the emptied shard folders uses `Directory.Delete` on empty directories only; `IFileStore` covers file access, and no file is ever deleted here before its verified copy exists.

- [ ] **Step 7: Run** the Step 2 command → PASS. **Step 8: Commit** — `bash scripts/bd-save.sh && git add -A && git commit -m "M1a: move files root with hold, verify and resume (ts-gvc)"`

---

### Task 18: Sync-folder and network detection (spec §3)

**Files:**
- Create: `src/TagSystem.Media/Platform/SyncFolderDetector.cs`, `src/TagSystem.Media/Platform/SyncFolderDetector.Windows.cs`, `src/TagSystem.Media/Platform/KnownClientRoots.cs`
- Test: `tests/TagSystem.Media.Tests/SyncFolderDetectorTests.cs`

**Interfaces:**
- Consumes: `ISyncFolderDetector`, `SyncFolderHit`, `SyncHitKind` (Task 17).
- Produces:
  - `interface IKnownClientRoots { IEnumerable<(string Provider, string Root)> Roots(); }`; `sealed class WindowsKnownClientRoots : IKnownClientRoots` (Google Drive for desktop: drives whose volume label is `Google Drive`; other OSes: none); `sealed class NoKnownClientRoots` (`Instance`).
  - `sealed partial class SyncFolderDetector(IKnownClientRoots? knownClients = null) : ISyncFolderDetector`. Checks in this order, first hit wins: (1) UNC path → `NetworkDrive` (checked first so no network call is ever made for a UNC path); (2) Windows `CfGetSyncRootInfoByPath` succeeds → `CloudFilesSyncRoot` with the provider name (OneDrive, Dropbox, iCloud, Box and other Cloud Files clients register this way); (3) inside a known client root → `KnownClient`; (4) Windows `GetDriveTypeW(root) == DRIVE_REMOTE` → `NetworkDrive`; (5) a path segment matches a client folder name → `FolderName`.
  - Pure helpers tested on Linux: `static bool IsUncPath(string path)`, `static string? MatchFolderName(string path)`, `static bool IsUnder(string path, string root)` (both `\` and `/` separators, case-insensitive).
- Yandex Disk and MEGA keep their sync folders in their own config files, which this session cannot inspect; they are covered by the folder-name layer until a Windows smoke run confirms their config locations (smoke items added to `docs/windows-smoke/M1.md` in M1b bead 10). Record this in a comment in `KnownClientRoots.cs`.

**Acceptance Criteria:**
- `IsUncPath`: `\\server\share\lib` and `\\?\UNC\server\share\lib` → true; `\\?\C:\lib` and `C:\lib` → false.
- `MatchFolderName`: `C:\Users\me\OneDrive - Contoso\lib` → `OneDrive`; `D:\Dropbox\pics` → `Dropbox`; `/home/me/pictures` → null.
- A fake `IKnownClientRoots` returning `("Yandex Disk", @"D:\YandexDisk")` makes `D:\YandexDisk\Lib` a `KnownClient` hit (on every OS) and leaves `D:\YandexDiskOther` alone.
- `Detect` of a plain local folder is null (`/home/me/pictures` on Linux, `%TEMP%` on Windows CI); on Windows, `\\server\share\lib` → `NetworkDrive` without touching the network.

- [ ] **Step 1: Write the failing tests**

```csharp
// tests/TagSystem.Media.Tests/SyncFolderDetectorTests.cs
using TagSystem.Core.Files;
using TagSystem.Media.Platform;

namespace TagSystem.Media.Tests;

public class SyncFolderDetectorTests
{
    private sealed class FakeRoots(params (string Provider, string Root)[] roots) : IKnownClientRoots
    {
        public IEnumerable<(string Provider, string Root)> Roots() => roots;
    }

    [Theory]
    [InlineData(@"\\server\share\lib", true)]
    [InlineData(@"\\?\UNC\server\share\lib", true)]
    [InlineData(@"\\?\C:\lib", false)]
    [InlineData(@"C:\lib", false)]
    public void Recognizes_unc_paths(string path, bool expected) => Assert.Equal(expected, SyncFolderDetector.IsUncPath(path));

    [Theory]
    [InlineData(@"C:\Users\me\OneDrive - Contoso\lib", "OneDrive")]
    [InlineData(@"D:\Dropbox\pics", "Dropbox")]
    [InlineData(@"E:\My Drive\x", "Google Drive")]
    [InlineData("/home/me/pictures", null)]
    public void Matches_client_folder_names(string path, string? expected) => Assert.Equal(expected, SyncFolderDetector.MatchFolderName(path));

    [Fact]
    public void Known_client_root_is_a_hit_but_a_sibling_is_not()
    {
        var d = new SyncFolderDetector(new FakeRoots(("Yandex Disk", @"D:\YandexDisk")));
        Assert.Equal(new SyncFolderHit(SyncHitKind.KnownClient, "Yandex Disk"), d.Detect(@"D:\YandexDisk\Lib"));
        Assert.False(SyncFolderDetector.IsUnder(@"D:\YandexDiskOther", @"D:\YandexDisk"));
    }

    [Fact]
    public void Plain_local_folder_is_not_flagged()
    {
        var path = OperatingSystem.IsWindows() ? Path.GetTempPath() : "/home/me/pictures";
        Assert.Null(new SyncFolderDetector(new FakeRoots()).Detect(path));
    }

    [Fact]
    public void Unc_path_is_a_network_drive_on_windows()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows only");
        Assert.Equal(SyncHitKind.NetworkDrive, new SyncFolderDetector(new FakeRoots()).Detect(@"\\server\share\lib")!.Kind);
    }
}
```

- [ ] **Step 2: Run** `dotnet test tests/TagSystem.Media.Tests --filter FullyQualifiedName~SyncFolderDetector` → FAIL.

- [ ] **Step 3: Implement**

```csharp
// src/TagSystem.Media/Platform/KnownClientRoots.cs
namespace TagSystem.Media.Platform;

public interface IKnownClientRoots
{
    IEnumerable<(string Provider, string Root)> Roots();
}

public sealed class NoKnownClientRoots : IKnownClientRoots
{
    public static readonly NoKnownClientRoots Instance = new();

    public IEnumerable<(string Provider, string Root)> Roots() => [];
}

/// <summary>
/// Sync clients that do not register a Cloud Files sync root (spec §3 layer 2). Google Drive for desktop mounts a
/// drive labelled "Google Drive". Yandex Disk and MEGA store their folder in their own config files; until a Windows
/// smoke run confirms those locations, the folder-name layer covers them (docs/windows-smoke/M1.md).
/// </summary>
public sealed class WindowsKnownClientRoots : IKnownClientRoots
{
    public IEnumerable<(string Provider, string Root)> Roots()
    {
        if (!OperatingSystem.IsWindows()) yield break;
        foreach (var drive in DriveInfo.GetDrives())
        {
            string label;
            try
            {
                if (!drive.IsReady) continue;
                label = drive.VolumeLabel;
            }
            catch (IOException)
            {
                continue;
            }

            if (string.Equals(label, "Google Drive", StringComparison.OrdinalIgnoreCase)) yield return ("Google Drive", drive.RootDirectory.FullName);
        }
    }
}
```

```csharp
// src/TagSystem.Media/Platform/SyncFolderDetector.cs
using TagSystem.Core.Files;

namespace TagSystem.Media.Platform;

/// <summary>Layered sync-folder and network detection (spec §3). First hit wins.</summary>
public sealed partial class SyncFolderDetector(IKnownClientRoots? knownClients = null) : ISyncFolderDetector
{
    private static readonly (string Pattern, string Provider)[] FolderNames =
    [
        ("OneDrive*", "OneDrive"), ("Google Drive", "Google Drive"), ("My Drive", "Google Drive"), ("Dropbox", "Dropbox"),
        ("YandexDisk", "Yandex Disk"), ("Yandex.Disk", "Yandex Disk"), ("MEGA", "MEGA"), ("iCloudDrive", "iCloud"), ("pCloud*", "pCloud"),
    ];

    public SyncFolderHit? Detect(string path)
    {
        if (IsUncPath(path)) return new SyncFolderHit(SyncHitKind.NetworkDrive, "Network");
        var full = Path.IsPathFullyQualified(path) ? Path.GetFullPath(path) : path;
        if (OperatingSystem.IsWindows() && CloudSyncRootProvider(full) is { } provider) return new SyncFolderHit(SyncHitKind.CloudFilesSyncRoot, provider);
        foreach (var (name, root) in (knownClients ?? NoKnownClientRoots.Instance).Roots())
        {
            if (IsUnder(full, root)) return new SyncFolderHit(SyncHitKind.KnownClient, name);
        }

        if (OperatingSystem.IsWindows() && IsRemoteDrive(full)) return new SyncFolderHit(SyncHitKind.NetworkDrive, "Network");
        return MatchFolderName(full) is { } folder ? new SyncFolderHit(SyncHitKind.FolderName, folder) : null;
    }

    public static bool IsUncPath(string path) =>
        path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)
        || (path.StartsWith(@"\\", StringComparison.Ordinal) && !path.StartsWith(@"\\?\", StringComparison.Ordinal) && !path.StartsWith(@"\\.\", StringComparison.Ordinal));

    public static string? MatchFolderName(string path)
    {
        foreach (var segment in path.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries))
        {
            foreach (var (pattern, provider) in FolderNames)
            {
                var hit = pattern.EndsWith('*')
                    ? segment.StartsWith(pattern[..^1], StringComparison.OrdinalIgnoreCase)
                    : segment.Equals(pattern, StringComparison.OrdinalIgnoreCase);
                if (hit) return provider;
            }
        }

        return null;
    }

    public static bool IsUnder(string path, string root)
    {
        static string Norm(string p) => p.Replace('/', '\\').TrimEnd('\\');
        var p = Norm(path);
        var r = Norm(root);
        return p.Equals(r, StringComparison.OrdinalIgnoreCase) || p.StartsWith(r + "\\", StringComparison.OrdinalIgnoreCase);
    }
}
```

```csharp
// src/TagSystem.Media/Platform/SyncFolderDetector.Windows.cs
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace TagSystem.Media.Platform;

public sealed partial class SyncFolderDetector
{
    private const int CfSyncRootInfoBasic = 0;     // CF_SYNC_ROOT_INFO_BASIC
    private const int CfSyncRootInfoProvider = 2;  // CF_SYNC_ROOT_INFO_PROVIDER
    private const uint DriveRemote = 4;            // DRIVE_REMOTE

    [SupportedOSPlatform("windows")]
    private static unsafe string? CloudSyncRootProvider(string path)
    {
        try
        {
            long basic;                            // CF_SYNC_ROOT_BASIC_INFO { LARGE_INTEGER SyncRootFileId }
            if (CfGetSyncRootInfoByPath(path, CfSyncRootInfoBasic, &basic, sizeof(long), out _) < 0) return null;

            // CF_SYNC_ROOT_PROVIDER_INFO { CF_SYNC_PROVIDER_STATUS (4 bytes); WCHAR ProviderName[256]; WCHAR ProviderVersion[256] }
            var buffer = stackalloc byte[4 + 512 + 512];
            if (CfGetSyncRootInfoByPath(path, CfSyncRootInfoProvider, buffer, 4 + 512 + 512, out _) >= 0)
            {
                var name = new string((char*)(buffer + 4)).Trim();
                if (name.Length > 0) return name;
            }

            return "Cloud Files";
        }
        catch (DllNotFoundException)
        {
            return null;
        }
        catch (EntryPointNotFoundException)
        {
            return null;
        }
    }

    [SupportedOSPlatform("windows")]
    private static bool IsRemoteDrive(string path)
    {
        var root = Path.GetPathRoot(path);
        return !string.IsNullOrEmpty(root) && GetDriveTypeW(root) == DriveRemote;
    }

    [LibraryImport("cldapi.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static unsafe partial int CfGetSyncRootInfoByPath(string filePath, int infoClass, void* info, uint infoLength, out uint returnedLength);

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint GetDriveTypeW(string rootPathName);
}
```

- [ ] **Step 4: Run** the Step 2 command → PASS (Linux runs the pure and known-client tests; the Windows-only test skips).

- [ ] **Step 5: Commit** — `bash scripts/bd-save.sh && git add -A && git commit -m "M1a: sync-folder and network detection (ts-3wg)"`

- [ ] **Step 6: CI checkpoint 3 of 3:** push the session branch; the Windows job must be green (sync-root and network detection run there) before Task 19 starts.

---

### Task 19: Pixel-hash recompute on decoder change, and the M1a benchmarks

**Files:**
- Create: `src/TagSystem.Core/Import/DecoderIds.cs`, `src/TagSystem.Data/Maintenance/PixelHashRecompute.cs`, `docs/benchmarks/m1-library.md`
- Modify: `src/TagSystem.Media/Imaging/PixelHashReader.cs` (`IsLossyLoader` delegates to `DecoderIds.IsLossyLoader`, so the rule lives in one place)
- Test: `tests/TagSystem.Core.Tests/DecoderIdsTests.cs`, `tests/TagSystem.Data.Tests/PixelHashRecomputeTests.cs`, `tests/TagSystem.Data.Tests/ImportThroughputTests.cs`, `tests/TagSystem.Data.Tests/NearMatchIndexLoadTests.cs`

**Interfaces:**
- Consumes: `IMediaAnalyzer.AnalyzeImageAsync(path, sniffedExt, limits, ct)` (Task 11), `KnownHashesRepository.Upsert` (Task 12), `NearMatchIndex` (Task 13).
- Produces:
  - `static class DecoderIds` (Core, pure) with `bool TryParse(string id, out string engine, out string version, out string loader)` for ids like `libvips/8.18.8/jpegload_source`, and `bool IsLossyLoader(string loader)` (`jpegload*`, `heifload*`, `jxlload*`, `webpload*`). Data uses this instead of a Media class, so the project dependency rule holds.
  - `sealed class PixelHashRecompute(LibrarySession session, IMediaAnalyzer analyzer)` with `Task<int> RunAsync(string currentLibvipsVersion, CancellationToken ct)` — for stored or trashed files whose `pixel_hash_decoder` is `libvips/<other version>/<lossy loader>`, recomputes the pixel hash and, in one transaction per file, updates `files.pixel_hash` and `pixel_hash_decoder` and swaps the `known_hashes` pixel row (old hash deleted, new one upserted). Returns the count. M1b schedules it as a low-priority job after start-up.

**Acceptance Criteria:**
- `DecoderIds.TryParse("libvips/8.18.8/jpegload_source", …)` yields `libvips`, `8.18.8`, `jpegload_source`; malformed ids return false.
- A JPEG row whose decoder is rewritten to `libvips/0.0.0/jpegload` (with a fake old pixel hash in both `files` and `known_hashes`) is recomputed: decoder now `libvips/<current>/jpegload…`, the fake hash is gone from both tables, the real one is present. A PNG row with an old decoder is left alone.
- `ImportThroughputTests` (`Category=Performance`) imports 200 photo-like PNGs (512×384) and 200 small text files and prints files/s for each; `NearMatchIndexLoadTests` (`Category=Performance`) fills a library with 500k stored pHashes and prints the index load time and `ApproxBytes`. Neither asserts a budget. Numbers, machine and build go into `docs/benchmarks/m1-library.md` in the format of `docs/benchmarks/m0-grid.md`.

- [ ] **Step 1: Write the failing tests**

```csharp
// tests/TagSystem.Core.Tests/DecoderIdsTests.cs
using TagSystem.Core.Import;

namespace TagSystem.Core.Tests;

public class DecoderIdsTests
{
    [Fact]
    public void Parses_decoder_ids()
    {
        Assert.True(DecoderIds.TryParse("libvips/8.18.8/jpegload_source", out var engine, out var version, out var loader));
        Assert.Equal(("libvips", "8.18.8", "jpegload_source"), (engine, version, loader));
        Assert.False(DecoderIds.TryParse("libvips/8.18.8", out _, out _, out _));
        Assert.False(DecoderIds.TryParse("", out _, out _, out _));
    }

    [Theory]
    [InlineData("jpegload_source", true)]
    [InlineData("heifload", true)]
    [InlineData("webpload_file", true)]
    [InlineData("pngload_source", false)]
    [InlineData("gifload", false)]
    public void Knows_lossy_loaders(string loader, bool lossy) => Assert.Equal(lossy, DecoderIds.IsLossyLoader(loader));
}
```

```csharp
// tests/TagSystem.Data.Tests/PixelHashRecomputeTests.cs
using NetVips;
using TagSystem.Data.Maintenance;
using TagSystem.Data.Sql;
using TagSystem.Media.Imaging;

namespace TagSystem.Data.Tests;

public class PixelHashRecomputeTests
{
    [Fact]
    public async Task Lossy_rows_with_an_old_decoder_are_recomputed_and_lossless_rows_are_left()
    {
        await using var f = await PipelineFixture.CreateAsync();
        using (var img = PipelineFixture.Photoish(64, 48, 3))
        {
            img.WriteToFile(f.Src("a.jpg"), new VOption { { "Q", 90 } });
            img.WriteToFile(f.Src("b.png"));
        }

        var jpg = (await f.Import(f.Src("a.jpg"))).FileId!.Value;
        var png = (await f.Import(f.Src("b.png"))).FileId!.Value;
        await f.Session.Db.Writer.RunAsync((c, tx) =>
        {
            c.Cmd("UPDATE known_hashes SET hash = zeroblob(32) WHERE algo='pixel' AND file_id=$id", tx).P("$id", jpg).ExecuteNonQuery();
            c.Cmd("UPDATE files SET pixel_hash = zeroblob(32), pixel_hash_decoder = 'libvips/0.0.0/jpegload' WHERE id=$id", tx).P("$id", jpg).ExecuteNonQuery();
            c.Cmd("UPDATE files SET pixel_hash_decoder = 'libvips/0.0.0/pngload' WHERE id=$id", tx).P("$id", png).ExecuteNonQuery();
            return 0;
        });
        var analyzer = new MediaAnalyzer(new DecodeMemoryGate(), new QuarantineMarkers(f.Session.Layout));

        var count = await new PixelHashRecompute(f.Session, analyzer).RunAsync(VipsSetup.LibvipsVersion, default);

        Assert.Equal(1, count);
        using var r = f.Session.Db.OpenReader();
        Assert.StartsWith($"libvips/{VipsSetup.LibvipsVersion}/jpegload", (string)r.Cmd("SELECT pixel_hash_decoder FROM files WHERE id=$id").P("$id", jpg).ExecuteScalar()!);
        Assert.Equal("libvips/0.0.0/pngload", (string)r.Cmd("SELECT pixel_hash_decoder FROM files WHERE id=$id").P("$id", png).ExecuteScalar()!);
        Assert.Equal(0L, f.Count("SELECT count(*) FROM known_hashes WHERE hash = zeroblob(32)"));
        Assert.Equal(0L, f.Count("SELECT count(*) FROM files WHERE pixel_hash = zeroblob(32)"));
        Assert.Equal(1L, f.Count($"SELECT count(*) FROM known_hashes k JOIN files x ON x.pixel_hash = k.hash WHERE k.algo='pixel' AND x.id={jpg}"));
    }
}
```

```csharp
// tests/TagSystem.Data.Tests/ImportThroughputTests.cs
using System.Diagnostics;

namespace TagSystem.Data.Tests;

public class ImportThroughputTests(ITestOutputHelper output)
{
    [Fact]
    [Trait("Category", "Performance")]
    public async Task Reports_import_throughput()
    {
        await using var f = await PipelineFixture.CreateAsync();
        for (var i = 0; i < 200; i++)
        {
            using var img = PipelineFixture.Photoish(512, 384, i + 1);
            img.WriteToFile(f.Src($"p{i:D3}.png"));
            await File.WriteAllTextAsync(f.Src($"t{i:D3}.txt"), $"text file {i}");
        }

        var png = await FilesPerSecondAsync(f, "p*.png");
        var txt = await FilesPerSecondAsync(f, "t*.txt");
        var line = $"Import throughput: PNG 512x384 {png:F1} files/s; small text {txt:F1} files/s ({Environment.ProcessorCount} cores)";
        output.WriteLine(line);
        TestContext.Current.SendDiagnosticMessage(line);
    }

    private static async Task<double> FilesPerSecondAsync(PipelineFixture f, string pattern)
    {
        var files = Directory.GetFiles(f.SrcDir, pattern);
        var sw = Stopwatch.StartNew();
        await Task.WhenAll(files.Select(p => f.Import(p)));
        return files.Length / sw.Elapsed.TotalSeconds;
    }
}
```

```csharp
// tests/TagSystem.Data.Tests/NearMatchIndexLoadTests.cs
using System.Diagnostics;
using TagSystem.Data.Import;
using TagSystem.Data.Sql;

namespace TagSystem.Data.Tests;

public class NearMatchIndexLoadTests(ITestOutputHelper output)
{
    [Fact]
    [Trait("Category", "Performance")]
    public async Task Reports_index_load_time_and_memory_at_500k()
    {
        await using var f = await PipelineFixture.CreateAsync();
        await f.Session.Db.Writer.RunAsync((c, tx) =>
        {
            using var file = c.Cmd("""
                INSERT INTO files(sha256, ext, md5, size, mime, phash, status, decode_state, imported_at, modified_at, disk_mtime)
                VALUES($sha, 'jpg', $md5, 1, 'image/jpeg', $ph, 'inbox', 'ok', 1, 1, 1) RETURNING id
                """, tx);
            using var known = c.Cmd("""
                INSERT INTO known_hashes(algo, hash, status, file_id, phash, do_not_reimport, first_seen)
                VALUES('sha256', $sha, 'in_library', $id, $ph, 0, 1)
                """, tx);
            var rng = new Random(7);
            var sha = new byte[32];
            var md5 = new byte[16];
            for (var i = 0; i < 500_000; i++)
            {
                rng.NextBytes(sha);
                rng.NextBytes(md5);
                var ph = rng.NextInt64();
                file.Parameters.Clear();
                file.P("$sha", sha).P("$md5", md5).P("$ph", ph);
                var id = (long)file.ExecuteScalar()!;
                known.Parameters.Clear();
                known.P("$sha", sha).P("$id", id).P("$ph", ph);
                known.ExecuteNonQuery();
            }

            return 0;
        });

        var sw = Stopwatch.StartNew();
        var index = await new NearMatchIndex(f.Session.Db, f.Session.Clock).GetAsync();
        var line = $"NearMatchIndex load: {index.Count} entries in {sw.ElapsedMilliseconds} ms, {index.ApproxBytes / 1048576.0:F1} MB";
        output.WriteLine(line);
        TestContext.Current.SendDiagnosticMessage(line);
        Assert.Equal(500_000, index.Count);
    }
}
```

- [ ] **Step 2: Run** `dotnet test --filter "FullyQualifiedName~DecoderIds|FullyQualifiedName~PixelHashRecompute"` → FAIL.

- [ ] **Step 3: Implement**

```csharp
// src/TagSystem.Core/Import/DecoderIds.cs
namespace TagSystem.Core.Import;

/// <summary>Pixel-hash decoder ids: <c>engine/version/loader</c>, e.g. <c>libvips/8.18.8/jpegload_source</c> (spec §6.1).</summary>
public static class DecoderIds
{
    public static bool TryParse(string id, out string engine, out string version, out string loader)
    {
        engine = version = loader = "";
        var parts = id.Split('/');
        if (parts.Length != 3 || parts.Any(string.IsNullOrEmpty)) return false;
        (engine, version, loader) = (parts[0], parts[1], parts[2]);
        return true;
    }

    /// <summary>Lossy decoders can change output between versions, so their pixel hashes are recomputed.</summary>
    public static bool IsLossyLoader(string loader) =>
        loader.StartsWith("jpegload", StringComparison.Ordinal) || loader.StartsWith("heifload", StringComparison.Ordinal)
        || loader.StartsWith("jxlload", StringComparison.Ordinal) || loader.StartsWith("webpload", StringComparison.Ordinal);
}
```

In `PixelHashReader`, replace the body of `IsLossyLoader` with `=> TagSystem.Core.Import.DecoderIds.IsLossyLoader(loader);`.

```csharp
// src/TagSystem.Data/Maintenance/PixelHashRecompute.cs
using TagSystem.Core.Hashing;
using TagSystem.Core.Import;
using TagSystem.Data.Library;
using TagSystem.Data.Repositories;
using TagSystem.Data.Sql;

namespace TagSystem.Data.Maintenance;

/// <summary>Recomputes pixel hashes made by an older lossy libvips decoder (spec §6.1).</summary>
public sealed class PixelHashRecompute(LibrarySession session, IMediaAnalyzer analyzer)
{
    public async Task<int> RunAsync(string currentLibvipsVersion, CancellationToken ct)
    {
        var todo = new List<(long Id, Hash256 Sha, string Ext, string Status, byte[] OldPixel)>();
        using (var c = session.Db.OpenReader())
        using (var r = c.Cmd("""
                   SELECT id, sha256, ext, status, pixel_hash, pixel_hash_decoder FROM files
                    WHERE storage='store' AND pixel_hash IS NOT NULL AND pixel_hash_decoder LIKE 'libvips/%'
                   """).ExecuteReader())
        {
            while (r.Read())
            {
                if (!DecoderIds.TryParse(r.GetString(5), out _, out var version, out var loader)) continue;
                if (version == currentLibvipsVersion || !DecoderIds.IsLossyLoader(loader)) continue;
                todo.Add((r.GetInt64(0), Hash256.FromBytes((byte[])r[1]), r.GetString(2), r.GetString(3), (byte[])r[4]));
            }
        }

        var st = session.Settings;
        var limits = new AnalysisLimits(st.PixelLimit, st.AnimationWorkCap, st.LowDetailFloor);
        var done = 0;
        foreach (var f in todo)
        {
            ct.ThrowIfCancellationRequested();
            var path = f.Status == "trashed" ? session.Layout.TrashPath(f.Sha, f.Ext) : session.Layout.StoredPath(f.Sha, f.Ext);
            if (!session.Files.Exists(path)) continue;                                     // the library check reports it
            var a = await analyzer.AnalyzeImageAsync(path, f.Ext, limits, ct);
            if (a.PixelHash is not { } px || a.PixelHashDecoder is not { } decoder) continue;
            await session.Db.Writer.RunAsync((c, tx) =>
            {
                c.Cmd("UPDATE files SET pixel_hash=$px, pixel_hash_decoder=$d WHERE id=$id", tx)
                    .P("$px", px.ToArray()).P("$d", decoder).P("$id", f.Id).ExecuteNonQuery();
                c.Cmd("DELETE FROM known_hashes WHERE algo='pixel' AND hash=$old AND file_id=$id", tx)
                    .P("$old", f.OldPixel).P("$id", f.Id).ExecuteNonQuery();
                KnownHashesRepository.Upsert(c, tx, new KnownHash(HashAlgo.Pixel, px.ToArray(), KnownHashStatus.InLibrary, f.Id, null, null, false), session.Clock.NowMs);
                return 0;
            }, ct);
            done++;
        }

        return done;
    }
}
```

- [ ] **Step 4: Run** the Step 2 command → PASS. Then `dotnet test --filter "Category=Performance" --logger "console;verbosity=detailed"` and copy the two printed lines.

- [ ] **Step 5: Write `docs/benchmarks/m1-library.md`** with the M1a section: machine (CPU, cores, RAM, OS), build (`Release`, commit), import throughput for both file kinds, near-match index load time and MB at 500k, and the 500k scan time from Task 10. Leave headings for the M1b benchmarks (first page, id list, cold start, idle RAM) with "measured in M1b".

- [ ] **Step 6: Commit** — `bash scripts/bd-save.sh && git add -A && git commit -m "M1a: pixel-hash recompute, import and index benchmarks (ts-7i5)"`

---

## Phase M1a close-out

- [ ] `dotnet build` and `dotnet test --filter "Category!=Performance"` green on Linux; Windows CI green including the NativeAOT self-test and size check.
- [ ] `bash scripts/bd-save.sh`, commit, ask the user before pushing and opening the M1a PR.
- [ ] Write the detailed M1b plan (`.internal/plans/YYYY-MM-DD-m1b-see-and-find.md`) against the merged M1a APIs.

## Phase M1b (outline; beads filed now, detailed plan later)

Each line is one bead under `ts-ahp`, in dependency order. Acceptance criteria are in each bead.

1. **ffmpeg minimal LGPL build in CI** — FFmpeg ≥ 7.1 (HEIF tile grids); pinned FFmpeg/dav1d/libjxl/zlib tarballs and build image by SHA-256; configure flags from spec §7.2; cached by config hash; outputs `ffmpeg.exe`/`ffprobe.exe` + licence/source notice into the publish folder; size check passes with ffmpeg included; the app verifies the exe hashes at start-up.
2. **Video probe and frame grab** — `IVideoProbe` (ffprobe JSON, source-generated), frame at 10% / first frame under 1 s, PNG over stdout, timeouts 10 s/20 s, process-tree kill, `unsupported` on failure; `file:` prefix and `-protocol_whitelist file,pipe`; fake runner on Linux plus an integration test when ffmpeg exists; pipeline fills `duration_ms`, `has_audio`, video pHash.
3. **Thumbnails and `thumbs.db`** — migration, `t256` from the shrink-on-load read at import (images) and from the video frame, `t768` on demand, `source_key` staleness, LRU cap for `t768`+`loop`, batched access times, Rebuild thumbnails, cache size.
4. **App: create/open library and start-up order** — first-run picker, app settings JSON, lock message, migration progress screen, newer-DB refusal, quarantine collection → staging repair → resume jobs, delayed low-priority backup/check/quick_check/recompute jobs, restore-newest-backup flow on `quick_check` failure, sync-folder banner.
5. **App: import UI** — drag and drop, Add files/folder (recursive, skip hidden/system, no junctions; queued with `JobScheduler.EnqueueManyAsync`), Ctrl+V, delete-originals option with the no-Recycle-Bin note, Jobs panel with batch reports and summary toast, disk-full banner with Resume (`JobScheduler.PauseChanged`, spec §9.1).
6. **Search parser and SQL compiler** — grammar of spec §11, hash predicates via `known_hashes` (ST-M1-9), `name:` FTS/LIKE, bare-word hint, error chips, keyset id streaming, sorts.
7. **Grid wired to search** — id streaming, visible-range tile loading, 128 MB thumbnail cache, badges, reset-on-new-search (closes `ts-ahp.1`), Inbox/All/Trash views, Del/restore.
8. **Inspector, Import review and Library check panels** — file info with sanitized names and all known hashes; review side-by-side peek with Skip/Import anyway; findings list.
9. **Settings UI** — all spec §15 settings, files-root move with progress, backup folder.
10. **M1 benchmarks and Windows smoke** — 500k synthetic library: first page < 30 ms, full id list < 200 ms, cold start < 1 s (backup due), idle RAM < 150 MB; `docs/benchmarks/m1-library.md`; `docs/windows-smoke/M1.md` (incl. sync-client detection and Recycle Bin checks).
11. **Preview loops** — background generation (GIF/animated WebP/APNG first 10 s; video 4×1 s), raw frames from ffmpeg, libvips animated WebP, LRU storage.
12. **Grid playback** — visible tiles only, one shared timer, off-UI-thread frame decode, still while scrolling, pause when minimized, Play in grid setting with Windows animation default, 64 MB frame cap test.
13. **Make a thumbnail** — dialog with time/frame slider and live preview, `thumb_time_ms`, reset, pHash unchanged.
14. **Image decode fallback via ffmpeg** (`ts-ahp.2`, spec §7.5) — for a sniffed image that libvips reports `Unsupported` (BMP, JPEG XL and, per Task 1's matrix, HEIC): one RGBA frame from ffmpeg with orientation applied feeds the pixel hash, pHash and thumbnails; decoder id `ffmpeg/<version>/<decoder>`; recompute on ffmpeg change like Task 19; fixtures from Task 1; Windows smoke item with a real iPhone HEIC. Runs after items 2 and 3.
15. **SVG thumbnails and near-match** (`ts-ahp.3`, spec §7.6) — `MediaKind.Vector` files are rendered with libvips' SVG reader **from memory only** (`svgload_source`/`svgload_buffer`; the file-path reader stays blocked, so an SVG cannot pull in other files), at a fixed size (longest side 1,024 px, transparent areas on white), under the decode memory gate and the quarantine marker; the render feeds the pHash (low-detail rule applies) and `t256`/`t768`; no pixel hash (`pixel_hash` stays null: the picture depends on render size and fonts), so exact copies are caught by SHA-256 only. Tests: a generated SVG imports with pHash and thumbnail; an SVG whose `<image href>` points at a PNG beside it renders without that PNG; a 100k-element SVG stays within the gate. Runs after item 3.

---

## Stress Test Results: M1a plan (`ts-8et`)

### Resolved Decisions
1. **SDK gate:** execution waits for a session that has the .NET SDK. The "Before you start" gate stops and asks when `dotnet --version` fails or reports below 10.0.405.
2. **Windows CI checkpoints:** push the session branch after Tasks 1, 14 and 18 so Windows CI runs the NativeAOT checks early. Ask once when execution starts; the PR still needs a separate go-ahead.
3. **Formats the bundled libvips cannot read:** Task 1 measures a format matrix on Linux and Windows NativeAOT. BMP and JPEG XL (and HEIC if the matrix shows no HEVC decoder) decode through ffmpeg in M1b (`ts-ahp.2`, spec §7.5), so the M1b ffmpeg build is FFmpeg ≥ 7.1 with libjxl.
4. **Reader allowlist:** operations libvips marks untrusted are blocked, every loader outside the allowlist is blocked, the loader libvips picks must match the sniffed type, and the quarantine marker is written before the header probe.
   - **SVG** (asked by the user): M1a sniffs and stores SVG as `MediaKind.Vector` without decoding it. M1b renders it from memory only (`ts-ahp.3`, spec §7.6) for pHash and thumbnails, with no pixel hash.
5. **Disk full:** a free-space check before each copy (file size + 256 MB reserve), `DiskFull.Is` for OS and SQLite disk-full errors, and `PauseQueueException` to pause the import job type. The banner with Resume is M1b.
6. **Crash safety tests:** named crash points through `ICrashPoints` (a no-op in the app). Task 16 stops the real code at each point, reopens the library and checks that repair leaves it consistent.
7. **Near-match index memory:** 16 bytes per entry, loaded on demand by `NearMatchIndex` while imports run and dropped after 5 idle minutes. Held newcomers are in it after a restart, and purge demotes an entry instead of removing it.
8. **Tasks 16–19 written in full:** the `findings` table goes into 0001 (nothing has shipped) and into spec §4.
9. **Seven small fixes:**
   1. Re-importing a held file ends `HeldForReview("already_held")`.
   2. A resumed job whose original is gone ends `Skipped`.
   3. `ResolveAsync` replaces sync-over-async.
   4. `EnqueueManyAsync` writes 1,000 jobs per transaction.
   5. `DecoderIds` moves to Core, so Data does not reference Media.
   6. `ISyncFolderDetector` moves to Task 17.
   7. Leftover notes are cleaned up.

### Changes Made
- Header: Windows CI checkpoints and the "Before you start" gate.
- Task 1:
  - Format fixtures and `scripts/make-format-fixtures.sh`.
  - `SelfTest.Formats` and `--self-test-formats`, plus the CI step.
  - `docs/media-formats.md`.
  - Loader allowlist and `LoaderMatches`.
- Task 5: `LibrarySession.Crash`.
- Task 6:
  - `Pause`, `Resume`, `PauseChanged` and `PauseQueueException`.
  - `EnqueueManyAsync` and `AddManyAsync`.
- Task 7: `MediaKind.Vector`, SVG sniffing and a 4 KB head.
- Task 10: the compact `HammingIndex` (`Promote`, `Demote`, `Remove`, `ApproxBytes`) and its memory budget test.
- Task 11:
  - The analyzer takes the sniffed extension.
  - The marker is written before the probe.
  - A test for a loader that does not match the sniffed type.
- Task 12:
  - `LoadPHashes` includes held newcomers.
  - `HeldStagedName` uses the new `ix_import_review_sha`.
- Task 13:
  - Free-space check, `DiskFull`, `FreeSpace` and `NearMatchIndex`.
  - Crash points and `ResolveAsync`.
  - The already-held and original-removed cases, with tests.
- Tasks 14–15: `NearMatchIndex` updates and crash points; purge demotes.
- Tasks 16–19, written in full:
  - The library check and crash tests.
  - The files-root move with `JobScheduler.HoldAsync`.
  - Sync-folder detection with `KnownClientRoots`.
  - Pixel-hash recompute, the import and index benchmarks.
- File Structure lists every new file.
- Spec:
  - M1 spec: §4 (`findings`, `ix_import_review_sha`), §6.2, §7.2, §7.5, §7.6, §9.1–§9.3, and a "Plan stress-test changes" entry.
  - Architecture spec: the Images line and a Changes entry.
- Beads:
  - New: `ts-ahp.2` and `ts-ahp.3`.
  - Updated: `ts-o51` and `ts-ces`, and the M1a task beads' acceptance criteria.

### Deferred / Parking Lot
- HEIC: whether the bundled HEIF reader has an HEVC decoder is measured by Task 1. If it does not, `ts-ahp.2` covers HEIC.
- Yandex Disk and MEGA config locations: the folder-name layer covers them until a Windows smoke run confirms where their settings live (M1b bead 10).
- A file already held for review keeps its first arrival name. A second name is not recorded.
- The plan's code has not been compiled (no SDK in this session). Expect small fixes during TDD.

### Confidence Assessment
- Overall: **High** for the design and the order of work. **Medium** for exact code until the first SDK session compiles it.
- Areas of concern:
  - NetVips under NativeAOT and the loader allowlist names on the Windows build (both proven in Task 1).
  - The Cloud Files API P/Invoke signatures (Task 18), which only Windows CI can exercise.
