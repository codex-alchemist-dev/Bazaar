# Fresh-install card proof (runbook)

Source: `docs/design/34-testing-strategy.md`, "Fresh-install proof"; `docs/design/12-kanban-and-dependencies.md`, "Commit links"; `docs/design/16-vms-and-sandboxing.md`, process guest; `docs/design/17-coding-agent-harness.md`. Run it after a change to setup, the Talent Pool hire, dispatch, the coding harness or the board.

## What it does

`scripts/proof/card-to-merge.sh` wipes `/opt/bazaar`, installs a clean managed instance (`scripts/install/install-linux.sh --development`) with `Setup.Coding` and `Setup.Team` on and the Claude lane pointed at a scripted model, and takes a card from Ready to Review, then (unless `--no-forge`) through push, draft pull request, owner-signed merge and Done against a local GitHub-compatible forge:

1. The owner's software device key signs the `work-loop` tool bundle once (`tests/Bazaar.InstallProof grant`); the team step hires the Architect, Backend Engineer, Reviewer and Test Engineer.
2. A sample repo with one wrong function, the guest agent and the work-share mount point are created.
3. `seed` writes the named stand-ins (`tests/Bazaar.InstallProof/Seed.cs`, listed in `tests/Bazaar.EndToEnd.Tests/GAPS.md` row 13).
4. The host restarts with the coding harness and the process guest. `run` sends a GC message, pins it as a card, moves it to Ready; dispatch assigns it; the scripted engineer turn moves it, reads, searches (`search`, `repo_map`), patches, runs checks, commits, runs the checks on the commit, moves it to Review, calls `review` (the script checks the host log for the diff, card, chat and check counts the review sources read, then that the call succeeded, the hired Reviewer's approval flag is on the card and its post is in the card's chat) and schedules a follow-up.
5. Forge leg: before the first host start the script starts the stub forge (`tests/Bazaar.InstallProof forge`, `StubGitHubServer`: REST, an App installation-token route, a git remote over https, an events feed) on port 7392 and imports two generated App keys (`github-app import`: one for the engineer, one named `owner-merge`). The engineer's scripted turn calls `git_push_draft_pr`; the draft PR opens and a `pr` link appears on the card; the owner device signs the merge (`POST /git/github/repos/{owner}/{repo}/prs/{n}/merge`); the events poll (every minute) reports the merged PR and the card moves to Done. Each forge step is also a line in the card's chat (PR opened, review requested, PR merged; module `ryusei-forge-lines`): the driver reads them over the wire (`GcHistory`) and the run fails when one is missing.

## Run

```
sudo scripts/proof/card-to-merge.sh --timeout-seconds 300
```

Options: `--out DIR` (default `/tmp/bazaar-card-to-merge`: driver build, install log, `run.out`, the device key), `--skip-install` (reuse the install, only for repeating the last steps; dispatch caps offers per agent per hour and the stub's event ids repeat, so a full run is the real proof), `--skip-grant`, `--no-forge` (stop at Review),  `--timeout-seconds N`. It needs the .NET SDK on `PATH` (or `DOTNET_ROOT`), root, and ports 7390 (host), 7391 (scripted model), 7392 (stub forge) and 54320 (managed Postgres) free. Do not run it on a machine that holds a real install.

## Team loop

`sudo scripts/proof/card-to-merge.sh --team` runs the same install and then `tests/Bazaar.InstallProof team` instead of `run` (docs/design/34 "Team-loop proof"): planner opens a chat and hands the card over in it, the engineer loads an approved skill and codes, the reviewer is asked in the chat (asked again after 45 s when the first ask gets no review), reviews and moves the card to Done. The driver prints each check as `ok`/`FAIL`, then the chat as a client reads it (author, pings, attachments, text), the turns, tool results and memory episodes, and ends with `TEAM LOOP PROVEN` (exit 0) or `TEAM LOOP FAILED`. Output is in `$OUT/team.out`. `--skip-install --team` repeats the run on the same install (titles carry a run id); a reviewer that failed during an earlier run may be resting for up to 15 minutes (provider-down capacity block), so wait or reinstall.

## Reading the result

The driver prints one line per change of the card (state, version, assignee, the tool calls with their status) and ends with the agent branches, the `check_runs` rows and the follow-up trigger. Exit 0 means the card reached Review. The host log is `/opt/bazaar/host.log` (earlier starts in `host.history.log`). Typical failures and their causes are in the PR that added the script.

## What a real install needs from the operator

The proof uses stand-ins where only the owner can supply a real thing (doc 21): one GitHub App per agent (App id and private key, installed on the repository, imported with `Bazaar.Server.Host github-app import --agent <id> --app-id N --key-file F`), one more App for the owner merge credential imported under the name `owner-merge` with `Bazaar:GitHub:MergeCredential:InstallationId` set, the coding repository registered with its installation id and an https `origin`, `Bazaar:GitHub:Ingress` (installation id, repository, and `AgentId`, the agent whose credential reads the events feed), a standing `github:repo:<name>` credential lease for each agent (no code creates the Passport credential an App key's lease hangs on, so the proof seeds the rows), and `github.api_base_address` and `github.web_base_address` for a GitHub Enterprise Server. GitLab is not covered: the coding repository directory and push port are GitHub-only, the merge-request card link form is OPEN (doc 12) and the merged fact is GitHub-only.

## Not covered

A real GitHub or GitLab account (the forge is a stub that accepts any signed App token), a real model and a real VM.
