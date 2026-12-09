# 37. Distribution matrix and packaging

Status: PROPOSED (rewritten 2026-11-12 for the owner's one-click company build). Scope: how every Bazaar component is packaged, installed, updated and produced. Extends doc 30 (Linux client and packaging) and doc 28 (Windows client); where they disagree, this doc and `DECISIONS-LOG.md` win once the owner accepts it.

## 1. Principles

- **Packaging is a component.** Each package format is a Bazaar Component: its own project under `packaging/`, one `AddBazaarX()`-style registration where it runs in code, contract-only dependencies, and `TODO(component)` markers until the component model merges.
- **One version, many artifacts.** Every artifact carries the same product version (`VersionPrefix` in `Directory.Build.props`, see `docs/VERSIONING.md`). The display form is plain SemVer with the commit appended (`0.MM.PP+commit`, owner, 2026-11-12), and the machine form is the same base version. `VERSIONING.md` section 1 is the source, so this doc follows it.
- **The server is the build station (owner decision, 2026-11-12).** Each Bazaar company runs its own `Bazaar.Server`. The server installer builds that company's client installers in one click and leaves them in an output folder. No terminal, no scripts, no SDK setup, and no build steps happen outside the installer window. Section 4a defines this.
- **This repo ships server builds only.** The shared source builds server packages and the build pipeline that a company server uses. Client packages are produced per company, never published as a single generic client.
- **Signing is parked, not skipped.** Every artifact is produced unsigned by default and signed when the company supplies a certificate or signing account. Unsigned builds are labelled as such in the output folder.
- **No silent defaults.** Registering a handler or a default app is declared in the package, then the user is sent to the OS settings page to make it the default. Never write UserChoice.
- **Server and client are separate tracks.** A Windows service needs a machine-level installer. Velopack is for the per-user client only (doc 28, doc 30).

## 2. Distribution matrix

Who builds what: **company server** (on the operator's machine, via the server installer) or **repo CI** (server packages only).

| Platform | Artifact | Who it serves | Produced by | Status |
|---|---|---|---|---|
| Windows server | MSI (WiX v5), registers `Bazaar.Server` service, data under `%ProgramData%`, MajorUpgrade | Self-host (operator's PC) | Repo CI | Build now |
| Windows server | MSIX | Not for the service (doc 30 gap) | n/a | Out of v1 until spiked |
| Linux server | systemd unit plus tarball, `.deb`, `.rpm` | Headless server | Repo CI | Build now |
| Server (any OS) | OCI image (Compose file, multi-arch) | Container hosts | Repo CI | Build now |
| Windows client | MSIX (sideload first) | That company's Windows devices | Company server, one click | Build now (pipeline) |
| Windows client | Velopack per-user installer, delta updates | Auto-update path | Company server, one click | Build now (doc 28) |
| Windows client | Unpackaged zip (portable) | Anyone without an installer | Company server, one click | Build now |
| Windows client | winget, Scoop, Chocolatey manifests for the company's own feed | Company devices | Company server, one click | Manifests now; publication parked |
| Linux client | Flatpak bundle (local repo) | That company's Linux devices | Company server, one click | Build now |
| Linux client | AppImage | Portable Linux | Company server, one click | Build now |
| Linux client | `.deb`, `.rpm`, Snap manifest | Debian/Ubuntu, Fedora/RHEL, Snap | Company server, one click | Build now; store push parked |
| Android | APK (sideload) and AAB (Play) | That company's Android devices | Company server, one click | APK now; Play upload parked |
| macOS | `.pkg` and `.dmg`, Homebrew cask | macOS clients and server | Company server (macOS host) | Owner to confirm (section 6) |

Parked items (need the owner's accounts or secrets) are listed in section 7.

Each company build is a set built from the same source with that company's module list and baked layout and theme (doc 41 sections 4.1 and 4.13). Two companies never share a client binary.

## 3. Versions and channels

- Tags: annotated, immutable, `v00.MM.PP` (`vX.Y.Z[-pre]` from v1.0.0). Tags map one-to-one to the machine version.
- Channels follow `VERSIONING.md` section 3: LTSC, Stable, Beta, Alpha, Latest-Commit. The company server carries the channel it was installed on, and its client builds carry the same channel label.
- Clients and the server read the channel from their own settings; the operator chooses it.
- The installer refuses a downgrade and reads the installed schema version before replacing files (doc 30, section 5).

## 4. Release pipeline (repo CI)

1. A tag on `main` triggers `release.yml` (GitHub Actions).
2. Build jobs run in parallel: Windows (PC or hosted Windows runner), Linux (CI), macOS (CI, when enabled).
3. Each job builds the server packages (section 2), runs its tests, and writes `SHA256SUMS`.
4. Signing steps run only when the secrets exist. Without them, the artifact is published unsigned and the release notes say so.
5. The GitHub Release is created as a draft, then published after every required server artifact is present.
6. The pipeline also publishes the company build pipeline itself (section 4a) as a server package, so every company server can build its own clients.

No artifact is built on a developer machine and uploaded by hand. No client binary is published from this repo.

## 4a. Company build on the server (one click)

Running the server installer produces the company's client installers in an output folder. The installer does all of the following, with no user action after the first click:

- **Bundled toolchain.** The server installer carries (or fetches on first run, see the spikes) the build toolchain the clients need: the .NET SDK for the target, and the platform packaging tools. The user installs nothing separately.
- **Platform packaging preparation.** The installer prepares what apt, flatpak and the other formats need (repository metadata, the local Flatpak repo, the `.desktop` and `xdg-mime` files) so the outputs are ready to install.
- **Inputs.** The company's module list, the baked default layout and theme (doc 41), the channel, and the company's signing settings. The server writes these from its own company configuration; the user does not hand-edit build files.
- **Outputs.** One output folder per build, for example `out/CDAX/` containing `CDAX.msix`, `CDAX.apk`, the Velopack feed, the Flatpak repo and a `SHA256SUMS` file. Unsigned outputs are labelled in a `README.txt` in the folder.
- **Failure.** A failed platform build leaves the other outputs in place and writes a plain report in the output folder. The server never publishes partial builds as complete.
- **Regenerate at will (owner, 2026-11-12).** The server is not limited to the installer step. Because the company's clients come from the same source, the server can rebuild `.msix`, `.exe`, `.apk` and the other outputs whenever a module, layout, theme or toolchain changes. The output folder is refreshed, and a build history is kept.
- **In-place client updates (owner, 2026-11-12).** A client updates itself from its own company server, not from a public feed. The server publishes the new build and the client pulls it, verifies the hash and signature, and applies it through its platform's updater (Velopack on Windows, doc 28; the matching path on other heads). The client never fetches code from anywhere except its own server. Mechanism details are an open spike (S-B5).
- **Trust at first run (owner decision, 2026-11-12).** A client built by its company's own server is trusted at first run, with no approval step. Other devices and accounts still go through the approval flow in doc 32.
- **Discovery instead of pairing (owner, 2026-11-12; no device pairing, owner 2026-11-16).** Each company build carries that company's server identity (key pin and reachable address) baked in, so a freshly installed client connects to its server with no pairing step. Connecting never needs a LAN (owner, 2026-11-12). Doc 32 no longer has a pairing flow. The reachable path is an open spike (S-B6).
- **No internet at install (owner, 2026-11-12). The installer never halts for lack of network. It finishes installing the server. The server then defers every download (SDKs, NuGet packages, Flatpak runtimes) until a connection is detected, and it builds the client installers once everything it needs is present and runnable. Until then the output folder shows the state (for example "waiting for network, 3 of 5 downloads done"). The server resumes on its own; the user does nothing.
- **Scheduling.** A build runs on install, on an update of the server, or when the company changes its module list or baked layout. It is one job on the server, visible in the Observatory (doc 23), never a separate tool.

**Module selection and the rebuild queue (PROPOSED, coordinator, 2026-11-22).** Status: PROPOSED. This fixes where the selection lives so the web panel (doc 51) and the TUI (doc 58) share one store. Module placement: `Bazaar.Server.CompanyBuild.Postgres` (the Postgres store beside the company build module; it implements `IAdminModuleSelection` of `Bazaar.Server.WebAdmin.Abstractions`). No new setting is added and no floor is loosened.

- **Where the selection lives.** In the settings store, the install-scope key `modules.selection`. The value is `{"revision": N, "modules": ["id", ...]}`. Before the first commit there is no row: revision 0, and every catalogue module counts as selected (the shipped default; PROPOSED). Only the module-selection store writes the key.
- **Commit is compare-and-set.** A commit names the revision the caller saw. It succeeds only when that is still the stored revision, and then stores revision + 1. A stale revision changes nothing and is a conflict (the panel's 409), answered with the current revision. A selection is validated first: every id must be in the catalogue, every hard dependency must be selected, and a kernel module cannot be removed. A dry run (preview) runs the same checks, writes nothing and lists what is added and removed.
- **Catalogue.** The server publishes its module list (id, version, kind as the tag, hard dependencies) into the `module_catalogue` table at start, so the separate TUI process reads it without referencing the host.
- **Rebuild queue.** Table `module_rebuild`, one row per job, states `queued`, `running`, `succeeded`, `failed`. **The selection revision is the idempotency key:** one rebuild per revision, enforced by a unique constraint. A repeated start for a revision that already has a job returns that job (the request's own `Idempotency-Key` also returns the first result). **One concurrent rebuild:** a partial unique index allows at most one `queued` or `running` row, so a start for a newer revision while one is active is refused with the active job's id (the panel's 409). A `failed` job is not re-queued for the same revision; a new committed revision builds again (the build runner's own bounded retries of section 4a happen inside one job and count as its attempts). Starting needs a committed selection (revision 1 or later).
- **Lease, reclaim and backoff (PROPOSED, weekly audit 2026-12-07 W4).** Status: PROPOSED. A host that dies mid-rebuild must not leave a `running` row that blocks every later rebuild through the one-active index. Migration `module_selection/0002` adds `lease_owner`, `lease_expires_at`, `heartbeat_at`, `not_before` and `release_count`. A claim takes a lease (default 10 minutes) and the runner renews it on a heartbeat (default every minute) for as long as the job runs; a heartbeat that finds the lease gone cancels the job's work. Every claim first reclaims `running` rows whose lease expired (a row with no lease counts as expired): a job with fewer than 2 attempts goes back to `queued` with the summary "abandoned: the host stopped mid-rebuild", otherwise it ends `failed` with that reason, so a later revision builds. A job put back for a pending owner approval gets `not_before` set by exponential backoff with jitter (30 seconds doubling, at most 15 minutes) so the queue does not re-ask every poll. The module's readiness reports a `running` job whose lease expired as a warning. The server build step (`dotnet publish`) is bounded: setting `ModuleRebuild:Build:Timeout` (default 30 minutes; at least one second), the whole process tree is killed at the limit or on cancel, captured output keeps only its tail (`ModuleRebuild:Build:OutputMaxKib`, default 256), and a timeout fails the job with a typed reason. No setting loosens a floor and no DECIDED item changes.
- **Who runs the job.** The company build module owns the work: a worker claims the oldest queued job (`queued` to `running`, attempt + 1), runs the company build for that revision's modules, and completes it as `succeeded` or `failed` with a report summary. A failed build leaves the previous selection live and says so in the report, as above. The worker that calls the pipeline is not built yet; until it is, started jobs stay `queued`.

Feasibility questions are spikes, not assumptions. Each must be answered before this section is built:

- **S-B1 Android SDK bundling.** The Android SDK and the .NET Android workload are large. Measure the installer size if bundled, against the time to download on first run. Doc 29 keeps the Android head out of the default solution, so the company build must add it on demand.
- **S-B2 Offline builds.** Whether a company server can build all clients with no network after install. The toolchain, NuGet packages and Android SDK must be cached in the installer.
- **S-B3 Signing keys.** Where signing keys live. Keys held by the company server are convenient but put signing on the server. Keys held off-server need an extra step, which conflicts with "no user steps". See the open decision in doc 41.
- **S-B5 In-place update.** Which updater each head uses, how the client verifies a server-issued build (hash plus signature), and whether a failed update rolls back.
- **S-B6 Server discovery.** Decided 2026-11-12: a fresh client finds its company server through an address and key pin baked into the company build. No pairing code is needed. Owner rule (2026-11-12): connecting and pairing never need a LAN. The baked address must be reachable from any network. Reachability options, in order of preference: a tunnel such as Cloudflared (Conduit.Cloudflared) with a registered domain; Conduit relay options (doc 39, on PR #358); port forwarding last. Port forwarding is supported because the design is modular, but it is never assumed and never recommended unless the operator has proper networking and security in place. Open within the spike: how the address stays valid when it changes.
- **S-B4 Linux packaging without a terminal.** Whether `.deb` and Flatpak outputs can be produced by a server running as a service, with no user shell.

## 4d. Windows clean-run check and support bundle (PROPOSED, 2026-11-22)

Status: PROPOSED. Needs no new owner decision: it applies doc 43's redaction floors and the "No silent defaults" principle, and adds no setting that loosens a floor. Module placement: `Bazaar.SupportBundle` plus `Bazaar.SupportBundle.Abstractions` (doc 40 rule: every feature is its own module). The Windows head only composes it.

**Goal.** Before a Windows client build is called releasable, a script proves that the published exe starts cleanly on a machine that has never run Bazaar, and that a failure leaves enough evidence to diagnose it without a remote session.

**Clean-run check** (`packaging/tools/clean-run-windows.ps1`, PowerShell 7 or Windows PowerShell 5.1):

1. Inputs: `-PublishDir` (the output of the release publish, as in `publish-smoke.yml`) and a required `-WorkDir`. The script refuses a `-WorkDir` on the system drive unless `-AllowSystemDrive` is passed, and CI passes it only on disposable hosted runners. On the owner's PC the work directory is on a non-system drive, never `C:`.
2. It copies nothing into the real user profile. It sets `BAZAAR_DATA_DIR` (the client's data directory override, read by the support-bundle module because the OS known-folder API ignores `LOCALAPPDATA`) and `USERPROFILE`, `APPDATA`, `LOCALAPPDATA` and `TEMP` to folders under `-WorkDir` for the child process, so a "fresh machine" is simulated without touching the real one. No registry write, no service, no handler registration.
3. Check 1, files: the entry exe exists, and when a `SHA256SUMS` file is next to it every listed hash matches.
4. Check 2, headless start: it runs `Bazaar.Client.Windows.exe --self-check --report <WorkDir>\selfcheck.json`. The flag runs the same module load and manifest checks as a normal start (doc 41 section 8), builds the pane registry, then exits without showing a window and without opening a network connection. Exit code 0 means every check passed. The report is JSON, schema `bazaar.selfcheck/1`, one entry per check with an id, a pass or fail and a short reason.
5. Bounded time (applies to check 2): the process must exit within `-TimeoutSeconds` (default 60). A timeout kills the process tree and counts as a failure.
6. Check 3, log hygiene: the client log written under the isolated data directory (`logs/client.log`, stderr copied as `WARN`, failures as `ERROR`) has no `ERROR` line. The self-check's own checks (modules load with none skipped, pane registry builds) already cover module-manifest failures.
7. Check 4, GUI start (optional, `-Gui`): starts the exe normally, waits until the main window handle exists (`MainWindowHandle`) or the timeout, then closes it. Needs an interactive desktop, so hosted runners and the PC run it, a service session does not.
8. On any failure the script runs `Bazaar.Client.Windows.exe --support-bundle <WorkDir>\bundle.zip` and prints the path. CI uploads the zip as a workflow artifact.
9. The script prints one checklist line per check (`PASS`, `FAIL` or `SKIP`), exits 0 only when no check failed, and never deletes `-WorkDir` on failure.

The check is read-only toward the build: it never modifies the publish directory. Installer-level checks (the Velopack setup exe, MSIX) stay in the packaging jobs; this check covers the unpackaged exe that every installer wraps.

**Support bundle** (`--support-bundle <path>` on any client head that composes the module, and later a "Save support bundle" command in the palette):

- One zip, schema `bazaar.supportbundle/1`, written to the path given. It is built on the device and never sent anywhere by Bazaar. The person decides whether and how to share it. This keeps doc 43's floor that raw logs never leave a device: the zip holds only redacted text.
- Contents: `client/info.txt` (client version string, OS description, runtime, architecture, the loaded modules with versions), `manifest.json` (schema, included files, cut or refused notes), `selfcheck.json` (the latest self-check report when one exists), `logs/client.log` (the client log, newest last), (`crash/last.json`, the crash sentinel record, is added when doc 43's capture module lands).
- Every text file goes through the doc 43 redactor (`Bazaar.Diagnostics`, rules v1, with the machine name and user name as exact values) before it is written. A file that fails redaction is replaced by a one-line marker, never included raw. A test asserts that a planted secret, path, host name and user name do not appear in the zip.
- Never included: screenshots, settings values, environment variables, tokens, any Vault, GC or DM content, file listings outside the install directory.
- Caps: 2 MiB per file (a larger file keeps its newest lines), 5 MiB of redacted text in total before compression (later files are left out). `manifest.json` lists what was cut or refused.
- Deterministic: the same inputs give the same zip bytes (sorted entries, fixed timestamps), so tests compare bytes.
- Sources are pluggable through `ISupportBundleSource` in `Bazaar.SupportBundle.Abstractions`, so other modules can add their own redacted section. A source cannot read another source's output.

**Palette command.** `Bazaar.SupportBundle` also ships a client module, `bazaar.supportbundle`, that contributes the command `supportbundle.save` ("Save support bundle", default mnemonic `bundle`). The Windows head runs it off the UI thread: it writes `support/bazaar-support-<UTC time>.zip` under the client data directory and logs the path. Nothing is uploaded. Other heads add the same listener when they compose the mnemonic shell.

**Out of scope here.** Uploading a bundle, the server-side crash pipeline (doc 43), and the server's audit and recovery export (a different artifact, see doc 33). The Linux head has the same two flags (its self-check is the data-directory check until it composes a module list). Android uses the same module later.

**Testing.** Unit tests for the builder (redaction, caps, determinism, failing source), an end-to-end test that runs the self-check runner with a failing check and reads the zip, and PowerShell script tests run on a Windows runner in CI against the `publish-smoke` output.

## 5. Install, upgrade and rollback rules

- Installers never replace files while the service runs. The MSI stops the service, swaps binaries, runs migrations, then starts the service.
- A failed migration leaves the old binary in place (doc 30).
- `CREATE INDEX CONCURRENTLY` runs as its own step.
- Uninstall keeps data under `%ProgramData%` unless the user picks removal.
- Client installation to a device (QR code or link from the company server) is not yet designed. Sign-in (doc 32) issues the device credential; it does not install the app.

## 6. Open questions

1. Version form: `0.MM.PP` (VERSIONING.md) or the owner's "valid 0.0.N". Owner to choose.
2. macOS: whether the docs allow it for v1, and whether a company server on macOS is a v1 target (owner).
3. Velopack versus MSIX for the client (doc 28 decided Velopack; this doc keeps MSIX as an extra channel).
4. Winget manifest publication rules are unverified (distribution research note).
5. Signing key custody (S-B3): decided 2026-11-12, keys live on the company server, protected like other server secrets. Counsel still checks key custody (doc 28, round 4).
6. Android SDK (S-B1): decided 2026-11-12, downloaded on first run, so the server installer stays small. The first Android build needs network. Spike S-B1 still measures download size and time. Offline first-run builds (S-B2) now depend on a later cache decision.

## 7. Parked: needs the owner's accounts or secrets

Listed once. Everything else is built.

- Authenticode code-signing certificate (Windows client, server MSI, MSIX). SignPath application needed (doc 28, round 4).
- Apple Developer ID and notarisation (macOS pkg and dmg).
- Google Play developer account (AAB upload).
- Flathub submission (needs a maintainer and a reviewed app ID).
- Winget community repo submission (needs a GitHub token for `winget-pkgs`).
- Chocolatey.org API key.
- Snap Store account.
- Homebrew tap or core submission token.
- Scoop bucket repo (needs a repo to host it).
- Container registry push credentials (for example GHCR under the org).
- Release-signing key for Velopack feeds.

## Build flow (2026-11-13)

Status: DECIDED for the owner decisions below. PLANNED for building. Section 4a describes the mechanism already; this section fixes the user-facing rules the owner set on 2026-11-13.

1. **The server builds the packages.** The company server builds or regenerates `.msix`, `.apk` and `.exe` packages, and the other outputs in section 2. A client never builds itself and no user builds anything.
2. **Signing keys stay on the server.** The company server holds the signing keys (decision 2026-11-12, section 6 item 5). Keys never leave the server and are never sent to a client, a developer machine or the repo.
3. **Clients update in place.** An installed client updates from its own company server (section 4a). The update keeps the user's settings and data, and it follows the update policy of doc 49.
4. **No pairing.** A fresh client connects to its company server through the address and key pin baked into the company build (section 4a, S-B6). There is no pairing step for any Bazaar client (owner, 2026-11-16; doc 45 section 2.1).
5. **Per-company builds, one company per install.** Each build is for one company. One install serves one company. Only the owner overrides company locks. The company build carries the company's module list, layout, theme and channel.
6. **Install and build-from-source are separate documents.** The install document is for operators and users. The build-from-source document is for developers. Neither replaces the other, and this doc does not describe the install steps.
7. **Zero external installs for users.** A user installs nothing from outside Bazaar. Runtime dependencies (PostgreSQL, pgvector, language runtimes) are bundled and supervised by the server as modules (doc 42, section 6). The user never runs a package manager, a store or an external installer for Bazaar or its dependencies. Store publication (Play, Flathub, winget and the others in section 7) is a later channel, not a requirement for installing.
8. **Release channels.** The release channels (stable, beta, nightly, LTS, and the staged rings) are defined in doc 49. Section 3 above keeps the channel labels from `VERSIONING.md`. Doc 49 is the source for how a channel reaches a company build.

Link: the install rules for users are in doc 42 (zero external installs, bundled and supervised dependencies) and doc 45 (server setup and client first run).

## 4b. Update feed contract (provisional, closes S-B5 for the first release)

Status: PROPOSED by the Client.Windows thread, 2026-11-17, pending owner review. It fills the open spike S-B5 with the most conservative option the decided docs support. It is provisional until the owner confirms it. Revised before the first release (coordinator, 2026-11-20): the feed now returns the shared `ReleaseManifest` instead of a standalone `UpdateManifest`; route, trust and rollback below are unchanged.

- **Route.** The company server serves `GET /updates/latest` on its own address, over the pinned connection of section 4a. No other host is ever contacted for an update. A client that receives no manifest stays on its current build.
- **Manifest.** The feed returns a `ReleaseManifest` (`Bazaar.Contracts.Releases`, doc 30 section 4 "Data and interfaces"), the one release contract shared by every client. It is JSON, UTF-8, camelCase, and a company server serves one manifest per client OS for the client's channel. The Windows entries use `os` `windows`, `architecture` `windows-x64` or `windows-arm64`, `format` `msix` or `velopack`. Each artifact keeps everything this section decided: `url` (an HTTPS URL on the same company server, or relative to the manifest's address), `sha256` (64 lowercase hex characters, the SHA-256 of the package bytes) and `signature` (base64 of an RSASSA-PKCS1-v1_5 signature over SHA-256 of the package bytes, made with the company signing key). The signature is carried inline and is required for Windows artifacts. `sha256Url` and `signatureUrl` (the Linux `.sha256` and detached OpenPGP `.asc` files) are optional for Windows and are not part of its trust path; the package itself is validated against the pinned certificate. The manifest's `signingKeyFingerprint` for Windows is the pinned company certificate's thumbprint (lowercase hex). `channel`, `minProtocol`, `maxProtocol`, `schemaVersion` and `sizeBytes` are new; the server fills them and the client may ignore the ones it does not need. Plain HTTP on loopback (development only) is written as a relative `url` under the loopback base address; absolute URLs must be HTTPS.
- **Mapping from `UpdateManifest` (for the Windows migration).** `Version` becomes `appVersion`. `PackageUrl` becomes the chosen artifact's `url`; an absolute value must be HTTPS, a loopback HTTP value becomes relative. `Sha256Hex` becomes `sha256`, unchanged. `Signature` (`byte[]`) becomes `signature`, its base64 text. Everything else is new context: `channel`, `minProtocol`, `maxProtocol`, `schemaVersion` and `signingKeyFingerprint` are manifest-level, and `os`, `architecture`, `format` and `sizeBytes` are per artifact. `GetLatestAsync` picks the artifact whose os, architecture and format match the installed client; none means no update. The existing 512 MiB `MaxPackageBytes` limit stays the client's own bound and `sizeBytes` is checked in addition.
- **Trust.** The client checks the hash first, then the signature, against the company certificate pinned into its build (section 4a). A downgrade or a same-version offer is refused; the client does not install it. Each failed check leaves the installed build in place.
- **Rollback.** Unresolved here, as S-B5 asks. This contract does not change the installed build until both checks pass, so a failed check never leaves a half-applied update.
- **Changes.** Any change to the route, the field names or the algorithm is a new docs section, not an edit to this one, so both sides can move together.

## 4c. Update-trust values in the generated company identity

Status: implements the owner's decision #622 (a client is bound to its server by a generated identity constant and a key pin; no pairing), docs PR #937 and doc 30 sections 4, 5 and 7. The Linux client updater (PR #942) and the release manifest contract (PR #941) are not merged on this base; this section fixes only what the generated identity carries for them.

The generated `CompanyBuildIdentity` (section 4a, `Bazaar.CompanyIdentity`) carries four more values, so a client updater needs nothing from outside its own build to decide whom to trust:

- `UpdateSigningKeyFingerprint`: lowercase hex, 40 or 64 characters. The rule is the one `ReleaseManifest.SigningKeyFingerprint` uses in `src/Bazaar.Contracts/Releases/ReleaseValidation.cs` (PR #941); it is copied here, not referenced, so the two stay independent until that PR lands.
- `UpdateSigningPublicKey`: the ASCII-armoured OpenPGP public key text, embedded as a string constant. The generator also writes it to `UpdateSigningPublicKey.asc` next to the generated source. It must be non-empty and begin with `-----BEGIN PGP PUBLIC KEY BLOCK-----`. The updater compares the key's fingerprint with `UpdateSigningKeyFingerprint` before trusting it; that check lives in the updater, not the generator.
- `IsOwnerInstall`: `bool`, default `false`. Only the owner's own build sets it. The updater consumes it to allow the Latest-Commit channel and nothing else.
- `ReleaseManifestUrl`: an `https` URL on the company server's own origin (scheme, host and port equal to the baked `Address`), with no user information. Resolving a relative manifest address is the updater's rule; the generator accepts only the absolute, same-origin form.

Rules:

1. **Opt-in, fail closed.** The existing two-argument `CompanyServerIdentity.Create(address, pin)` is unchanged and builds an identity with no update support. A release build that asks for update support passes an `UpdateTrust` (`CompanyServerIdentity.Create(address, pin, update)`). A malformed fingerprint, an empty or unarmoured key, or a non-https, user-info or cross-origin manifest URL throws; the build stops, the way a bad pin does.
2. **Same members always.** The generated type and the unset placeholder expose the same four members, so the updater compiles against either. Without update trust they are `null` and `false`, and the updater treats null as "no update support" and stays on the installed build.
3. **Pure text.** Generation still compiles and runs nothing. The generated file starts with `#nullable enable`, because a file marked auto-generated otherwise has no nullable context.

## 4e. Publishing a module rebuild's clients to the feed (PROPOSED, 2026-11-30)

Status: DECIDED (owner accepted section 4e as written on a decision card in the project thread, 2026-12-09; proposed by the coordinator's brief, 2026-11-30). Built: `Bazaar.UpdateFeed` (publisher, layout, routes), the Identity-backed feed signer, `PublishingClientRebuild` and `EcdsaEnvelopeSignatureVerifier`. The one part still PROPOSED is the "Update key in the company identity" PEM form under "Not decided here". It supplies what section 4b leaves open for the module-rebuild path (BAZAAR-COMPONENTS section 3, "Owner-managed install set and uninstall"). It changes nothing in 4b's route or manifest fields; it adds a packaging choice and moves the signature algorithm, so a client verifier change is part of the adoption (listed under "Not decided here").

- **Packaging v1.** One archive per client OS and architecture: a `tar.gz` of the publish folder for Linux and a `zip` of it for Windows. Native installers (MSIX, Velopack, Flatpak, APK) stay their own spikes and replace the archive per OS when each lands. Android has no archive feed in v1: its APK is left in the company output folder.
- **Source.** The folder the client rebuild step wrote for a complete set (`ModuleRebuild:Clients`, section 4a). An incomplete set (the `INCOMPLETE` marker) is never published.
- **Signing.** The manifest's artifacts are signed with the company update key held by the Identity signing service (doc 14), purpose `client-update`, ECDSA P-256 with SHA-256, the algorithm name carried in the envelope as in docs 76 and 77. The key is created by the service on first use. Rotation needs the owner's approval through the service's approval gate. The signing key is never in the build and never in the client; the client holds only the public key, pinned into the company identity (section 4c).
- **Manifest.** `ReleaseManifest` (doc 30) with `signingKeyFingerprint` the lowercase hex SHA-256 of the public key's SubjectPublicKeyInfo and, per artifact, `url` relative to the manifest address, `sha256`, `sizeBytes` and `signature` (base64 of the Identity envelope over the SHA-256 digest of the archive; Windows carries it inline, Linux carries no inline signature and points `sha256Url` and `signatureUrl` at `<archive>.sha256` and `<archive>.sig` in the feed, the `.sig` holding the same base64 envelope instead of an OpenPGP `.asc`). The channel is the server's configured channel.
- **Serving.** The company server serves `GET /updates/latest?os=<os>` (the manifest lists every architecture of that OS) and the archives under `/updates/files/<name>`, read-only, from a feed folder under the host data root. The route stays on the pinned connection of 4a. With no published manifest it answers 404 and clients stay on their build. Files are written first and the manifest last, by an atomic rename, so a client never sees a manifest whose files are missing.
- **Order in a rebuild.** Server swap first, then client build, then publish. A failed swap skips both (BAZAAR-COMPONENTS section 3). A failed client build or publish leaves the previous feed in place and fails the job with the reason.
- **Not decided here.** The client verifier for this feed is `EcdsaEnvelopeSignatureVerifier` (`Bazaar.Updates`): ECDSA P-256 over the archive's SHA-256 digest, inside the Identity envelope, against one pinned SubjectPublicKeyInfo (the 4b RSA verifier stays for certificate-pinned packages). **Update key in the company identity (PROPOSED, owner approval pending).** `UpdateSigningPublicKey` also accepts a PEM `-----BEGIN PUBLIC KEY-----` block holding the ECDSA P-256 SubjectPublicKeyInfo (public data only). For that form `UpdateSigningKeyFingerprint` is the 64-character lowercase hex SHA-256 of the SPKI bytes, and `UpdateTrust.Create` checks that the key parses as ECDSA P-256 and that the fingerprint matches, failing closed on a mismatch. The PGP-armoured form stays valid for the Linux OpenPGP path. A client whose identity carries the PEM form verifies the feed with `EcdsaEnvelopeSignatureVerifier` pinned to that key; the Windows updater wiring follows this amendment. Until a client's identity carries the key, it is not configured to trust this feed. Native installers per OS. The update channel names. Retention of old feed files (v1 keeps the last manifest's files only).
