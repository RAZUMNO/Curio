# M0 Foundation Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use beads-superpowers:subagent-driven-development (recommended) or beads-superpowers:executing-plans to implement this plan task-by-task. Each Task becomes a bead (`bd create -t task --parent ts-i9e`). Steps within tasks use checkbox (`- [ ]`) syntax for human readability.

**Goal:** A .NET 10 / Avalonia 12 solution that builds and tests on Linux and Windows CI, publishes a NativeAOT Windows build within the size budget, and opens a three-pane Windows 11-style shell whose custom virtualizing grid scrolls 500k placeholder tiles.

**Architecture:** Six source projects with the dependency direction enforced by a test (`App → {Data, Media, Online, AI} → Core`). Only `TagSystem.App` has code in M0: theme tokens, `.resx` strings, `VirtualizingUniformGrid`, and the shell (MVVM). One headless test project renders the real UI to PNG through Skia, so cloud sessions can look at it.

**Tech Stack:** .NET SDK 10.0.405 · Avalonia 12.2.1 (+ Desktop, Themes.Fluent, Fonts.Inter, Headless.XUnit, Skia) · CommunityToolkit.Mvvm 8.4.2 · xunit.v3 3.2.2 · GitHub Actions.

**Task beads (already filed, ordered by dependencies):** T1 `ts-mnn`, T2 `ts-dji`, T3 `ts-7yc`, T4 `ts-rul`, T5 `ts-4a0`, T6 `ts-8iz`, T7 `ts-4si`, T8 `ts-do4`, T9 `ts-c3f`. Claim them with `bd ready --parent ts-i9e`; do not create duplicates.

**Spec:** `.internal/specs/2026-12-09-tag-system-architecture-design.md` (§3, §4, §9, §11, §12 M0; ST-1, ST-2, ST-5, ST-10, ST-11). **Epic:** `ts-i9e`.

**Verified:** every code block in Tasks 2–8 was compiled and its tests run (29/29 + 3 performance) in a throwaway spike on 2026-12-09 against the exact package versions below.

## Global Constraints

- SDK pinned by `global.json`: `10.0.405`, `rollForward: latestFeature`; `TargetFramework` `net10.0`; `Nullable` enable; `TreatWarningsAsErrors` true; `LangVersion` latest.
- Central package versions (`Directory.Packages.props`): Avalonia* **12.2.1**, Avalonia.Controls.ItemsRepeater **12.0.0** (tests only, baseline), CommunityToolkit.Mvvm **8.4.2**, Microsoft.NET.Test.Sdk **18.13.0**, xunit.v3 **3.2.2**, xunit.runner.visualstudio **3.1.5** (moved to **4.0.2** on 2026-12-10 via Dependabot PR #5; all tests still discovered and passing with xunit.v3 3.2.2). **Do not move xunit.v3 to 4.x**: Avalonia.Headless.XUnit 12.2.1 is built against xunit.v3 3.2.x.
- Every non-test project: `IsAotCompatible=true`; `TagSystem.App`: `PublishAot=true`, compiled bindings by default. No reflection-based libraries (spec ST-1).
- Dependency direction (spec §4): Core references no TagSystem project; Data/Media/Online/AI reference only Core; App may reference all.
- All user-visible text lives in `src/TagSystem.App/Resources/Strings.resx` (ST-11); XAML uses `{x:Static res:Strings.Key}` or bindings.
- Visual language (spec §9): neutral token brushes, 4 px spacing grid, 1 px separators, no gradients, glassmorphism or emoji; Segoe UI Variable on Windows, bundled Inter elsewhere and in tests.
- Install size of the win-x64 NativeAOT publish ≤ **120 MB**, symbols excluded (ST-5).
- Grid budgets (headless, 500k items, 1280×800): **< 8 ms** per 120 px scroll step, **< 16 ms** per 800 px step. These are reported, not gating, in CI because of runner timing noise; real 60 fps is confirmed in the Windows smoke checklist.
- No live network in tests. Commit messages carry the bead ID; run `bash scripts/bd-save.sh` before every commit (CLAUDE.md).
- Deliberate M0 scope decision: only `tests/TagSystem.App.Tests` is created now. `TagSystem.Core.Tests`, `Data.Tests`, `Media.Tests`, `Online.Tests` and `AI.Tests` are created by the first milestone that puts code in those projects (M1+), so there are no empty test projects.

## File Structure

```
global.json, Directory.Build.props, Directory.Packages.props, .editorconfig, .gitignore (append), TagSystem.slnx
scripts/dotnet-setup.sh            install the pinned SDK in a fresh container
scripts/check-publish-size.sh      install-size gate (CI)
.github/workflows/ci.yml           Linux + Windows build/test, AOT publish, size check, artifacts
.github/dependabot.yml             NuGet + Actions updates
src/TagSystem.{Core,Data,Media,Online,AI}/*.csproj   empty libraries (code arrives in M1+)
src/TagSystem.App/
  TagSystem.App.csproj, app.manifest, Program.cs, App.axaml(.cs), StartupOptions.cs
  Resources/Strings.resx           all UI strings (generated Strings class)
  Themes/Tokens.axaml              design tokens (dark/light brushes, spacing, font)
  Controls/VirtualizingUniformGrid.cs
  ViewModels/NavItem.cs, ViewModels/MainWindowViewModel.cs
  Views/MainWindow.axaml(.cs)
tests/TagSystem.App.Tests/
  TagSystem.App.Tests.csproj, TestAppBuilder.cs, RepoPaths.cs, Snapshots.cs, GridHost.cs
  ArchitectureTests.cs, LocalizationTests.cs, ThemeTokenTests.cs, SnapshotHarnessTests.cs,
  VirtualizingUniformGridTests.cs, GridPerformanceTests.cs, StartupOptionsTests.cs, MainWindowTests.cs
docs/benchmarks/m0-grid.md, docs/windows-smoke/M0.md
```

---

### Task 1: Toolchain and repository conventions

**Files:**
- Create: `global.json`, `Directory.Build.props`, `Directory.Packages.props`, `.editorconfig`, `scripts/dotnet-setup.sh`, `TagSystem.slnx`
- Modify: `.gitignore` (append build outputs)

**Interfaces:**
- Produces: `dotnet` (SDK 10.0.4xx) on PATH; central package versions that every later `PackageReference` uses without a `Version`; `TagSystem.slnx` that later tasks add projects to.

**Acceptance Criteria:**
- `bash scripts/dotnet-setup.sh` is idempotent and leaves `dotnet --version` printing `10.0.4xx`.
- `dotnet sln TagSystem.slnx list` succeeds.
- `bin/`, `obj/`, `artifacts/`, `TestResults/` are git-ignored.

- [ ] **Step 1: Write `global.json`**

```json
{
  "sdk": {
    "version": "10.0.405",
    "rollForward": "latestFeature"
  }
}
```

- [ ] **Step 2: Write `scripts/dotnet-setup.sh`** (then `chmod +x scripts/dotnet-setup.sh`)

```bash
#!/usr/bin/env bash
# Install the .NET SDK pinned in global.json when it is missing (fresh cloud containers).
# Safe to run repeatedly. Installs to /usr/local/share/dotnet when writable, else ~/.dotnet.
set -euo pipefail
cd "$(dirname "$0")/.."

if command -v dotnet >/dev/null 2>&1 && dotnet --list-sdks | grep -q '^10\.0\.'; then
  dotnet --version
  exit 0
fi

dir=/usr/local/share/dotnet
if ! mkdir -p "$dir" 2>/dev/null || [ ! -w "$dir" ]; then
  dir="$HOME/.dotnet"
fi

installer="$(mktemp)"
curl -sSL https://dot.net/v1/dotnet-install.sh -o "$installer"
bash "$installer" --jsonfile global.json --install-dir "$dir" >/dev/null
rm -f "$installer"

if [ -w /usr/local/bin ]; then
  ln -sf "$dir/dotnet" /usr/local/bin/dotnet
  dotnet --version
else
  echo "Add to PATH: export DOTNET_ROOT=$dir PATH=$dir:\$PATH"
  "$dir/dotnet" --version
fi
```

- [ ] **Step 3: Run it and verify**

Run: `bash scripts/dotnet-setup.sh && bash scripts/dotnet-setup.sh`
Expected: both runs print `10.0.405` (or a later 10.0.4xx); the second returns immediately.

- [ ] **Step 4: Write `Directory.Build.props`**

```xml
<Project>
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <LangVersion>latest</LangVersion>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
    <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
    <Deterministic>true</Deterministic>
    <!-- Keep only English satellite assemblies from packages (install-size budget, ST-5). -->
    <SatelliteResourceLanguages>en</SatelliteResourceLanguages>
  </PropertyGroup>

  <!-- ST-1: trim/AOT analyzers on every shipping project; warnings are errors. -->
  <PropertyGroup Condition="!$(MSBuildProjectName.EndsWith('.Tests'))">
    <IsAotCompatible>true</IsAotCompatible>
  </PropertyGroup>
</Project>
```

- [ ] **Step 5: Write `Directory.Packages.props`**

```xml
<Project>
  <PropertyGroup>
    <ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally>
  </PropertyGroup>
  <ItemGroup>
    <PackageVersion Include="Avalonia" Version="12.2.1" />
    <PackageVersion Include="Avalonia.Desktop" Version="12.2.1" />
    <PackageVersion Include="Avalonia.Themes.Fluent" Version="12.2.1" />
    <PackageVersion Include="Avalonia.Fonts.Inter" Version="12.2.1" />
    <PackageVersion Include="Avalonia.Headless.XUnit" Version="12.2.1" />
    <PackageVersion Include="Avalonia.Skia" Version="12.2.1" />
    <PackageVersion Include="Avalonia.Controls.ItemsRepeater" Version="12.0.0" />
    <PackageVersion Include="CommunityToolkit.Mvvm" Version="8.4.2" />
    <PackageVersion Include="Microsoft.NET.Test.Sdk" Version="18.13.0" />
    <!-- Avalonia.Headless.XUnit 12.2.1 targets xunit.v3 3.2.x: do not upgrade to 4.x. -->
    <PackageVersion Include="xunit.v3" Version="3.2.2" />
    <PackageVersion Include="xunit.runner.visualstudio" Version="3.1.5" />
  </ItemGroup>
</Project>
```

- [ ] **Step 6: Write `.editorconfig`**

```ini
root = true

[*]
charset = utf-8
end_of_line = lf
insert_final_newline = true
trim_trailing_whitespace = true
indent_style = space
indent_size = 4

[*.{csproj,props,targets,axaml,xml,resx,json,yml,yaml,slnx,manifest}]
indent_size = 2

[*.cs]
csharp_style_namespace_declarations = file_scoped:suggestion
dotnet_sort_system_directives_first = true
csharp_style_var_for_built_in_types = true:suggestion
```

- [ ] **Step 7: Append to `.gitignore`**

```gitignore

# .NET build output
bin/
obj/
artifacts/
TestResults/
*.user
.vs/
.idea/
```

- [ ] **Step 8: Create the solution and verify**

Run: `dotnet new sln --name TagSystem && dotnet sln TagSystem.slnx list`
Expected: `TagSystem.slnx` created; `list` prints `No projects found in the solution.`

- [ ] **Step 9: Commit**

```bash
bash scripts/bd-save.sh
git add global.json Directory.Build.props Directory.Packages.props .editorconfig .gitignore scripts/dotnet-setup.sh TagSystem.slnx .beads/
git commit -m "M0: toolchain and repo conventions (ts-mnn)"
```

---

### Task 2: Solution skeleton and architecture test

**Files:**
- Create: `src/TagSystem.{Core,Data,Media,Online,AI}/TagSystem.*.csproj`
- Create: `src/TagSystem.App/TagSystem.App.csproj`, `app.manifest`, `Program.cs`, `App.axaml`, `App.axaml.cs` (temporary; replaced in Tasks 5 and 8)
- Create: `tests/TagSystem.App.Tests/TagSystem.App.Tests.csproj`, `TestAppBuilder.cs`, `RepoPaths.cs`, `ArchitectureTests.cs`

**Interfaces:**
- Produces: `RepoPaths.Root/Src/AppSource/Snapshots` (static string properties) used by Tasks 4, 6, 8; `TestAppBuilder.BuildAvaloniaApp()` (headless Skia + Inter) used by every `[AvaloniaFact]`; `Program.BuildAvaloniaApp()`.

**Acceptance Criteria:**
- `dotnet build` succeeds with zero warnings on Linux.
- `ArchitectureTests` pass: each `src` project references only allowed projects, and every `src` folder is covered.

- [ ] **Step 1: Write the failing test.** Create the test project and its three files.

`tests/TagSystem.App.Tests/TagSystem.App.Tests.csproj`:

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <IsPackable>false</IsPackable>
    <IsTestProject>true</IsTestProject>
    <RootNamespace>TagSystem.App.Tests</RootNamespace>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="Microsoft.NET.Test.Sdk" />
    <PackageReference Include="xunit.v3" />
    <PackageReference Include="xunit.runner.visualstudio" />
    <PackageReference Include="Avalonia.Headless.XUnit" />
    <PackageReference Include="Avalonia.Skia" />
    <PackageReference Include="Avalonia.Controls.ItemsRepeater" />
  </ItemGroup>
  <ItemGroup>
    <ProjectReference Include="..\..\src\TagSystem.App\TagSystem.App.csproj" />
  </ItemGroup>
</Project>
```

`tests/TagSystem.App.Tests/TestAppBuilder.cs`:

```csharp
using Avalonia;
using Avalonia.Headless;
using Avalonia.Media;

[assembly: AvaloniaTestApplication(typeof(TagSystem.App.Tests.TestAppBuilder))]

namespace TagSystem.App.Tests;

public static class TestAppBuilder
{
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>()
        .UseSkia()
        .WithInterFont()
        .With(new FontManagerOptions { DefaultFamilyName = "avares://Avalonia.Fonts.Inter/Assets#Inter" })
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}
```

`tests/TagSystem.App.Tests/RepoPaths.cs`:

```csharp
namespace TagSystem.App.Tests;

/// <summary>Locates the repository root (the folder holding TagSystem.slnx) from the test binaries.</summary>
internal static class RepoPaths
{
    public static string Root { get; } = FindRoot();

    public static string Src => Path.Combine(Root, "src");

    public static string AppSource => Path.Combine(Src, "TagSystem.App");

    public static string Snapshots => Path.Combine(Root, "artifacts", "snapshots");

    private static string FindRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "TagSystem.slnx")))
            {
                return dir.FullName;
            }
        }

        throw new InvalidOperationException($"TagSystem.slnx not found above {AppContext.BaseDirectory}");
    }
}
```

`tests/TagSystem.App.Tests/ArchitectureTests.cs`:

```csharp
using System.Xml.Linq;
using Xunit;

namespace TagSystem.App.Tests;

/// <summary>Enforces spec §4: App → {Online, Media, AI, Data} → Core; Core references nothing.</summary>
public class ArchitectureTests
{
    private static readonly Dictionary<string, string[]> Allowed = new()
    {
        ["TagSystem.Core"] = [],
        ["TagSystem.Data"] = ["TagSystem.Core"],
        ["TagSystem.Media"] = ["TagSystem.Core"],
        ["TagSystem.Online"] = ["TagSystem.Core"],
        ["TagSystem.AI"] = ["TagSystem.Core"],
        ["TagSystem.App"] = ["TagSystem.Core", "TagSystem.Data", "TagSystem.Media", "TagSystem.Online", "TagSystem.AI"],
    };

    public static TheoryData<string> Projects => new(Allowed.Keys);

    [Theory]
    [MemberData(nameof(Projects))]
    public void Project_references_follow_the_dependency_direction(string project)
    {
        var csproj = Path.Combine(RepoPaths.Src, project, project + ".csproj");
        var references = XDocument.Load(csproj).Descendants("ProjectReference")
            .Select(e => Path.GetFileNameWithoutExtension(e.Attribute("Include")!.Value.Replace('\\', '/')))
            .ToArray();

        Assert.Empty(references.Except(Allowed[project]));
    }

    [Fact]
    public void Every_source_project_is_covered()
    {
        var onDisk = Directory.EnumerateDirectories(RepoPaths.Src).Select(Path.GetFileName).Order().ToArray();
        Assert.Equal(Allowed.Keys.Order().ToArray(), onDisk);
    }
}
```

- [ ] **Step 2: Run to verify it fails**

Run: `dotnet sln add tests/TagSystem.App.Tests/TagSystem.App.Tests.csproj && dotnet test`
Expected: FAIL, because restore cannot find `src/TagSystem.App/TagSystem.App.csproj`.

- [ ] **Step 3: Create the five libraries**

`src/TagSystem.Core/TagSystem.Core.csproj`:

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <RootNamespace>TagSystem.Core</RootNamespace>
  </PropertyGroup>
</Project>
```

`src/TagSystem.Data/TagSystem.Data.csproj` (and identically `TagSystem.Media`, `TagSystem.Online`, `TagSystem.AI`, changing only `RootNamespace`):

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <RootNamespace>TagSystem.Data</RootNamespace>
  </PropertyGroup>
  <ItemGroup>
    <ProjectReference Include="..\TagSystem.Core\TagSystem.Core.csproj" />
  </ItemGroup>
</Project>
```

- [ ] **Step 4: Create the App project**

`src/TagSystem.App/TagSystem.App.csproj` (final form; the `.resx` block is a no-op until Task 4 adds the file):

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>WinExe</OutputType>
    <RootNamespace>TagSystem.App</RootNamespace>
    <PublishAot>true</PublishAot>
    <AvaloniaUseCompiledBindingsByDefault>true</AvaloniaUseCompiledBindingsByDefault>
    <ApplicationManifest>app.manifest</ApplicationManifest>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="Avalonia" />
    <PackageReference Include="Avalonia.Desktop" />
    <PackageReference Include="Avalonia.Themes.Fluent" />
    <PackageReference Include="Avalonia.Fonts.Inter" />
    <PackageReference Include="CommunityToolkit.Mvvm" />
  </ItemGroup>
  <ItemGroup>
    <ProjectReference Include="..\TagSystem.Core\TagSystem.Core.csproj" />
    <ProjectReference Include="..\TagSystem.Data\TagSystem.Data.csproj" />
    <ProjectReference Include="..\TagSystem.Media\TagSystem.Media.csproj" />
    <ProjectReference Include="..\TagSystem.Online\TagSystem.Online.csproj" />
    <ProjectReference Include="..\TagSystem.AI\TagSystem.AI.csproj" />
  </ItemGroup>
  <ItemGroup>
    <EmbeddedResource Update="Resources\Strings.resx">
      <Generator>MSBuild:Compile</Generator>
      <StronglyTypedFileName>$(IntermediateOutputPath)Strings.Designer.cs</StronglyTypedFileName>
      <StronglyTypedLanguage>CSharp</StronglyTypedLanguage>
      <StronglyTypedNamespace>TagSystem.App.Resources</StronglyTypedNamespace>
      <StronglyTypedClassName>Strings</StronglyTypedClassName>
      <PublicClass>true</PublicClass>
    </EmbeddedResource>
  </ItemGroup>
</Project>
```

`src/TagSystem.App/app.manifest` (Windows: long paths per ST-2, per-monitor DPI):

```xml
<?xml version="1.0" encoding="utf-8"?>
<assembly manifestVersion="1.0" xmlns="urn:schemas-microsoft-com:asm.v1">
  <assemblyIdentity version="1.0.0.0" name="TagSystem.App" />
  <compatibility xmlns="urn:schemas-microsoft-com:compatibility.v1">
    <application>
      <supportedOS Id="{8e0f7a12-bfb3-4fe8-b9a5-48fd50a15a9a}" />
    </application>
  </compatibility>
  <application xmlns="urn:schemas-microsoft-com:asm.v3">
    <windowsSettings>
      <longPathAware xmlns="http://schemas.microsoft.com/SMI/2016/WindowsSettings">true</longPathAware>
      <dpiAwareness xmlns="http://schemas.microsoft.com/SMI/2016/WindowsSettings">PerMonitorV2</dpiAwareness>
    </windowsSettings>
  </application>
</assembly>
```

`src/TagSystem.App/Program.cs` (final):

```csharp
using Avalonia;

namespace TagSystem.App;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args) =>
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
}
```

`src/TagSystem.App/App.axaml` (temporary, replaced in Task 5):

```xml
<Application xmlns="https://github.com/avaloniaui"
             xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
             x:Class="TagSystem.App.App"
             RequestedThemeVariant="Default">
  <Application.Styles>
    <FluentTheme />
  </Application.Styles>
</Application>
```

`src/TagSystem.App/App.axaml.cs` (temporary, replaced in Task 8):

```csharp
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;

namespace TagSystem.App;

public partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.MainWindow = new Window();
        }

        base.OnFrameworkInitializationCompleted();
    }
}
```

- [ ] **Step 5: Add the projects to the solution**

Run: `for p in Core Data Media Online AI App; do dotnet sln add src/TagSystem.$p/TagSystem.$p.csproj; done`

- [ ] **Step 6: Run the tests and verify they pass**

Run: `dotnet build && dotnet test`
Expected: build with 0 warnings; `Passed! - Failed: 0, Passed: 7`.

- [ ] **Step 7: Commit**

```bash
bash scripts/bd-save.sh
git add src tests TagSystem.slnx .beads/
git commit -m "M0: solution skeleton and architecture test (ts-dji)"
```

---

### Task 3: CI, install-size gate, Dependabot

**Files:**
- Create: `scripts/check-publish-size.sh`, `.github/workflows/ci.yml`, `.github/dependabot.yml`

**Interfaces:**
- Consumes: `TagSystem.slnx`, `src/TagSystem.App/TagSystem.App.csproj` (Task 2).
- Produces: CI artifacts `TagSystem-win-x64` (NativeAOT build) and `snapshots-<os>` (PNG UI renders from Task 6 on).

**Acceptance Criteria:**
- `check-publish-size.sh` exits 1 above the budget and 0 within it, ignoring `*.pdb`.
- On push, the `build-test` job is green on `ubuntu-latest` and `windows-latest`, the Windows job's NativeAOT publish succeeds, and the size check passes (≤ 120 MB).

- [ ] **Step 1: Write the failing self-test for the size script**

Run:
```bash
t=$(mktemp -d) && head -c 2097152 /dev/zero > "$t/app.bin" && head -c 5242880 /dev/zero > "$t/app.pdb"
bash scripts/check-publish-size.sh "$t" 1; echo "exit=$?"
```
Expected: `No such file or directory` (the script doesn't exist yet), `exit=127`.

- [ ] **Step 2: Write `scripts/check-publish-size.sh`** (then `chmod +x`)

```bash
#!/usr/bin/env bash
# Fail when a publish folder exceeds the install-size budget (spec §3, ST-5).
# Debug symbols (*.pdb) are not shipped, so they are excluded.
# Usage: scripts/check-publish-size.sh <publish-dir> <budget-MB>
set -euo pipefail
dir=${1:?usage: check-publish-size.sh <publish-dir> <budget-MB>}
budget=${2:?usage: check-publish-size.sh <publish-dir> <budget-MB>}

bytes=$(find "$dir" -type f ! -name '*.pdb' -exec stat -c %s {} + | awk '{ s += $1 } END { print s + 0 }')
mb=$(awk -v b="$bytes" 'BEGIN { printf "%.1f", b / 1048576 }')
echo "Install size: ${mb} MB (budget ${budget} MB, symbols excluded)"

if awk -v m="$mb" -v l="$budget" 'BEGIN { exit !(m > l) }'; then
  echo "::error::Install size ${mb} MB exceeds the ${budget} MB budget"
  exit 1
fi
```

- [ ] **Step 3: Run the self-test and verify it passes**

Run: `bash scripts/check-publish-size.sh "$t" 1; echo "exit=$?"; bash scripts/check-publish-size.sh "$t" 3; echo "exit=$?"; rm -rf "$t"`
Expected: `Install size: 2.0 MB (budget 1 MB …)`, the error line, `exit=1`; then `Install size: 2.0 MB (budget 3 MB …)`, `exit=0`. The 5 MB `.pdb` is not counted.

- [ ] **Step 4: Write `.github/workflows/ci.yml`**

```yaml
name: CI

on:
  push:
    branches: [main, "claude/**"]
  pull_request:

permissions:
  contents: read

concurrency:
  group: ci-${{ github.ref }}
  cancel-in-progress: true

env:
  DOTNET_NOLOGO: "true"
  DOTNET_CLI_TELEMETRY_OPTOUT: "true"

jobs:
  build-test:
    strategy:
      fail-fast: false
      matrix:
        os: [ubuntu-latest, windows-latest]
    runs-on: ${{ matrix.os }}
    steps:
      - uses: actions/checkout@v4

      - uses: actions/setup-dotnet@v4
        with:
          global-json-file: global.json

      - name: Restore
        run: dotnet restore

      - name: Build
        run: dotnet build --no-restore -c Release

      - name: Test
        run: dotnet test --no-build -c Release --filter "Category!=Performance"

      - name: Performance (reported, not gating)
        continue-on-error: true
        run: dotnet test --no-build -c Release --filter "Category=Performance" --logger "console;verbosity=detailed"

      - name: Upload UI snapshots
        if: always()
        uses: actions/upload-artifact@v4
        with:
          name: snapshots-${{ matrix.os }}
          path: artifacts/snapshots
          if-no-files-found: ignore

      - name: Publish NativeAOT (win-x64)
        if: runner.os == 'Windows'
        run: dotnet publish src/TagSystem.App/TagSystem.App.csproj -c Release -r win-x64 -o artifacts/publish/win-x64

      - name: Check install size
        if: runner.os == 'Windows'
        shell: bash
        run: bash scripts/check-publish-size.sh artifacts/publish/win-x64 120

      - name: Upload Windows build
        if: runner.os == 'Windows'
        uses: actions/upload-artifact@v4
        with:
          name: TagSystem-win-x64
          path: |
            artifacts/publish/win-x64
            !artifacts/publish/win-x64/**/*.pdb
```

- [ ] **Step 5: Write `.github/dependabot.yml`**

```yaml
version: 2
updates:
  - package-ecosystem: nuget
    directory: "/"
    schedule:
      interval: weekly
    groups:
      avalonia:
        patterns: ["Avalonia*"]
    ignore:
      # Avalonia.Headless.XUnit pins xunit.v3 3.x; revisit when Avalonia moves.
      - dependency-name: "xunit.v3"
        update-types: ["version-update:semver-major"]
  - package-ecosystem: github-actions
    directory: "/"
    schedule:
      interval: weekly
```

- [ ] **Step 6: Commit, push and verify CI**

```bash
bash scripts/bd-save.sh
git add scripts/check-publish-size.sh .github .beads/
git commit -m "M0: CI with NativeAOT publish and install-size gate (ts-7yc)"
git push -u origin "$(git branch --show-current)"
```

Then poll the run (it takes about 5–10 min):
```bash
gh api "repos/RAZUMNO/Tag-System/actions/runs?branch=$(git branch --show-current)&per_page=1" --jq '.workflow_runs[0] | {status, conclusion, html_url}'
```
Expected: `conclusion: "success"`. On failure, read the job log (`gh api repos/RAZUMNO/Tag-System/actions/runs/<id>/jobs --jq '.jobs[] | {name, conclusion}'`) and fix before moving on. An AOT warning on Windows is a real defect (ST-1); never suppress it.

---

### Task 4: Localization infrastructure

**Files:**
- Create: `src/TagSystem.App/Resources/Strings.resx`
- Test: `tests/TagSystem.App.Tests/LocalizationTests.cs`

**Interfaces:**
- Produces: generated `TagSystem.App.Resources.Strings` with static string properties `AppTitle`, `NavInbox`, `NavAllFiles`, `NavFolders`, `NavSmartFolders`, `NavDownloads`, `SearchPlaceholder`, `EmptyLibrary`, `InspectorEmpty`, `StatusItemCount` (format string `{0:N0} files`).

**Acceptance Criteria:**
- `Strings.AppTitle == "Tag-System"`; `StatusItemCount` formats 1234 as `1,234 files` (invariant culture).
- No `.axaml` file contains a literal user-visible attribute (`Text`, `Title`, `Content`, `Header`, `PlaceholderText`, `Watermark`, `ToolTip.Tip`).

- [ ] **Step 1: Write the failing test**

`tests/TagSystem.App.Tests/LocalizationTests.cs`:

```csharp
using System.Text.RegularExpressions;
using TagSystem.App.Resources;
using Xunit;

namespace TagSystem.App.Tests;

public partial class LocalizationTests
{
    [Fact]
    public void Generated_strings_class_resolves_values()
    {
        Assert.Equal("Tag-System", Strings.AppTitle);
        Assert.Equal("1,234 files", string.Format(System.Globalization.CultureInfo.InvariantCulture, Strings.StatusItemCount, 1234));
    }

    // User-visible attributes must come from Strings.resx ({x:Static res:Strings.X}) or a binding.
    [GeneratedRegex("""\b(Text|Title|Content|Header|PlaceholderText|Watermark|ToolTip\.Tip)="(?!\{)([^"]*[A-Za-z][^"]*)" """)]
    private static partial Regex LiteralAttribute();

    [Fact]
    public void Axaml_files_contain_no_hard_coded_user_visible_text()
    {
        var violations = Directory.EnumerateFiles(RepoPaths.AppSource, "*.axaml", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
            .SelectMany(f => File.ReadLines(f).Select((line, i) => (f, i, line)))
            .Where(x => LiteralAttribute().IsMatch(x.line + " "))
            .Select(x => $"{Path.GetFileName(x.f)}:{x.i + 1}: {x.line.Trim()}")
            .ToList();

        Assert.True(violations.Count == 0, "Hard-coded UI text (move it to Strings.resx):\n" + string.Join('\n', violations));
    }
}
```

- [ ] **Step 2: Run to verify it fails**

Run: `dotnet test --filter "FullyQualifiedName~LocalizationTests"`
Expected: FAIL to compile with `The type or namespace name 'Resources' does not exist in the namespace 'TagSystem.App'`.

- [ ] **Step 3: Write `src/TagSystem.App/Resources/Strings.resx`**

```xml
<?xml version="1.0" encoding="utf-8"?>
<root>
  <resheader name="resmimetype"><value>text/microsoft-resx</value></resheader>
  <resheader name="version"><value>2.0</value></resheader>
  <resheader name="reader"><value>System.Resources.ResXResourceReader, System.Windows.Forms, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089</value></resheader>
  <resheader name="writer"><value>System.Resources.ResXResourceWriter, System.Windows.Forms, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089</value></resheader>
  <data name="AppTitle" xml:space="preserve"><value>Tag-System</value></data>
  <data name="NavInbox" xml:space="preserve"><value>Inbox</value></data>
  <data name="NavAllFiles" xml:space="preserve"><value>All files</value></data>
  <data name="NavFolders" xml:space="preserve"><value>Folders</value></data>
  <data name="NavSmartFolders" xml:space="preserve"><value>Smart folders</value></data>
  <data name="NavDownloads" xml:space="preserve"><value>Downloads</value></data>
  <data name="SearchPlaceholder" xml:space="preserve"><value>Search tags, e.g. artist:name -sketch</value></data>
  <data name="EmptyLibrary" xml:space="preserve"><value>No files yet. Drop files here to import them.</value></data>
  <data name="InspectorEmpty" xml:space="preserve"><value>Select a file to see its details.</value></data>
  <data name="StatusItemCount" xml:space="preserve"><value>{0:N0} files</value></data>
</root>
```

- [ ] **Step 4: Run the tests and verify they pass**

Run: `dotnet test --filter "FullyQualifiedName~LocalizationTests"`
Expected: `Passed: 2`.

- [ ] **Step 5: Commit**

```bash
bash scripts/bd-save.sh
git add src/TagSystem.App/Resources tests/TagSystem.App.Tests/LocalizationTests.cs .beads/
git commit -m "M0: resx localization with hard-coded-text lint (ts-rul)"
```

---

### Task 5: Design tokens and typography

**Files:**
- Create: `src/TagSystem.App/Themes/Tokens.axaml`
- Modify: `src/TagSystem.App/App.axaml` (replace the temporary version)
- Test: `tests/TagSystem.App.Tests/ThemeTokenTests.cs`

**Interfaces:**
- Produces resource keys. Theme-dependent brushes: `SurfaceBaseBrush`, `SurfaceRaisedBrush`, `SeparatorBrush`, `TextPrimaryBrush`, `TextSecondaryBrush`, `TilePlaceholderBrush`, `Namespace{Artist,Character,Copyright,General,Meta}Brush`. Shared values: `Space1/2/3/4/6` (double), `PanePadding` (Thickness), `TileRadius` (CornerRadius), `SidebarWidth`, `InspectorWidth`, `TileSize` (double), `ContentControlThemeFontFamily`.

**Acceptance Criteria:**
- Every token resolves in both the Dark and Light variants.
- All spacing tokens and `TileSize` are multiples of 4.

- [ ] **Step 1: Write the failing test**

`tests/TagSystem.App.Tests/ThemeTokenTests.cs`:

```csharp
using Avalonia;
using Avalonia.Headless.XUnit;
using Avalonia.Styling;
using Xunit;

namespace TagSystem.App.Tests;

public class ThemeTokenTests
{
    private static readonly string[] ThemedKeys =
    [
        "SurfaceBaseBrush", "SurfaceRaisedBrush", "SeparatorBrush", "TextPrimaryBrush", "TextSecondaryBrush",
        "TilePlaceholderBrush", "NamespaceArtistBrush", "NamespaceCharacterBrush", "NamespaceCopyrightBrush",
        "NamespaceGeneralBrush", "NamespaceMetaBrush",
    ];

    private static readonly string[] SharedKeys =
    [
        "Space1", "Space2", "Space3", "Space4", "Space6", "PanePadding", "TileRadius", "SidebarWidth",
        "InspectorWidth", "TileSize", "ContentControlThemeFontFamily",
    ];

    [AvaloniaTheory]
    [InlineData("dark")]
    [InlineData("light")]
    public void Every_token_resolves(string variant)
    {
        var theme = variant == "dark" ? ThemeVariant.Dark : ThemeVariant.Light;
        foreach (var key in ThemedKeys.Concat(SharedKeys))
        {
            Assert.True(Application.Current!.TryGetResource(key, theme, out var value) && value is not null, $"{key} missing in {variant}");
        }
    }

    [AvaloniaFact]
    public void Spacing_follows_the_4px_grid()
    {
        foreach (var key in new[] { "Space1", "Space2", "Space3", "Space4", "Space6", "TileSize" })
        {
            Application.Current!.TryGetResource(key, ThemeVariant.Dark, out var value);
            Assert.Equal(0, (double)value! % 4);
        }
    }
}
```

- [ ] **Step 2: Run to verify it fails**

Run: `dotnet test --filter "FullyQualifiedName~ThemeTokenTests"`
Expected: FAIL with `SurfaceBaseBrush missing in dark`.

- [ ] **Step 3: Write `src/TagSystem.App/Themes/Tokens.axaml`**

```xml
<ResourceDictionary xmlns="https://github.com/avaloniaui"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
  <!-- Design tokens (spec §9). Neutral chrome; content supplies the colour. -->
  <ResourceDictionary.ThemeDictionaries>
    <ResourceDictionary x:Key="Dark">
      <SolidColorBrush x:Key="SurfaceBaseBrush" Color="#FF1B1B1C" />
      <SolidColorBrush x:Key="SurfaceRaisedBrush" Color="#FF232325" />
      <SolidColorBrush x:Key="SeparatorBrush" Color="#FF323235" />
      <SolidColorBrush x:Key="TextPrimaryBrush" Color="#FFEDEDEF" />
      <SolidColorBrush x:Key="TextSecondaryBrush" Color="#FF9C9CA3" />
      <SolidColorBrush x:Key="TilePlaceholderBrush" Color="#FF2A2A2D" />
      <SolidColorBrush x:Key="NamespaceArtistBrush" Color="#FFD98A80" />
      <SolidColorBrush x:Key="NamespaceCharacterBrush" Color="#FF8CC196" />
      <SolidColorBrush x:Key="NamespaceCopyrightBrush" Color="#FFB89BD6" />
      <SolidColorBrush x:Key="NamespaceGeneralBrush" Color="#FF8DAFD8" />
      <SolidColorBrush x:Key="NamespaceMetaBrush" Color="#FFD6AE74" />
    </ResourceDictionary>
    <ResourceDictionary x:Key="Light">
      <SolidColorBrush x:Key="SurfaceBaseBrush" Color="#FFFAFAFA" />
      <SolidColorBrush x:Key="SurfaceRaisedBrush" Color="#FFF2F2F3" />
      <SolidColorBrush x:Key="SeparatorBrush" Color="#FFE0E0E3" />
      <SolidColorBrush x:Key="TextPrimaryBrush" Color="#FF1B1B1C" />
      <SolidColorBrush x:Key="TextSecondaryBrush" Color="#FF5E5E66" />
      <SolidColorBrush x:Key="TilePlaceholderBrush" Color="#FFE6E6E9" />
      <SolidColorBrush x:Key="NamespaceArtistBrush" Color="#FFA8473B" />
      <SolidColorBrush x:Key="NamespaceCharacterBrush" Color="#FF3E7D4B" />
      <SolidColorBrush x:Key="NamespaceCopyrightBrush" Color="#FF7350A0" />
      <SolidColorBrush x:Key="NamespaceGeneralBrush" Color="#FF3F6A9E" />
      <SolidColorBrush x:Key="NamespaceMetaBrush" Color="#FF8F6420" />
    </ResourceDictionary>
  </ResourceDictionary.ThemeDictionaries>

  <!-- 4 px spacing grid -->
  <x:Double x:Key="Space1">4</x:Double>
  <x:Double x:Key="Space2">8</x:Double>
  <x:Double x:Key="Space3">12</x:Double>
  <x:Double x:Key="Space4">16</x:Double>
  <x:Double x:Key="Space6">24</x:Double>
  <Thickness x:Key="PanePadding">12</Thickness>
  <CornerRadius x:Key="TileRadius">4</CornerRadius>
  <x:Double x:Key="SidebarWidth">220</x:Double>
  <x:Double x:Key="InspectorWidth">300</x:Double>
  <x:Double x:Key="TileSize">168</x:Double>

  <!-- Segoe UI Variable on Windows; bundled Inter everywhere else (and in tests). -->
  <FontFamily x:Key="ContentControlThemeFontFamily">Segoe UI Variable Text, Segoe UI, avares://Avalonia.Fonts.Inter/Assets#Inter</FontFamily>
</ResourceDictionary>
```

- [ ] **Step 4: Replace `src/TagSystem.App/App.axaml`** (final)

```xml
<Application xmlns="https://github.com/avaloniaui"
             xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
             x:Class="TagSystem.App.App"
             RequestedThemeVariant="Default">
  <Application.Resources>
    <ResourceDictionary>
      <ResourceDictionary.MergedDictionaries>
        <ResourceInclude Source="avares://TagSystem.App/Themes/Tokens.axaml" />
      </ResourceDictionary.MergedDictionaries>
    </ResourceDictionary>
  </Application.Resources>
  <Application.Styles>
    <FluentTheme />
  </Application.Styles>
</Application>
```

- [ ] **Step 5: Run the tests and verify they pass**

Run: `dotnet test --filter "FullyQualifiedName~ThemeTokenTests"`
Expected: `Passed: 3`.

- [ ] **Step 6: Commit**

```bash
bash scripts/bd-save.sh
git add src/TagSystem.App/Themes src/TagSystem.App/App.axaml tests/TagSystem.App.Tests/ThemeTokenTests.cs .beads/
git commit -m "M0: design tokens and typography (ts-4a0)"
```

---

### Task 6: Headless snapshot harness

**Files:**
- Create: `tests/TagSystem.App.Tests/Snapshots.cs`
- Test: `tests/TagSystem.App.Tests/SnapshotHarnessTests.cs`

**Interfaces:**
- Consumes: `RepoPaths.Snapshots` (Task 2).
- Produces: `Snapshots.Capture(TopLevel topLevel, string name) → WriteableBitmap` (saves `artifacts/snapshots/{name}.png`) and `Snapshots.DistinctColors(WriteableBitmap bitmap, int max = 16) → int`.

**Acceptance Criteria:**
- Capturing a shown window writes `artifacts/snapshots/harness-selftest.png`, with at least 3 distinct colours sampled.
- CI uploads `artifacts/snapshots` as `snapshots-<os>` (configured in Task 3).

- [ ] **Step 1: Write the failing test**

`tests/TagSystem.App.Tests/SnapshotHarnessTests.cs`:

```csharp
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Threading;
using Xunit;

namespace TagSystem.App.Tests;

public class SnapshotHarnessTests
{
    [AvaloniaFact]
    public void Capture_writes_a_non_blank_png()
    {
        var window = new Window
        {
            Width = 320,
            Height = 200,
            Content = new Border { Background = Brushes.SteelBlue, Margin = new Avalonia.Thickness(40), Child = new TextBlock { Text = "Aa" } },
        };
        window.Show();
        Dispatcher.UIThread.RunJobs();

        var frame = Snapshots.Capture(window, "harness-selftest");

        Assert.True(File.Exists(Path.Combine(RepoPaths.Snapshots, "harness-selftest.png")));
        Assert.True(Snapshots.DistinctColors(frame) >= 3);
        window.Close();
    }
}
```

- [ ] **Step 2: Run to verify it fails**

Run: `dotnet test --filter "FullyQualifiedName~SnapshotHarnessTests"`
Expected: FAIL to compile with `The name 'Snapshots' does not exist in the current context`.

- [ ] **Step 3: Write `tests/TagSystem.App.Tests/Snapshots.cs`**

```csharp
using System.Runtime.InteropServices;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media.Imaging;

namespace TagSystem.App.Tests;

/// <summary>
/// Renders a shown TopLevel through Skia and saves it as artifacts/snapshots/{name}.png,
/// so agents in cloud sessions (and CI artifact viewers) can look at the real UI.
/// </summary>
internal static class Snapshots
{
    public static WriteableBitmap Capture(TopLevel topLevel, string name)
    {
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        var frame = topLevel.CaptureRenderedFrame()
            ?? throw new InvalidOperationException("No frame rendered; UseHeadlessDrawing must be false.");
        Directory.CreateDirectory(RepoPaths.Snapshots);
        frame.Save(Path.Combine(RepoPaths.Snapshots, name + ".png"), PngBitmapEncoderOptions.Default);
        return frame;
    }

    /// <summary>Counts distinct 32-bit pixels on a sparse row sample, stopping at <paramref name="max"/>.</summary>
    public static int DistinctColors(WriteableBitmap bitmap, int max = 16)
    {
        using var fb = bitmap.Lock();
        var seen = new HashSet<int>();
        var row = new int[fb.Size.Width];
        for (var y = 0; y < fb.Size.Height; y += 7)
        {
            Marshal.Copy(fb.Address + (y * fb.RowBytes), row, 0, row.Length);
            foreach (var px in row)
            {
                if (seen.Add(px) && seen.Count >= max)
                {
                    return seen.Count;
                }
            }
        }

        return seen.Count;
    }
}
```

- [ ] **Step 4: Run the tests and verify they pass, then look at the PNG**

Run: `dotnet test --filter "FullyQualifiedName~SnapshotHarnessTests"`
Expected: `Passed: 1`. Open `artifacts/snapshots/harness-selftest.png` with the Read tool: a steel-blue rectangle with "Aa" in Inter.

- [ ] **Step 5: Commit**

```bash
bash scripts/bd-save.sh
git add tests/TagSystem.App.Tests/Snapshots.cs tests/TagSystem.App.Tests/SnapshotHarnessTests.cs .beads/
git commit -m "M0: headless PNG snapshot harness (ts-8iz)"
```

---

### Task 7: VirtualizingUniformGrid (ST-10 spike)

**Files:**
- Create: `src/TagSystem.App/Controls/VirtualizingUniformGrid.cs`, `docs/benchmarks/m0-grid.md`
- Test: `tests/TagSystem.App.Tests/GridHost.cs`, `VirtualizingUniformGridTests.cs`, `GridPerformanceTests.cs`

**Interfaces:**
- Produces: `TagSystem.App.Controls.VirtualizingUniformGrid : VirtualizingPanel` with styled properties `ItemWidth` (double, default 160), `ItemHeight` (double, default 160), `BufferRows` (int, default 2), and read-only `Columns` (int), `CellSize` (Size), `RealizedCount` (int). Cells stretch to fill the row while keeping the `ItemWidth:ItemHeight` aspect.

**Acceptance Criteria:**
- With 500k items at 1280×800: 8 columns; at most 7 rows realized at the top and at most 9 after scrolling to the end; item 499,999 realized and item 0 recycled at the end.
- Cells stretch (1000 px wide → 6 columns of 166.67 px, square); resizing to 640 px gives 4 columns; replacing `ItemsSource` resets the containers; ↓ moves focus exactly one row in a `ListBox`.
- Performance theory (trait `Category=Performance`): < 8 ms per 120 px step and < 16 ms per 800 px step; the ItemsRepeater baseline is printed.

- [ ] **Step 1: Write the failing tests**

`tests/TagSystem.App.Tests/GridHost.cs`:

```csharp
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Media;
using Avalonia.Threading;
using TagSystem.App.Controls;

namespace TagSystem.App.Tests;

/// <summary>Hosts N integer items in a ScrollViewer → ItemsControl → VirtualizingUniformGrid.</summary>
internal sealed record GridHost(Window Window, ScrollViewer Scroll, ItemsControl Items)
{
    public VirtualizingUniformGrid Panel => (VirtualizingUniformGrid)Items.ItemsPanelRoot!;

    public static IDataTemplate TileTemplate { get; } = new FuncDataTemplate<int>(
        (_, _) => new Border { Background = Brushes.DimGray, Margin = new Avalonia.Thickness(4) },
        supportsRecycling: true);

    public static GridHost Show(int count, double width = 1280, double height = 800)
    {
        var items = new ItemsControl
        {
            ItemsSource = Enumerable.Range(0, count).ToArray(),
            ItemsPanel = new FuncTemplate<Panel?>(() => new VirtualizingUniformGrid { ItemWidth = 160, ItemHeight = 160 }),
            ItemTemplate = TileTemplate,
        };
        var scroll = new ScrollViewer { Content = items };
        var window = new Window { Width = width, Height = height, Content = scroll };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        return new GridHost(window, scroll, items);
    }

    public void ScrollTo(double y)
    {
        Scroll.Offset = new Avalonia.Vector(0, y);
        Dispatcher.UIThread.RunJobs();
    }
}
```

`tests/TagSystem.App.Tests/VirtualizingUniformGridTests.cs`:

```csharp
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using TagSystem.App.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Xunit;

namespace TagSystem.App.Tests;

public class VirtualizingUniformGridTests
{
    [AvaloniaFact]
    public void Realizes_only_visible_rows_plus_buffer()
    {
        var host = GridHost.Show(500_000);
        Assert.Equal(8, host.Panel.Columns);                       // 1280 / 160
        Assert.InRange(host.Panel.RealizedCount, 1, 7 * 8);         // 5 visible + 2 buffer rows at the top
        Assert.Equal(500_000 / 8 * 160, host.Panel.Bounds.Height, 0.5);
    }

    [AvaloniaFact]
    public void Scrolling_to_the_end_realizes_last_items_and_recycles_first()
    {
        var host = GridHost.Show(500_000);
        host.ScrollTo(host.Scroll.Extent.Height - host.Scroll.Viewport.Height);
        Assert.NotNull(host.Items.ContainerFromIndex(499_999));
        Assert.Null(host.Items.ContainerFromIndex(0));
        Assert.InRange(host.Panel.RealizedCount, 1, 9 * 8);         // 5 visible + 2 buffer rows on each side
    }

    [AvaloniaFact]
    public void Cells_stretch_to_fill_the_row_and_keep_aspect()
    {
        var host = GridHost.Show(100, width: 1000);                  // 1000 / 160 = 6 columns, 40 px left over
        Assert.Equal(6, host.Panel.Columns);
        Assert.Equal(1000.0 / 6, host.Panel.CellSize.Width, 0.01);
        Assert.Equal(host.Panel.CellSize.Width, host.Panel.CellSize.Height, 0.01);
    }

    [AvaloniaFact]
    public void Resizing_the_window_changes_the_column_count()
    {
        var host = GridHost.Show(1000);
        host.Window.Width = 640;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(4, host.Panel.Columns);
    }

    [AvaloniaFact]
    public void Replacing_the_items_source_resets_realized_containers()
    {
        var host = GridHost.Show(1000);
        host.Items.ItemsSource = Enumerable.Range(0, 3).ToArray();
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(3, host.Panel.RealizedCount);
        Assert.Null(host.Items.ContainerFromIndex(3));
    }

    [AvaloniaFact]
    public void Arrow_down_moves_focus_one_row()
    {
        var list = new ListBox
        {
            ItemsSource = Enumerable.Range(0, 1000).ToArray(),
            ItemsPanel = new FuncTemplate<Panel?>(() => new VirtualizingUniformGrid { ItemWidth = 160, ItemHeight = 160 }),
            ItemTemplate = GridHost.TileTemplate,
        };
        var window = new Window { Width = 1280, Height = 800, Content = list };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        list.ContainerFromIndex(0)!.Focus();

        window.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
        Dispatcher.UIThread.RunJobs();

        Assert.Same(list.ContainerFromIndex(8), window.FocusManager!.GetFocusedElement());
    }
}
```

`tests/TagSystem.App.Tests/GridPerformanceTests.cs`:

```csharp
using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Layout;
using Avalonia.Threading;
using Xunit;

namespace TagSystem.App.Tests;

/// <summary>
/// Layout cost per scroll step with 500k items (spec §7, ST-10). Headless timings are a proxy;
/// real 60 fps is confirmed by the Windows smoke checklist. Budgets leave ~2.5× headroom
/// over values measured on a 4-core cloud VM (wheel 3.1 ms, page 6.1 ms).
/// </summary>
[Trait("Category", "Performance")]
public class GridPerformanceTests(ITestOutputHelper output)
{
    [AvaloniaTheory]
    [InlineData(120.0, 8.0)]   // one mouse-wheel notch
    [InlineData(800.0, 16.0)]  // one page
    public void Scroll_step_layout_stays_under_budget(double stepPx, double budgetMs)
    {
        var host = GridHost.Show(500_000);
        var avg = AverageStepMs(host.ScrollTo, stepPx);
        output.WriteLine($"VirtualizingUniformGrid {stepPx}px step: {avg:F2} ms");
        Assert.True(avg < budgetMs, $"avg {avg:F2} ms per {stepPx}px step (budget {budgetMs} ms)");
    }

    [AvaloniaFact]
    public void ItemsRepeater_baseline_is_reported()
    {
        var repeater = new ItemsRepeater
        {
            ItemsSource = Enumerable.Range(0, 500_000).ToArray(),
            Layout = new UniformGridLayout { MinItemWidth = 160, MinItemHeight = 160 },
            ItemTemplate = GridHost.TileTemplate,
        };
        var scroll = new ScrollViewer { Content = repeater };
        var window = new Window { Width = 1280, Height = 800, Content = scroll };
        window.Show();
        Dispatcher.UIThread.RunJobs();

        var avg = AverageStepMs(y => { scroll.Offset = new Avalonia.Vector(0, y); Dispatcher.UIThread.RunJobs(); }, 120.0);
        output.WriteLine($"ItemsRepeater baseline 120px step: {avg:F2} ms");
        Assert.True(avg > 0);
    }

    private static double AverageStepMs(Action<double> scrollTo, double stepPx)
    {
        for (var i = 1; i <= 30; i++)
        {
            scrollTo(i * stepPx);                       // warm-up (JIT, pools)
        }

        var sw = Stopwatch.StartNew();
        for (var i = 31; i <= 130; i++)
        {
            scrollTo(i * stepPx);
        }

        return sw.Elapsed.TotalMilliseconds / 100;
    }
}
```

- [ ] **Step 2: Run to verify they fail**

Run: `dotnet test --filter "FullyQualifiedName~Grid"`
Expected: FAIL to compile with `The type or namespace name 'Controls' does not exist in the namespace 'TagSystem.App'`.

- [ ] **Step 3: Write `src/TagSystem.App/Controls/VirtualizingUniformGrid.cs`**

```csharp
using System.Collections.Specialized;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;

namespace TagSystem.App.Controls;

/// <summary>
/// Virtualizing panel that lays out equally sized cells left-to-right, top-to-bottom.
/// Only rows that intersect the effective viewport (plus <see cref="BufferRows"/> above
/// and below) own a container; containers that scroll out are recycled.
/// Uniform cells make the maths exact: row = index / Columns. Cells stretch so each row
/// fills the available width exactly, keeping the ItemWidth:ItemHeight aspect ratio.
/// </summary>
public sealed class VirtualizingUniformGrid : VirtualizingPanel
{
    public static readonly StyledProperty<double> ItemWidthProperty =
        AvaloniaProperty.Register<VirtualizingUniformGrid, double>(nameof(ItemWidth), 160d);

    public static readonly StyledProperty<double> ItemHeightProperty =
        AvaloniaProperty.Register<VirtualizingUniformGrid, double>(nameof(ItemHeight), 160d);

    public static readonly StyledProperty<int> BufferRowsProperty =
        AvaloniaProperty.Register<VirtualizingUniformGrid, int>(nameof(BufferRows), 2);

    private static readonly object s_noRecycleKey = new();

    private readonly Dictionary<int, Control> _realized = new();
    private readonly Dictionary<Control, int> _indexOf = new();
    private readonly Dictionary<Control, object> _recycleKeyOf = new();
    private readonly Dictionary<object, Stack<Control>> _pools = new();
    private readonly List<int> _scratch = new();
    private Rect _viewport;
    private int _columns = 1;
    private double _cellWidth;
    private double _cellHeight;

    static VirtualizingUniformGrid()
    {
        AffectsMeasure<VirtualizingUniformGrid>(ItemWidthProperty, ItemHeightProperty, BufferRowsProperty);
    }

    public VirtualizingUniformGrid()
    {
        EffectiveViewportChanged += OnEffectiveViewportChanged;
    }

    public double ItemWidth
    {
        get => GetValue(ItemWidthProperty);
        set => SetValue(ItemWidthProperty, value);
    }

    public double ItemHeight
    {
        get => GetValue(ItemHeightProperty);
        set => SetValue(ItemHeightProperty, value);
    }

    public int BufferRows
    {
        get => GetValue(BufferRowsProperty);
        set => SetValue(BufferRowsProperty, value);
    }

    /// <summary>Number of columns computed by the last measure pass.</summary>
    public int Columns => _columns;

    /// <summary>Actual cell size after stretching, from the last measure pass.</summary>
    public Size CellSize => new(_cellWidth, _cellHeight);

    /// <summary>Number of items that currently own a visible container.</summary>
    public int RealizedCount => _realized.Count;

    protected override Size MeasureOverride(Size availableSize)
    {
        var items = Items;
        var count = items.Count;
        var width = double.IsFinite(availableSize.Width) ? availableSize.Width : ItemWidth * 4;
        _columns = Math.Max(1, (int)(width / ItemWidth));
        _cellWidth = width / _columns;
        _cellHeight = ItemHeight * (_cellWidth / ItemWidth);
        var rows = (count + _columns - 1) / _columns;

        var (first, last) = ComputeRange(count, availableSize);

        _scratch.Clear();
        foreach (var index in _realized.Keys)
        {
            if (index < first || index > last)
            {
                _scratch.Add(index);
            }
        }

        foreach (var index in _scratch)
        {
            Recycle(index);
        }

        var cell = new Size(_cellWidth, _cellHeight);
        for (var i = first; i <= last; i++)
        {
            GetOrRealize(items[i], i).Measure(cell);
        }

        return new Size(_columns * _cellWidth, rows * _cellHeight);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        foreach (var (index, container) in _realized)
        {
            container.Arrange(CellRect(index));
        }

        return finalSize;
    }

    protected override Control? ContainerFromIndex(int index) =>
        _realized.TryGetValue(index, out var container) ? container : null;

    protected override int IndexFromContainer(Control container) =>
        _indexOf.TryGetValue(container, out var index) ? index : -1;

    protected override IEnumerable<Control>? GetRealizedContainers() => _realized.Values;

    protected override Control? ScrollIntoView(int index)
    {
        var items = Items;
        if (index < 0 || index >= items.Count)
        {
            return null;
        }

        var container = GetOrRealize(items[index], index);
        container.Measure(new Size(_cellWidth, _cellHeight));
        container.Arrange(CellRect(index));
        container.BringIntoView();
        return container;
    }

    protected override IInputElement? GetControl(NavigationDirection direction, IInputElement? from, bool wrap)
    {
        var count = Items.Count;
        if (count == 0)
        {
            return null;
        }

        var current = from is Control c ? IndexFromContainer(c) : -1;
        var pageItems = Math.Max(1, (int)(_viewport.Height / _cellHeight)) * _columns;
        var target = direction switch
        {
            NavigationDirection.First => 0,
            NavigationDirection.Last => count - 1,
            NavigationDirection.Left => current - 1,
            NavigationDirection.Right or NavigationDirection.Next => current + 1,
            NavigationDirection.Previous => current - 1,
            NavigationDirection.Up => current - _columns,
            NavigationDirection.Down => current + _columns,
            NavigationDirection.PageUp => current - pageItems,
            NavigationDirection.PageDown => current + pageItems,
            _ => -1,
        };

        if (current < 0)
        {
            target = 0;
        }

        target = wrap ? ((target % count) + count) % count : Math.Clamp(target, 0, count - 1);
        return ScrollIntoView(target);
    }

    protected override void OnItemsChanged(IReadOnlyList<object?> items, NotifyCollectionChangedEventArgs e)
    {
        base.OnItemsChanged(items, e);

        // Indices shift on insert/remove/move/reset; recycling everything keeps the
        // index maps correct. Measure re-realizes only the visible range.
        _scratch.Clear();
        _scratch.AddRange(_realized.Keys);
        foreach (var index in _scratch)
        {
            Recycle(index);
        }

        InvalidateMeasure();
    }

    private void OnEffectiveViewportChanged(object? sender, EffectiveViewportChangedEventArgs e)
    {
        if (e.EffectiveViewport != _viewport)
        {
            _viewport = e.EffectiveViewport;
            InvalidateMeasure();
        }
    }

    private (int First, int Last) ComputeRange(int count, Size availableSize)
    {
        if (count == 0)
        {
            return (0, -1);
        }

        var viewport = _viewport;
        if (viewport.Width <= 0 || viewport.Height <= 0)
        {
            // Before the first viewport notification, assume one screen from the top.
            var height = double.IsFinite(availableSize.Height) ? availableSize.Height : _cellHeight * 4;
            viewport = new Rect(0, 0, _columns * _cellWidth, height);
        }

        var rows = (count + _columns - 1) / _columns;
        var firstRow = Math.Max(0, (int)Math.Floor(viewport.Top / _cellHeight) - BufferRows);
        var lastRow = Math.Min(rows - 1, (int)Math.Ceiling(viewport.Bottom / _cellHeight) - 1 + BufferRows);
        if (lastRow < firstRow)
        {
            return (0, -1);
        }

        return (firstRow * _columns, Math.Min(count - 1, ((lastRow + 1) * _columns) - 1));
    }

    private Rect CellRect(int index) =>
        new((index % _columns) * _cellWidth, (index / _columns) * _cellHeight, _cellWidth, _cellHeight);

    private Control GetOrRealize(object? item, int index)
    {
        if (_realized.TryGetValue(index, out var existing))
        {
            return existing;
        }

        var generator = ItemContainerGenerator!;
        Control container;
        object key;

        if (generator.NeedsContainer(item, index, out var recycleKey))
        {
            key = recycleKey ?? s_noRecycleKey;
            if (_pools.TryGetValue(key, out var pool) && pool.Count > 0)
            {
                container = pool.Pop();
                container.IsVisible = true;
            }
            else
            {
                container = generator.CreateContainer(item, index, recycleKey);
                AddInternalChild(container);
            }

            _recycleKeyOf[container] = key;
            generator.PrepareItemContainer(container, item, index);
        }
        else
        {
            // The item is its own container (e.g. a Control placed in Items).
            container = (Control)item!;
            key = s_noRecycleKey;
            generator.PrepareItemContainer(container, item, index);
            AddInternalChild(container);
        }

        _realized[index] = container;
        _indexOf[container] = index;
        generator.ItemContainerPrepared(container, item, index);
        return container;
    }

    private void Recycle(int index)
    {
        var container = _realized[index];
        _realized.Remove(index);
        _indexOf.Remove(container);
        ItemContainerGenerator!.ClearItemContainer(container);

        if (_recycleKeyOf.Remove(container, out var key))
        {
            if (!_pools.TryGetValue(key, out var pool))
            {
                _pools[key] = pool = new Stack<Control>();
            }

            container.IsVisible = false;
            pool.Push(container);
        }
        else
        {
            RemoveInternalChild(container);
        }
    }
}
```

- [ ] **Step 4: Run the tests and verify they pass**

Run: `dotnet test --filter "FullyQualifiedName~Grid" --logger "console;verbosity=detailed"`
Expected: `Passed: 9`, with lines like `VirtualizingUniformGrid 120px step: 2.40 ms`, `… 800px step: 9.00 ms`, `ItemsRepeater baseline 120px step: 0.91 ms`.

- [ ] **Step 5: Record the numbers in `docs/benchmarks/m0-grid.md`** (replace the "this run" column with your measured values)

```markdown
# M0 grid benchmark

Headless Avalonia 12.2.1, Skia, 500,000 items, 1280×800 window, 160 px cells,
average of 100 scroll steps after 30 warm-up steps.

| Layout | 120 px wheel step | 800 px page step | Spike (2026-12-09, 4-core cloud VM) |
|---|---|---|---|
| `VirtualizingUniformGrid` (ItemsControl containers) | this run | this run | 2.4–3.1 ms / 6.1–9.0 ms |
| `ItemsRepeater` + `UniformGridLayout` (no containers) | this run | n/a | 0.9–1.6 ms |
| **Budget** | **< 8 ms** | **< 16 ms** | |

ItemsRepeater is faster in raw layout because it creates no item containers. That is
also why it lacks ListBox selection, keyboard navigation and accessibility, which
`VirtualizingUniformGrid` gets from `ItemsControl`. Both are far inside the frame
budget, so the ST-10 decision stands. Real 60 fps scrolling is confirmed on Windows by
`docs/windows-smoke/M0.md`, step 6.
```

- [ ] **Step 6: Commit**

```bash
bash scripts/bd-save.sh
git add src/TagSystem.App/Controls tests/TagSystem.App.Tests/GridHost.cs tests/TagSystem.App.Tests/VirtualizingUniformGridTests.cs tests/TagSystem.App.Tests/GridPerformanceTests.cs docs/benchmarks .beads/
git commit -m "M0: VirtualizingUniformGrid with budget tests and ItemsRepeater baseline (ts-4si)"
```

---

### Task 8: Main window shell

**Files:**
- Create: `src/TagSystem.App/StartupOptions.cs`, `ViewModels/NavItem.cs`, `ViewModels/MainWindowViewModel.cs`, `Views/MainWindow.axaml`, `Views/MainWindow.axaml.cs`
- Modify: `src/TagSystem.App/App.axaml.cs` (replace the temporary version)
- Test: `tests/TagSystem.App.Tests/StartupOptionsTests.cs`, `MainWindowTests.cs`

**Interfaces:**
- Consumes: `Strings` (Task 4), the token keys (Task 5), `Snapshots` (Task 6), `VirtualizingUniformGrid` (Task 7).
- Produces: `StartupOptions.Parse(IReadOnlyList<string>) → StartupOptions(int DemoItemCount)` with `MaxDemoItems = 5_000_000`; `MainWindowViewModel(int demoItemCount = 0)` exposing `Navigation` (`IReadOnlyList<NavItem>`), `SelectedNavigation` (`NavItem?`, observable), `Items` (`IReadOnlyList<int>`), `IsEmpty`, `StatusText`; named controls `Sidebar`, `NavigationList`, `ContentPane`, `SearchBox`, `FileGrid`, `EmptyState`, `Inspector`, `StatusBar`. M1 replaces `Items` with file tiles.

**Acceptance Criteria:**
- `--demo-items N` parses, clamped to 0–5,000,000; garbage or missing values give 0.
- In both themes: the sidebar is 220 px, the inspector 300 px, 5 navigation entries, the grid realizes tiles, and `artifacts/snapshots/main-window-{dark,light}.png` render with at least 4 colours.
- With zero items the empty-state text is visible. Without Mica (headless, Linux, Windows 10) the window has no `mica` class and keeps a solid background.
- `dotnet test` (all tests) passes and the localization lint still passes.

- [ ] **Step 1: Write the failing tests**

`tests/TagSystem.App.Tests/StartupOptionsTests.cs`:

```csharp
using Xunit;

namespace TagSystem.App.Tests;

public class StartupOptionsTests
{
    [Theory]
    [InlineData(new string[0], 0)]
    [InlineData(new[] { "--demo-items", "500000" }, 500_000)]
    [InlineData(new[] { "--demo-items", "-5" }, 0)]
    [InlineData(new[] { "--demo-items", "abc" }, 0)]
    [InlineData(new[] { "--demo-items" }, 0)]
    [InlineData(new[] { "--demo-items", "999999999" }, StartupOptions.MaxDemoItems)]
    public void Parses_demo_item_count(string[] args, int expected) =>
        Assert.Equal(expected, StartupOptions.Parse(args).DemoItemCount);
}
```

`tests/TagSystem.App.Tests/MainWindowTests.cs`:

```csharp
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Styling;
using Avalonia.Threading;
using TagSystem.App.Controls;
using TagSystem.App.ViewModels;
using TagSystem.App.Views;
using Xunit;

namespace TagSystem.App.Tests;

public class MainWindowTests
{
    private static MainWindow ShowWindow(int demoItems)
    {
        var window = new MainWindow { DataContext = new MainWindowViewModel(demoItems) };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        return window;
    }

    [AvaloniaTheory]
    [InlineData("dark")]
    [InlineData("light")]
    public void Shell_has_three_panes_and_renders(string variant)
    {
        Application.Current!.RequestedThemeVariant = variant == "dark" ? ThemeVariant.Dark : ThemeVariant.Light;
        var window = ShowWindow(1000);

        Assert.Equal(220, window.FindControl<Border>("Sidebar")!.Bounds.Width, 0.5);
        Assert.Equal(300, window.FindControl<Border>("Inspector")!.Bounds.Width, 0.5);
        Assert.Equal(5, window.FindControl<ListBox>("NavigationList")!.ItemCount);
        Assert.False(window.FindControl<TextBlock>("EmptyState")!.IsVisible);
        var grid = (VirtualizingUniformGrid)window.FindControl<ListBox>("FileGrid")!.ItemsPanelRoot!;
        Assert.True(grid.RealizedCount > 0);

        var frame = Snapshots.Capture(window, $"main-window-{variant}");
        Assert.True(Snapshots.DistinctColors(frame) >= 4);
        window.Close();
    }

    [AvaloniaFact]
    public void Empty_library_shows_the_empty_state()
    {
        var window = ShowWindow(0);
        Assert.True(window.FindControl<TextBlock>("EmptyState")!.IsVisible);
        window.Close();
    }

    [AvaloniaFact]
    public void Without_mica_the_window_keeps_solid_backgrounds()
    {
        var window = ShowWindow(0);   // the headless platform never grants Mica
        Assert.DoesNotContain("mica", window.Classes);
        Assert.NotEqual(Avalonia.Media.Brushes.Transparent, window.Background);
        window.Close();
    }
}
```

- [ ] **Step 2: Run to verify they fail**

Run: `dotnet test --filter "FullyQualifiedName~StartupOptionsTests|FullyQualifiedName~MainWindowTests"`
Expected: FAIL to compile with `The type or namespace name 'StartupOptions' could not be found`.

- [ ] **Step 3: Write `src/TagSystem.App/StartupOptions.cs`**

```csharp
using System.Globalization;

namespace TagSystem.App;

/// <summary>Command-line options. <c>--demo-items N</c> fills the grid with N placeholder tiles.</summary>
public sealed record StartupOptions(int DemoItemCount)
{
    public const int MaxDemoItems = 5_000_000;

    public static StartupOptions Parse(IReadOnlyList<string> args)
    {
        var demo = 0;
        for (var i = 0; i < args.Count - 1; i++)
        {
            if (args[i] == "--demo-items"
                && int.TryParse(args[i + 1], NumberStyles.None, CultureInfo.InvariantCulture, out var n))
            {
                demo = Math.Clamp(n, 0, MaxDemoItems);
            }
        }

        return new StartupOptions(demo);
    }
}
```

- [ ] **Step 4: Write the view-models**

`src/TagSystem.App/ViewModels/NavItem.cs`:

```csharp
namespace TagSystem.App.ViewModels;

/// <summary>One entry of the left sidebar. <see cref="Key"/> is stable; <see cref="Title"/> is localized.</summary>
public sealed record NavItem(string Key, string Title);
```

`src/TagSystem.App/ViewModels/MainWindowViewModel.cs`:

```csharp
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using TagSystem.App.Resources;

namespace TagSystem.App.ViewModels;

public sealed partial class MainWindowViewModel : ObservableObject
{
    public MainWindowViewModel(int demoItemCount = 0)
    {
        Navigation =
        [
            new NavItem("inbox", Strings.NavInbox),
            new NavItem("all", Strings.NavAllFiles),
            new NavItem("folders", Strings.NavFolders),
            new NavItem("smart", Strings.NavSmartFolders),
            new NavItem("downloads", Strings.NavDownloads),
        ];
        SelectedNavigation = Navigation[0];
        Items = demoItemCount > 0 ? Enumerable.Range(0, demoItemCount).ToArray() : [];
        StatusText = string.Format(CultureInfo.CurrentCulture, Strings.StatusItemCount, Items.Count);
    }

    public IReadOnlyList<NavItem> Navigation { get; }

    [ObservableProperty]
    public partial NavItem? SelectedNavigation { get; set; }

    /// <summary>Grid items. M0: placeholder indices; M1 replaces them with file tiles.</summary>
    public IReadOnlyList<int> Items { get; }

    public bool IsEmpty => Items.Count == 0;

    public string StatusText { get; }
}
```

- [ ] **Step 5: Write the window**

`src/TagSystem.App/Views/MainWindow.axaml`:

```xml
<Window xmlns="https://github.com/avaloniaui"
        xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
        xmlns:vm="using:TagSystem.App.ViewModels"
        xmlns:res="using:TagSystem.App.Resources"
        xmlns:ctl="using:TagSystem.App.Controls"
        xmlns:sys="using:System"
        x:Class="TagSystem.App.Views.MainWindow"
        x:DataType="vm:MainWindowViewModel"
        Title="{x:Static res:Strings.AppTitle}"
        Width="1280" Height="800" MinWidth="900" MinHeight="560"
        TransparencyLevelHint="Mica"
        Background="{DynamicResource SurfaceRaisedBrush}">
  <Window.Styles>
    <!-- With Mica the window and sidebar let the backdrop through; otherwise solid. -->
    <Style Selector="Window.mica">
      <Setter Property="Background" Value="Transparent" />
    </Style>
    <Style Selector="Window.mica Border#Sidebar">
      <Setter Property="Background" Value="Transparent" />
    </Style>
    <Style Selector="ListBox#FileGrid > ListBoxItem">
      <Setter Property="Padding" Value="4" />
    </Style>
    <Style Selector="GridSplitter">
      <Setter Property="Background" Value="{DynamicResource SeparatorBrush}" />
      <Setter Property="MinWidth" Value="1" />
    </Style>
  </Window.Styles>

  <DockPanel>
    <Border x:Name="StatusBar" DockPanel.Dock="Bottom" Height="28"
            BorderThickness="0,1,0,0" BorderBrush="{DynamicResource SeparatorBrush}"
            Background="{DynamicResource SurfaceRaisedBrush}" Padding="12,0">
      <TextBlock Text="{Binding StatusText}" VerticalAlignment="Center" FontSize="12"
                 Foreground="{DynamicResource TextSecondaryBrush}" />
    </Border>

    <Grid ColumnDefinitions="220,1,*,1,300">
      <Border x:Name="Sidebar" Grid.Column="0" Padding="8,12"
              Background="{DynamicResource SurfaceRaisedBrush}">
        <ListBox x:Name="NavigationList" ItemsSource="{Binding Navigation}"
                 SelectedItem="{Binding SelectedNavigation}" Background="Transparent">
          <ListBox.ItemTemplate>
            <DataTemplate x:DataType="vm:NavItem">
              <TextBlock Text="{Binding Title}" />
            </DataTemplate>
          </ListBox.ItemTemplate>
        </ListBox>
      </Border>

      <GridSplitter Grid.Column="1" ResizeDirection="Columns" />

      <DockPanel x:Name="ContentPane" Grid.Column="2" Background="{DynamicResource SurfaceBaseBrush}">
        <TextBox x:Name="SearchBox" DockPanel.Dock="Top" Margin="12,12,12,8"
                 PlaceholderText="{x:Static res:Strings.SearchPlaceholder}" />
        <Panel>
          <ListBox x:Name="FileGrid" ItemsSource="{Binding Items}" Background="Transparent"
                   SelectionMode="Multiple" Padding="8,0,8,8">
            <ListBox.ItemsPanel>
              <ItemsPanelTemplate>
                <ctl:VirtualizingUniformGrid ItemWidth="{StaticResource TileSize}"
                                             ItemHeight="{StaticResource TileSize}" />
              </ItemsPanelTemplate>
            </ListBox.ItemsPanel>
            <ListBox.ItemTemplate>
              <DataTemplate x:DataType="sys:Int32">
                <Border Background="{DynamicResource TilePlaceholderBrush}"
                        CornerRadius="{StaticResource TileRadius}" />
              </DataTemplate>
            </ListBox.ItemTemplate>
          </ListBox>
          <TextBlock x:Name="EmptyState" Text="{x:Static res:Strings.EmptyLibrary}"
                     IsVisible="{Binding IsEmpty}"
                     HorizontalAlignment="Center" VerticalAlignment="Center"
                     Foreground="{DynamicResource TextSecondaryBrush}" />
        </Panel>
      </DockPanel>

      <GridSplitter Grid.Column="3" ResizeDirection="Columns" />

      <Border x:Name="Inspector" Grid.Column="4" Padding="{StaticResource PanePadding}"
              Background="{DynamicResource SurfaceRaisedBrush}">
        <TextBlock Text="{x:Static res:Strings.InspectorEmpty}" TextWrapping="Wrap"
                   Foreground="{DynamicResource TextSecondaryBrush}" />
      </Border>
    </Grid>
  </DockPanel>
</Window>
```

`src/TagSystem.App/Views/MainWindow.axaml.cs`:

```csharp
using Avalonia;
using Avalonia.Controls;

namespace TagSystem.App.Views;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        UpdateBackdropClass();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ActualTransparencyLevelProperty)
        {
            UpdateBackdropClass();
        }
    }

    // Mica exists only on Windows 11; everywhere else the solid token brushes stay.
    private void UpdateBackdropClass() =>
        Classes.Set("mica", ActualTransparencyLevel == WindowTransparencyLevel.Mica);
}
```

- [ ] **Step 6: Replace `src/TagSystem.App/App.axaml.cs`** (final)

```csharp
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using TagSystem.App.ViewModels;
using TagSystem.App.Views;

namespace TagSystem.App;

public partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var options = StartupOptions.Parse(desktop.Args ?? []);
            desktop.MainWindow = new MainWindow
            {
                DataContext = new MainWindowViewModel(options.DemoItemCount),
            };
        }

        base.OnFrameworkInitializationCompleted();
    }
}
```

- [ ] **Step 7: Run all tests and look at the shell**

Run: `dotnet test --filter "Category!=Performance"`
Expected: `Passed! - Failed: 0` (29 tests). Open `artifacts/snapshots/main-window-dark.png` and `main-window-light.png` with the Read tool and check that:
- the left sidebar has 5 entries with "Inbox" selected;
- the search box shows the placeholder;
- square tiles fill the row with even 8 px gutters (no dead strip on the right);
- the right pane reads "Select a file to see its details.";
- the status bar reads "1,000 files";
- 1 px separators, no gradients.

- [ ] **Step 8: Commit and push**

```bash
bash scripts/bd-save.sh
git add src/TagSystem.App tests/TagSystem.App.Tests .beads/
git commit -m "M0: three-pane shell with virtualized grid and demo mode (ts-do4)"
git push
```

---

### Task 9: Windows smoke checklist and close-out

**Files:**
- Create: `docs/windows-smoke/M0.md`
- Modify: `CLAUDE.md` and `AGENTS.md` (the "Build & Test" section; keep both files identical there)

**Interfaces:**
- Consumes: the green CI run and `TagSystem-win-x64` artifact (Task 3); `--demo-items` (Task 8).

**Acceptance Criteria:**
- CI is green on both operating systems for the final commit; the size-check line is ≤ 120 MB.
- `docs/windows-smoke/M0.md` exists, and the user has run it and reported the result. The epic `ts-i9e` closes only after the user reports all steps pass; failures become bug beads under `ts-i9e`.

- [ ] **Step 1: Write `docs/windows-smoke/M0.md`**

```markdown
# M0 Windows smoke checklist (about 5 minutes)

Get the build: GitHub → Actions → CI → latest green run on the branch → Artifacts →
`TagSystem-win-x64`. Unzip it anywhere.

1. Double-click `TagSystem.App.exe`. The window opens within about 1 s, titled "Tag-System", with no console window.
2. On Windows 11 the left sidebar shows the Mica backdrop (a desktop-tinted background). On Windows 10 it is solid, which is fine.
3. Text renders in Segoe UI Variable (compare with the Settings app).
4. Switch Windows between dark and light mode (Settings → Personalization → Colors). The app follows.
5. Close it. In a terminal in that folder run `.\TagSystem.App.exe --demo-items 500000`. The status bar shows "500,000 files".
6. Scroll with the mouse wheel, then drag the scrollbar to the bottom. Scrolling is smooth (no visible stutter) and the last row is reachable.
7. Resize the window narrower and wider. Columns reflow; tiles stay square and fill each row.
8. Click a tile and press the arrow keys. Focus moves through the grid; ↓ moves exactly one row.
9. Task Manager → Details → `TagSystem.App.exe`: memory (private working set) is under 150 MB with the grid open.
10. The unzipped folder is at most 120 MB.

Report back: "M0 smoke: all pass", or the failing step numbers with a screenshot.
```

- [ ] **Step 2: Update "Build & Test" in `CLAUDE.md` and `AGENTS.md`**

Replace the section body with:

````markdown
```bash
bash scripts/dotnet-setup.sh                      # once per fresh container
dotnet build
dotnet test --filter "Category!=Performance"      # what CI gates on
dotnet test --filter "Category=Performance" --logger "console;verbosity=detailed"   # budgets
```

UI snapshots land in `artifacts/snapshots/*.png`; read them to check visual changes.
The Windows NativeAOT build is the `TagSystem-win-x64` CI artifact. After each
milestone, the user runs `docs/windows-smoke/M<n>.md` on it.
````

- [ ] **Step 3: Verify everything**

Run: `dotnet build && dotnet test --filter "Category!=Performance"`
Expected: 0 warnings; `Passed! - Failed: 0`.

- [ ] **Step 4: Commit, push, confirm CI**

```bash
bash scripts/bd-save.sh
git add docs/windows-smoke CLAUDE.md AGENTS.md .beads/
git commit -m "M0: Windows smoke checklist and build docs (ts-c3f)"
git push
gh api "repos/RAZUMNO/Tag-System/actions/runs?branch=$(git branch --show-current)&per_page=1" --jq '.workflow_runs[0] | {status, conclusion, html_url}'
```
Expected: `conclusion: "success"`. The Windows job log shows `Install size: NN.N MB (budget 120 MB …)`.

- [ ] **Step 5: Hand the checklist to the user**

Give them the run URL and point them at `docs/windows-smoke/M0.md`. Keep `ts-i9e` open until they report the result.
