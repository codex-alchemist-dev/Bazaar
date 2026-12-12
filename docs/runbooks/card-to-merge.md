# Fresh-install card proof (runbook)

Source: `docs/design/34-testing-strategy.md`, "Fresh-install proof"; `docs/design/12-kanban-and-dependencies.md`, "Commit links"; `docs/design/16-vms-and-sandboxing.md`, process guest; `docs/design/17-coding-agent-harness.md`. Run it after a change to setup, the Talent Pool hire, dispatch, the coding harness or the board.

## What it does

`scripts/proof/card-to-merge.sh` wipes `/opt/bazaar`, installs a clean managed instance (`scripts/install/install-linux.sh --development`) with `Setup.Coding` and `Setup.Team` on and the Claude lane pointed at a scripted model, and takes a card from Ready to Review:

1. The owner's software device key signs the `work-loop` tool bundle once (`tests/Bazaar.InstallProof grant`); the team step hires the Architect, Backend Engineer, Reviewer and Test Engineer.
2. A sample repo with one wrong function, the guest agent and the work-share mount point are created.
3. `seed` writes the named stand-ins (`tests/Bazaar.InstallProof/Seed.cs`, listed in `tests/Bazaar.EndToEnd.Tests/GAPS.md` row 13).
4. The host restarts with the coding harness and the process guest. `run` sends a GC message, pins it as a card, moves it to Ready; dispatch assigns it; the scripted engineer turn moves it, reads, searches (`search`, `repo_map`), patches, runs checks, commits, runs the checks on the commit, moves it to Review, calls `review` (the script checks the host log for the diff, card, chat and check counts the review sources read, then that the call succeeded, the hired Reviewer's approval flag is on the card and its post is in the card's chat) and schedules a follow-up.

## Run

```
sudo scripts/proof/card-to-merge.sh --timeout-seconds 300
```

Options: `--out DIR` (default `/tmp/bazaar-card-to-merge`: driver build, install log, `run.out`, the device key), `--skip-install` (reuse the install, only for repeating the last steps), `--timeout-seconds N`. It needs the .NET SDK on `PATH` (or `DOTNET_ROOT`), root, and ports 7390 (host), 7391 (scripted model) and 54320 (managed Postgres) free. Do not run it on a machine that holds a real install.

## Team loop

`sudo scripts/proof/card-to-merge.sh --team` runs the same install and then `tests/Bazaar.InstallProof team` instead of `run` (docs/design/34 "Team-loop proof"): planner opens a chat and hands the card over in it, the engineer loads an approved skill and codes, the reviewer is asked in the chat (asked again after 45 s when the first ask gets no review), reviews and moves the card to Done. The driver prints each check as `ok`/`FAIL`, then the chat as a client reads it (author, pings, attachments, text), the turns, tool results and memory episodes, and ends with `TEAM LOOP PROVEN` (exit 0) or `TEAM LOOP FAILED`. Output is in `$OUT/team.out`. `--skip-install --team` repeats the run on the same install (titles carry a run id); a reviewer that failed during an earlier run may be resting for up to 15 minutes (provider-down capacity block), so wait or reinstall.

## Reading the result

The driver prints one line per change of the card (state, version, assignee, the tool calls with their status) and ends with the agent branches, the `check_runs` rows and the follow-up trigger. Exit 0 means the card reached Review. The host log is `/opt/bazaar/host.log` (earlier starts in `host.history.log`). Typical failures and their causes are in the PR that added the script.

## Not covered

Push, draft pull request, owner-signed merge and the move to Done (no GitHub App; doc 21 has no setting for a push host other than github.com), a real model and a real VM.
