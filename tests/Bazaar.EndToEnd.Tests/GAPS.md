# End-to-end gaps

Found while building the smoke harness (`Bazaar.EndToEnd.Tests`). Each gap is also a test in `GapTests.cs` that fails if its row here is dropped (no skips, doc 34). The harness
does not work around a gap silently: where it has to stand in for a missing step, the stand-in is named here.

What the harness proves today, on every Linux CI run: the real `Bazaar.Server.Host` process migrates an empty Postgres database,
starts, reports ready, refuses a wrong token, accepts the dev token, lets a headless wire client send a mention in a group chat, has
the agent answer through the real gateway (FreeLLMAPI source pointed at a keyless stub model), writes the reply to the log.

| # | Gap | Stand-in used by the harness | Needed from |
|---|---|---|---|
| 1 | No first-run install path to run. The host starts only from hand-written configuration. The setup wizard (#824, #914, #952 and later), the managed Postgres bundle and service registration are not run end to end. | External Postgres from `BAZAAR_TEST_PG`, `migrate` run by hand, config as command-line keys. | Setup thread, Packaging thread |
| 2 | Nothing creates a company, a group chat or an agent at run time: no wire request, HTTP route or setup step. There is no agent record either; the dev seed reads its agents from configuration and the policy comes from the dev seed. | Rows for one GC and two members written straight into `gc` and `gc_member`; one agent listed under `Bazaar:DevAgents:Agents`; policy from `DevAgentPolicySeed`. | Company, Souls and Identity threads. Update 2026-12-09: the setup plan routes are on `main` (`src/Bazaar.Server.Setup.Http/SetupEndpoints.cs`: `POST /setup/plans` and `POST /setup/plans/{hash}/apply`). The harness still seeds the company by hand; switching it to those routes is open. |
| 3 | Sign-in is the dev bearer token (`Bazaar:DevAuth`). Pairing, signed access tokens and refresh (#797, #807, #974) are not exercised, and the dev token is refused outside local development by design. | `Bazaar:DevAuth` with a token from an environment variable. | Remote auth thread. `POST /auth/handoff` is on `main` (`src/Bazaar.Server.SignIn/AuthHandoffEndpoints.cs`), served only while `signin:enabled` is on. The harness does not call it. |
| 4 | The "client" is `WireClient` from `Bazaar.Client.Abstractions` only. No sign-in screen, no create-company screen and no chat view runs headless against a real server. | A scripted `WireClient`. | GUI shell thread (`Avalonia.Headless`) |
| 5 | Mostly done. `BoardTaskTests` runs the board step end to end: the owner assigns a card over the wire, the wake loop runs a turn through the gateway, the agent moves the card to Review with `kanban.transition`, and its reply is posted in the card's GC. Not exercised: the coding harness and a GitHub merge. | The agent row, tool grant, card and its commit link are written by the harness; the agent has no Soul (`--Bazaar:Gc:AgentPost:RequireSoulBinding=false`, `Harness/EndToEndFixture.cs`; the option defaults to true, `src/Bazaar.Server.Agents.Abstractions/Turns/Posting/AgentPostRefusedException.cs:39`); the model is scripted to call the tool once. | Agents, coding and GitHub threads |
| 6 | ~~Bug: model usage silently dropped~~ **Fixed:** config-defined providers are written to `gw_provider` at start (`GatewayProviderRowSync`) and the gateway logs a swallowed usage error. The metering test now runs. | None. | Done |
| 7 | The service-host provider reports "no usable provider" on a plain Linux box (systemd not running). Fine for CI, but the log says it at info level, not as a state the operator can act on. | None. | Host thread |
| 8 | `KekConfigured=False` in the start log, yet GC bodies are written (a body key exists some other way). It is unclear whether a server without a configured KEK is meant to start. | None. | Security thread |
| 9 | ~~No `Coding:Harness:Repo` setting.~~ Added by #788 (`ICodingTaskWorkspace`, default repo from the setting). The harness uses a throwaway git repo (`SampleRepo`, one failing `sh` test) as the repo behind a `sample` repo id. The running host does not read the setting for any turn yet: the hosting code that reads it (`src/Bazaar.Server.CodingRunner/Hosting/CodingTaskWorkspaceHostExtensions.cs:44`) has no entry in `distribution.json`. | `SampleRepo` plus the repo source in `TaskWorkspaceFlow`. | Coding thread |
| 10 | Nothing in the running host turns an agent reply into work. `CodingTaskSessionHook` calls `OpenAsync` at turn start (`src/Bazaar.Server.CodingRunner/Hosting/CodingTaskSessionHook.cs:37`), but `CodingRunner` has no entry in `distribution.json`, so the running host does not run that hook. `AcceptanceTests` composes the real flow in process (`TaskWorkspaceFlow`, as `CodingTaskWorkspaceHostTests` does): worktree on `agent/<task>`, commit through `CodingGitService`, doc 17 checks from `Bazaar.Server.Coding`. It applies the diff and runs the tests itself. Push and draft PR are not run (`FakeHostPushPort`). | `TaskWorkspaceFlow`, `AcceptanceTests`. | Agents thread (turn loop), Coding thread (tool runner), GitHub thread (push, PR) |
| 11 | The model is scripted (the stub returns the fix when it sees the task id). No real model has been shown to find the fix. | `StubModelServer.AddScript`. The Claude Code route (#1066) can replace it when merged. | Gateway thread, owner keys |

`AcceptanceTests` proves today: the owner asks over the wire, the agent answers through the real gateway, the diff applies in its own worktree, the repository's test goes from failing to passing, the doc 17 checks raise no flag, one commit lands on `agent/<task>` and main is untouched. A second test shows a "fix" that weakens the test passes the test yet is flagged and not committed.
| 12 | The draft PR step is covered only at the adapter. `DraftPrTests` runs the real `GitHubAdapter` against `StubGitHubServer` (https, self-signed, trusted only by the test client) and shows a draft PR is opened once per branch. Not covered: the branch push (`GitWorkspace.PushAsync` accepts only an https GitHub origin and an installation token), and the host path to it. `GitHubOptions.BaseUrl` exists (`src/Bazaar.Server.Git.GitHub/GitHubOptions.cs:14`) and defaults to `https://api.github.com/`. Whether the running host binds it from configuration, and how the host process would trust the stub's certificate, is not re-verified here, so the running host is not yet shown to be pointable at the stub. | `StubGitHubServer`, adapter called in process. | Git and GitHub thread (GitHub Enterprise base address setting, push origin allow-list), Coding thread (`git_push_draft_pr` in the host) |

Open follow-ups for the push lead: gaps 2 and 3 block "create a company" and "sign in" for a real person; gap 4 blocks any claim
that a client works end to end.

The Claude Code provider (#1066) has a fake CLI under `tests/Bazaar.Server.Providers.ClaudeCode.FakeCli`; the harness uses the FreeLLMAPI stub instead, which needs no merged PR. A second run on the `claude-code` route can be added after #1066 merges.

## Skips that need hardware or a database (tracked, doc 34)

A skip passes without proving anything, so the verification gate counts skip sites (`Skip =`, `Assert.Skip`, `Assert.SkipWhen`,
`Assert.SkipUnless`) at base and head and fails a change that raises the count. Remaining known skips:

- Database tests skip only on Windows with no PostgreSQL available. Run `scripts/get-test-postgres.ps1` once (installs to
  `V:\TOOL\postgres`) or set `BAZAAR_TEST_PG`; then they run, and the test process prints
  `[bazaar-test-pg] origin=...; test databases created=N` so the run shows how many database tests ran.
- Needs a real Hyper-V host (the NUC): `HyperVEgressEnforcerTests` real-host test, `RealHostTests` in `Bazaar.Server.VmMounts.Providers.Tests`.
- Needs a real network or terminal: `WebTransportRealNetTests`, `CalcinatoPtySmokeTests`.
