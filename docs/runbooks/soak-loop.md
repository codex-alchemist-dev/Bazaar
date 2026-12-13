# Work-loop soak (runbook)

Source: `docs/design/34-testing-strategy.md`, "Work-loop soak" (PROPOSED); `docs/design/09-work-life-simulation.md`; `docs/design/38-ryusei-fuda.md` ("Planning round"); `docs/design/12-kanban-and-dependencies.md`. Run it after a change to the planning round, dispatch, revive, handover, the shift scheduler, the wake gate or the loop guards.

## What it does

`scripts/soak/soak-loop.sh` (root, Linux, wipes `/opt/bazaar`) installs a clean managed instance with `Setup.Coding` and `Setup.Team` on (`team.intake` and `team.work_loop`), signs the `work-loop` bundle with a software owner device key, which hires the roster, and then runs `tests/Bazaar.LoopSoak`:

- three active roadmap objectives in the Vault index, and nobody sends a message;
- a compressed work schedule written into every roster agent's `agent_schedule` (default: a 30 minute cycle with 20 minutes of work, so two shifts and two rests an hour; the Reviewer and Test Engineer are offset 5 minutes);
- the planning round on a 10 minute interval, revive with a 6 minute idle gap, shipped loop guards, shipped scheduler tick;
- a scripted model (`LoopModel`): the planner makes two cards per round from the objectives in its context, an engineer claims the card it was woken for, adds a note file in the process guest, runs the server's checks, commits and moves the card to Review. 15 % of cards stall once (the engineer claims, then stops), 3 % never finish; about 1 call in 500 is slow (135 s) and 1 in 200 fails;
- the owner's part: a Review card is moved to Done over the wire three minutes after it arrives (the stand-in for a merged pull request);
- every 40 minutes after the first 25, a host SIGTERM restart, a Postgres postmaster SIGKILL or a host SIGKILL, in turn.

## Run

```
sudo scripts/soak/soak-loop.sh --minutes 480 --out /var/tmp/soak-loop
```

Options: `--cycle-minutes`, `--work-minutes`, `--fault-every-minutes`, `--no-faults`, `--planning-every`, `--accept-after-minutes`, `--stall-probability`, `--zombie-probability`, `--skip-install` (only when the host is already up). Do not build while it runs. A cloud session kills background processes when the session's turn ends: keep the session turn open (poll with `sleep`) for the whole run.

## Reading the result

`$OUT/REPORT.md` holds the fault timeline, the driver summary (cards by state and creator, card events, revive counts, handed-back cards, planning fires, turns by status and wake reason, guard events, ward stays, server-composed agent messages, turns that started off shift), host growth and the host's grouped warnings. Raw data: `loop-metrics.csv` (every minute), `process-metrics.csv`, `host.log`.

Stand-ins (named): the owner device key, hired agents set Active, a VM row and golden image per coding agent, the compressed schedules, the sample repo, a trust line in `pg_hba.conf`, the Review-to-Done move by the driver. Not covered: push, draft PR and merge on a real forge, a real model, a real hypervisor guest, Windows.

## GC visibility probe

`scripts/soak/soak-gc-probe.sh [--port 54320]` reads the running soak's Postgres (read-only) and prints: messages per GC kind and author, cards whose owner posted in the card's origin GC (a visible hand-off), loop guard trips with whether a system notice follows in the same GC, duplicate agent posts in one second, and inbox items still pending after 10 minutes. Bodies are sealed, so it counts events, not text. Run it during and after a soak and put the tables in the report (owner rule 2026-12-12: hand-offs are visible chat messages).
