# Project Instructions for AI Agents

This file provides instructions and context for AI coding agents working on this project.

## Task Tracking

Curio uses the superpowers skills and plain files. There is no tracker to install.

- **Steps of the current milestone:** its plan in `.internal/plans/`, and nowhere else.
- **Progress:** the plan's ledger, `.superpowers/sdd/<plan>/progress.md`. Commit it with each finished task, so that it
  survives the cloud container. Don't tick the plan's checkboxes.
- **What is left over:** bugs, put-off review findings and other follow-ups go into `docs/backlog.md` before the pull
  request, also those the ledger lists as deferred. Its first lines say how to list, read, add and finish entries. Don't
  read the whole file, or `docs/archive/`.
- **Lessons:** `docs/lessons.md`. Read the matching part before UI, test or Windows work.
- **Commit messages** name what they belong to: the plan and task (`feat(mdb-3): …`) or the backlog ID
  (`fix(ts-ahp.44): …`). `ts-…` IDs in older commits and comments are in `docs/archive/beads-issues.jsonl`.

## Build & Test

```bash
bash scripts/dotnet-setup.sh                      # once per fresh container
dotnet build
dotnet test --filter "Category!=Performance"      # what CI gates on
dotnet test --filter "Category=Performance" --logger "console;verbosity=detailed"   # budgets
```

UI snapshots land in `artifacts/snapshots/*.png`; read them to check visual changes.
The Windows NativeAOT build is the `Curio-win-x64` CI artifact. After each
milestone, the user runs `docs/windows-smoke/M<n>.md` on it. Grid scrolling budgets,
method and measured numbers: `docs/benchmarks/m0-grid.md`.

## Architecture Overview

Windows 11 media tagger/organizer: **C# .NET 10 + Avalonia 12 + SQLite**, Hydrus-style
hash store, developed in Linux cloud sessions (everything must build and test on Linux).
The approved frame for all work is
`.internal/specs/2026-12-09-curio-architecture-design.md`. Read §3–§7 before
starting any milestone. Decisions marked **[D]** there need the user's approval to change.
Recorded decisions: `docs/decisions/INDEX.md`.

Code layout (`Curio.slnx`): `src/Curio.App` (Avalonia UI, NativeAOT) references
`src/Curio.{Data,Media,Online,AI}`, which reference only `src/Curio.Core`;
`ArchitectureTests` enforces that direction. `tools/Curio.Release` makes and uses the signing keys and is never part
of the app. Tests: `tests/Curio.App.Tests` (xunit v3 + Avalonia headless) and one project per library
(`tests/Curio.{Core,Data,Media,Online}.Tests`).

Releases: `scripts/release.ps1` (`docs/releasing.md`). The installed app is updated only by a signed release.

## Conventions & Patterns

- **One milestone at a time** (see spec §12). Flow per milestone:
  brainstorm → spec in `.internal/specs/` → plan in `.internal/plans/` → TDD per task.
- No live network in tests; use recorded HTTP fixtures.
- Never log or store secrets in plaintext (spec §10).
- User-visible text lives in `src/Curio.App/Resources/Strings.resx` (`LocalizationTests`
  flag hard-coded text); colours, sizes and spacing come from the theme tokens
  (`src/Curio.App/Themes/`: `Shared.axaml` for sizes and spacing, `Base/` for the looks every
  theme shares, one pack per theme, today `Curio/` and `SilverPalace/`; `TokenKeys.cs` lists what a pack must give).
  Views never name a colour, font or theme.
- Warnings are errors and non-test projects are AOT-compatible: no `NoWarn`, no `#pragma`
  suppressions, no reflection-based bindings (compiled bindings with `x:DataType`).
