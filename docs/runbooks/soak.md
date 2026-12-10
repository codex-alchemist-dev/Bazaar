# Whole-install soak (runbook)

Source: `docs/design/34-testing-strategy.md`, "Whole-install soak"; `docs/design/06-agent-runtime.md`, "Slow turns and crashed turns". Run it before a release, and after a change to the scheduler, the turn runner, leases, recovery or the managed Postgres lifecycle.

## What it does

`scripts/soak/soak.sh` installs (or reuses) a managed Linux instance, points the gateway at a scripted OpenAI-compatible model (`tests/Bazaar.Soak`), and runs several agents against it:

- a mention probe about every 30 s per lane (must be answered),
- a board probe about every 90 s (an assigned card must reach Review),
- a chain probe about every 180 s (a planner agent creates a card, a worker agent claims and finishes it).

The model makes about 1 call in 250 take 135 s (longer than the shipped 120 s lease) and fails about 1 call in 100, on purpose. At 25 %, 50 % and 75 % of the run the script restarts the host (SIGTERM), kills the Postgres postmaster (SIGKILL) and kills the host (SIGKILL).

## Run

```
sudo scripts/soak/soak.sh --minutes 120 --agents 6 --out /var/tmp/soak-$(date +%Y%m%d)
```

Use `--skip-install` to reuse an existing install, `--no-faults` for a clean baseline, `--lease N` to set `Bazaar:Turns:LeaseSeconds`, `--keep-running` to leave the host up. Do not build while it runs (CPU contention skews latencies). For a long run in a cloud session, start it with `nohup ... &` and poll the output.

Exit codes: 0 every probe finished, 1 some probe stalled, 2 the soak could not run.

## Reading the report

`$OUT/REPORT.md` holds the fault timeline, probe latencies (percentiles per kind), probe outcomes, a final database report, growth of RSS, threads, descriptors and Postgres connections, and the host's grouped warnings and failures. Raw data: `probes.jsonl`, `process-metrics.csv`, `db-metrics.csv`.

What must be true at the end:

- No probe timed out after a fault window (probes sent while the host was down are expected to retry).
- No turn stays `running` and no inbox item stays `claimed` for more than 10 minutes.
- Leases held at the end belong to live turns only.
- RSS, threads and connections level off.

`gc_digest` inbox items stay pending until the digest cadence (2 h); expect them to grow with the agent count during the run.

## Findings (2026-12-10)

Fixed, each with tests: a scheduler pass waited for its slowest turn, so one slow model call stopped every agent's wakes; an expired lease was taken over without recovering the dead holder's turn and inbox claims (turn `running` and item `claimed` forever); leases were renewed only before each step, so a model call longer than the lease lost the turn, and the holder was not unique per turn; managed Postgres stopped before the host's turns finished at SIGTERM; the first-run seed wrote the owner into the General GC with role `owner`, which the membership reader rejects, so the digest producer failed on that GC.

Measured on a clean managed install, 6 agents, scripted model with 1 slow call (135 s) per 250 and 1 failure per 100, host SIGTERM, postmaster SIGKILL and host SIGKILL at 25, 50 and 75 %:

- 60 minutes, loop guard lifted: mentions 594 of 601 answered within 5 minutes (p50 1.5 s, p95 2.6 s), board cards 188 of 197, chains 68 of 81. No turn running or item claimed for more than 10 minutes at the end, no lease held, no guard trip. The misses are late replies after a failed or slow model call (retry backoff) and board probes where the turn ended without the scripted transition; the board misses were the scripted model's fault, not the host's: an assignment turn's text ends with the chat's latest message, which can be another probe's marker, and the model picked that probe's tool call. The model now picks the earliest marker in the text (the assigned card). After that fix board probes were 75 of 75 and 63 of 67 in later 20 minute runs, and 0 misses in a 14 minute run; chain probes that ended unclaimed were a worker turn that claimed two assignment wakes at once while the scripted model made one call; the model now works through every marker in a turn (one per tool result). Last 20 minute run with all three faults: board 75/75, chain 31/33, mention 224/225; every wake ended `done`, none left pending or claimed. The remaining misses had two wakes in one turn (the model only reads the last user message) or a reply without the probe token; not host losses.
- 120 minutes, shipped guards: after about 5 minutes the loop guard (30 wakes per agent per hour, 20 agent messages per GC) stops waking the agents, as designed, so most probes time out. No stuck turns or leases, RSS flat (about 250 to 350 MB), 24 to 38 threads, about 1,850 descriptors, 17 to 33 database backends. The soak lifts the guard limits unless `--shipped-guards` is given.
- `gc_digest` inbox items wait for the 2 h digest cadence and grow by about 11 per minute with 6 agents (677 pending after an hour); they are not a stall.
