# CI and required checks

This page explains how the required checks on `main` behave for docs-only and
draft pull requests. The workflows are in `.github/workflows/`.

## Required checks and their behaviour

| Check | Workflow | Docs-only PR | Draft PR |
|---|---|---|---|
| `Build and test (ubuntu-latest)` | `ci.yml` | Runs | Skipped (passes) |
| `Build and test (windows-latest)` | `ci.yml` | Runs | Skipped (passes) |
| `Secret scan (full history)` | `ci.yml` | Runs | Runs |
| `Analyze (csharp)` | `codeql.yml` | Runs | Skipped (passes) |
| `Analyze (actions)` | `codeql.yml` | Runs | Skipped (passes) |
| `Signed-off-by line in PR description` | `pr-sponsor.yml` | Runs | Skipped by design |

- `ci.yml` and `codeql.yml` have no `paths:` filter on their triggers. A first job
  (`changes`) decides whether the change touches code; on a docs-only PR the build,
  test and CodeQL jobs are skipped by an `if:`, which still reports the required
  check (a skipped job passes), so a required check is never left missing. The
  secret scan always runs. See `docs/pr-flow.md` for the rules and the dedupe of
  push and pull request runs.
- `ci.yml` skips draft pull requests (owner, 2026-11-20): the `changes` and
  `secret-scan` jobs carry `github.event.pull_request.draft != true`, and every
  other job needs `changes`. Marking the PR ready (`ready_for_review`) starts the
  first full run. A draft cannot merge, so nothing required is lost; while a PR is a
  draft its CI checks show as skipped or pending, which is intended. Run `workflow_dispatch`
  on the branch if a draft needs a build before it is ready.
- `codeql.yml` runs on every branch push, which is what links the required Analyze
  checks to a PR. Its `pull_request` run is skipped for pull requests from this
  repository (it only ran as an unlinked duplicate) and still runs for fork pull requests.
- `pr-sponsor.yml` runs only when `draft == false`. It also runs again on
  `ready_for_review`. A draft cannot be merged, so the sign-off line is not
  needed until the PR is ready. While a PR is a draft, this check shows as
  skipped. That is intended and not a failure.

## CodeQL: switch from default setup to advanced setup

`codeql.yml` replaces CodeQL default setup. GitHub does not allow both to run
at once, and default setup skips docs-only pull requests, which is why the
advanced workflow exists.

Before `codeql.yml` can run, the repository owner must:

1. Open Settings > Code security > Code scanning.
2. Under CodeQL analysis, choose "Switch to advanced" (or disable default
   setup and then add the advanced workflow).
3. Confirm that `.github/workflows/codeql.yml` is the workflow in use.

Until this switch is made, the `Analyze (csharp)` and `Analyze (actions)`
checks will not report on pull requests.

## Target frameworks (day-zero rule)

CLAUDE.md, day-zero rule (owner, 2026-11-29): "Code and test against the current LTS, the current stable and the current
beta/test branch at the same time, so we have day zero support when the beta becomes stable." Owner, 2026-11-30: "It's dotnet 11
and dotnet 12 now that 11 is the stable." So for .NET the targets are .NET 11 (current stable) and the .NET 12 preview, with the
preview advisory where no SDK exists yet. .NET 10 is no longer a target.

Docs section this implements: docs/ci.md, "Target frameworks".

- Every library project under `src/` sets `<TargetFrameworks>$(BazaarLibraryTargetFrameworks)</TargetFrameworks>`. The property
  lives in `Directory.Build.props`: `net11.0`, plus `net12.0` when `-p:IncludeNet12=true`. Windows-only libraries use
  `$(BazaarWindowsLibraryTargetFrameworks)` (or `$(BazaarWinRtLibraryTargetFrameworks)` with the Windows SDK version). This is the
  same pattern the Cdax module repos use with `$(CdaxTargetFrameworks)`.
- Executables, hosts and heads (`OutputType` Exe or WinExe, `Sdk.Web`) and test projects stay on net11.0.
- No .NET 12 SDK is published yet (release index, 2026-11-30), so `IncludeNet12` cannot build today. The advisory lane below skips
  until a preview exists, and then builds the net12.0 leg.
- API that changes between releases gets a supported path (a different API or a small polyfill type). No `#if` forks for dead
  runtimes. A runtime-conditional code path is a last resort, isolated and commented with why.
- Arch test `LibraryTargetFrameworkTests` asserts the rule. Named exceptions (with reasons) live in the test. Projects not
  converted are listed in `tests/Bazaar.Architecture.Tests/library-target-frameworks-baseline.txt`, which only shrinks (empty now).
- Lane: `day-zero-lanes.yml` (weekly, on demand, non-required) builds the net12.0 leg on the newest preview SDK, skipped when no
  preview exists. CI stays off on purpose, so the real gate is a local full `Bazaar.slnx` Release build and the arch tests.

## Canary (not required)

`canary.yml` builds and tests against the newest .NET 11 preview SDK, on
Linux, once a week and on demand. It is not a required check and it does not
run on pull requests. It is marked `continue-on-error`, so a red canary is a
signal to file a follow-up, not a blocked merge. It also writes a report of
outdated and prerelease NuGet packages to the job summary. See
`docs/FORWARD-FACING.md` for what it covers and what is still to be added.

## Branch cleanup

`branch-cleanup.yml` runs daily and on demand. It lists branches and pull requests
(`gh api` REST) and deletes the heads of merged PRs, plus branches with no PR or a
closed-unmerged PR whose last commit is older than `stale_days` (default 14). It always
keeps the default branch, `release/*`, protected branches, `claude/project-thread-2xmtpj`,
heads and bases of open PRs, and anything matching the repo variable `EXCLUDE_BRANCH_REGEX`.
A merged-PR head with commits newer than the merge is treated as stale-by-age instead.

Manual runs default to `dry_run: true`. Scheduled runs delete only when the repo variable
`BRANCH_CLEANUP_ENABLED` is `true`; otherwise they dry-run. Every run writes the plan,
with each branch's tip SHA, to the job summary and the `branch-cleanup-report` artifact.
Restore a branch with `git push origin <sha>:refs/heads/<name>`. Deletions are capped by
`max_deletes` (default 500) per run. The workflow also tries to turn on "Automatically
delete head branches"; if the token lacks admin, toggle it in Settings > General.

## Local checks

Before pushing, run `./build.sh` (Linux) or `./build.ps1` (Windows), and
`dotnet format --verify-no-changes` on the solution when C# changed. CodeQL
and secret scanning run in CI only.

## Security notes

- Third-party actions are pinned to full commit SHAs, with the version in a
  trailing comment. Do not switch them to tags.
- Workflows use `permissions: contents: read` by default. `codeql.yml` adds
  `security-events: write` only to its analysis job, because CodeQL needs it
  to upload results.
- No workflow needs a secret for the checks above.
