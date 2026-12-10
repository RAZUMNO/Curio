# Agent Instructions

This project uses **bd** (beads) for issue tracking. Run `bd prime` for full workflow context.

> **Architecture in one line:** Issues live in a local Dolt database
> (`.beads/dolt/`); cross-machine sync uses `bd dolt push/pull` (a
> git-compatible protocol), stored under `refs/dolt/data` on your git
> remote — separate from `refs/heads/*` where your code lives.
> `.beads/issues.jsonl` is a passive export, not the wire protocol.
>
> See [sync-concepts](https://github.com/gastownhall/beads/blob/main/docs/core-concepts/sync-concepts.md)
> for the one-screen overview and anti-patterns (don't treat JSONL as the
> source of truth; don't `bd import` during normal operation; don't
> reach for third-party Dolt hosting before trying the default).

## Quick Reference

```bash
bd ready              # Find available work
bd show <id>          # View issue details
bd update <id> --claim  # Claim work atomically
bd close <id>         # Complete work
bd dolt push          # Push beads data to remote
```

## Non-Interactive Shell Commands

**ALWAYS use non-interactive flags** with file operations to avoid hanging on confirmation prompts.

Shell commands like `cp`, `mv`, and `rm` may be aliased to include `-i` (interactive) mode on some systems, causing the agent to hang indefinitely waiting for y/n input.

**Use these forms instead:**
```bash
# Force overwrite without prompting
cp -f source dest           # NOT: cp source dest
mv -f source dest           # NOT: mv source dest
rm -f file                  # NOT: rm file

# For recursive operations
rm -rf directory            # NOT: rm -r directory
cp -rf source dest          # NOT: cp -r source dest
```

**Other commands that may prompt:**
- `scp` - use `-o BatchMode=yes` for non-interactive
- `ssh` - use `-o BatchMode=yes` to fail instead of prompting
- `apt-get` - use `-y` flag
- `brew` - use `HOMEBREW_NO_AUTO_UPDATE=1` env var

<!-- BEGIN BEADS INTEGRATION v:1 profile:minimal hash:46cd31e7 -->
## Beads Issue Tracker

This project uses **bd (beads)** for issue tracking. Run `bd prime` to see full workflow context and commands.

### Quick Reference

```bash
bd ready              # Find available work
bd show <id>          # View issue details
bd update <id> --claim  # Claim work
bd close <id>         # Complete work
```

### Rules

- Use `bd` for ALL task tracking — do NOT use TodoWrite, TaskCreate, or markdown TODO lists
- Run `bd prime` for detailed command reference and session close protocol
- Use `bd remember` for persistent knowledge — do NOT use MEMORY.md files

**Architecture in one line:** issues live in a local Dolt DB; sync uses `refs/dolt/data` on your git remote; `.beads/issues.jsonl` is a passive export. See https://github.com/gastownhall/beads/blob/main/docs/core-concepts/sync-concepts.md for details and anti-patterns.

## Agent Context Profiles

The managed Beads block is task-tracking guidance, not permission to override repository, user, or orchestrator instructions.

- **Conservative (default)**: Use `bd` for task tracking. Do not run git commits, git pushes, or Dolt remote sync unless explicitly asked. At handoff, report changed files, validation, and suggested next commands.
- **Minimal**: Keep tool instruction files as pointers to `bd prime`; use the same conservative git policy unless active instructions say otherwise.
- **Team-maintainer**: Only when the repository explicitly opts in, agents may close beads, run quality gates, commit, and push as part of session close. A current "do not commit" or "do not push" instruction still wins.

## Session Completion

This protocol applies when ending a Beads implementation workflow. It is subordinate to explicit user, repository, and orchestrator instructions.

1. **File issues for remaining work** - Create beads for anything that needs follow-up
2. **Run quality gates** (if code changed) - Tests, linters, builds
3. **Update issue status** - Close finished work, update in-progress items
4. **Handle git/sync by active profile**:
   ```bash
   # Conservative/minimal/default: report status and proposed commands; wait for approval.
   git status

   # Team-maintainer opt-in only, unless current instructions forbid it:
   git pull --rebase
   bd dolt push
   git push
   git status
   ```
5. **Hand off** - Summarize changes, validation, issue status, and any blocked sync/commit/push step

**Critical rules:**
- Explicit user or orchestrator instructions override this Beads block.
- Do not commit or push without clear authority from the active profile or the current user request.
- If a required sync or push is blocked, stop and report the exact command and error.
<!-- END BEADS INTEGRATION -->

## Beads in cloud sessions (project-specific — overrides the generic sync advice above)

Cloud sessions run in a disposable Linux container, and the git proxy only allows
pushing the session's own branch, so `bd dolt push` / `refs/dolt/data` is **blocked
(HTTP 403) — do not run it**. Tracker state travels in git instead:

- **Session start:** the SessionStart hook runs `scripts/bd-setup.sh`, which restores
  the local database from `.beads/issues.jsonl` + `.beads/memories.jsonl`.
  If `bd` looks empty, run `bash scripts/bd-setup.sh` yourself.
- **Before every commit:** `bash scripts/bd-save.sh` (auto-export is throttled to 60s
  and never writes memories), then `git add .beads/`.
- **Session close:** `bd close …` → `bash scripts/bd-save.sh` → commit → `git push -u origin <session-branch>`.
  The next session only sees this state once the branch is merged into `main`
  — merge each step's PR before starting the next step.
- Put bead IDs in commit messages.


<!-- BEGIN BEADS CODEX SETUP: generated by bd setup codex -->
## Beads Issue Tracker

Use Beads (`bd`) for durable task tracking in repositories that include it. Use the `beads` skill at `.agents/skills/beads/SKILL.md` (project install) or `~/.agents/skills/beads/SKILL.md` (global install) for Beads workflow guidance, then use the `bd` CLI for issue operations.

### Quick Reference

```bash
bd ready                # Find available work
bd show <id>            # View issue details
bd update <id> --claim  # Claim work
bd close <id>           # Complete work
bd prime                # Refresh Beads context
```

### Rules

- Use `bd` for all task tracking; do not create markdown TODO lists.
- Run `bd prime` when Beads context is missing or stale. Codex 0.129.0+ can load Beads context automatically through native hooks; use `/hooks` to inspect or toggle them.
- Keep persistent project memory in Beads via `bd remember`; do not create ad hoc memory files.

**Architecture in one line:** issues live in a local Dolt DB; sync uses `refs/dolt/data` on your git remote; `.beads/issues.jsonl` is a passive export. See https://github.com/gastownhall/beads/blob/main/docs/core-concepts/sync-concepts.md for details and anti-patterns.
<!-- END BEADS CODEX SETUP -->

## Build & Test

```bash
bash scripts/dotnet-setup.sh                      # once per fresh container
dotnet build
dotnet test --filter "Category!=Performance"      # what CI gates on
dotnet test --filter "Category=Performance" --logger "console;verbosity=detailed"   # budgets
```

UI snapshots land in `artifacts/snapshots/*.png`; read them to check visual changes.
The Windows NativeAOT build is the `TagSystem-win-x64` CI artifact. After each
milestone, the user runs `docs/windows-smoke/M<n>.md` on it. Grid scrolling budgets,
method and measured numbers: `docs/benchmarks/m0-grid.md`.

## Architecture Overview

Windows 11 media tagger/organizer: **C# .NET 10 + Avalonia 12 + SQLite**, Hydrus-style
hash store, developed in Linux cloud sessions (everything must build and test on Linux).
The approved frame for all work is
`.internal/specs/2026-12-09-tag-system-architecture-design.md`. Read §3–§7 before
starting any milestone. Decisions marked **[D]** there need the user's approval to change.
Recorded decisions: `docs/decisions/INDEX.md`.

Code layout (`TagSystem.slnx`): `src/TagSystem.App` (Avalonia UI, NativeAOT) references
`src/TagSystem.{Data,Media,Online,AI}`, which reference only `src/TagSystem.Core`;
`ArchitectureTests` enforces that direction. Tests: `tests/TagSystem.App.Tests`
(xunit v3 + Avalonia headless).

## Conventions & Patterns

- **One milestone epic at a time** (M0–M10 in `bd`, see spec §12). Flow per milestone:
  brainstorm → spec in `.internal/specs/` → plan in `.internal/plans/` → TDD per bead.
- Bead IDs in every commit message; run `bash scripts/bd-save.sh` before committing.
- No live network in tests; use recorded HTTP fixtures.
- Never log or store secrets in plaintext (spec §10).
- User-visible text lives in `src/TagSystem.App/Resources/Strings.resx` (`LocalizationTests`
  flag hard-coded text); colours, sizes and spacing come from `Themes/Tokens.axaml`.
- Warnings are errors and non-test projects are AOT-compatible: no `NoWarn`, no `#pragma`
  suppressions, no reflection-based bindings (compiled bindings with `x:DataType`).
