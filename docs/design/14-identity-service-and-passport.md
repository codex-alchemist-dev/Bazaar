# Identity Service and Soul Passport

Status: RECONCILED with DECISIONS-LOG (2026-10-25), cross-doc pass done · Owner questions: 4
Depends on: `03-server-host-and-providers.md` (bootstrap secrets, settings registry), `04-postgres-schema-and-migrations.md` (conventions, per-person GC keys), `15-security-taint-and-approvals.md` (taint, tiers, approvals, audit log), `16-agent-vms-and-environments.md` (VM pair, mount placement), `17-coding-agent-harness.md` (shell tool, worktrees), `33-backup-dr-and-export.md`; deep-dives `Bazaar.Soul.md`, `Bazaar.Server.md` · Used by: `05-model-gateway.md`, `06-agent-runtime.md`, `07-soul-system.md`, `17-coding-agent-harness.md`, `21-github-integration.md`, `22-email-subsystem.md`, `28-windows-client.md` (approval UI)

## Purpose
The Soul Passport is the credential registry inside a Soul. The Identity Service is the only host-side component that holds, uses or releases those credentials, and it owns the single server-side secret store (`ISecretStore`). Agents ask for access to a named service. Raw secrets stay on the host, except the session-cookie profile the owner has explicitly allowed in the mounted folder. Every use is decided by owner policy and audited.

## Decided inputs
- **Passport contents** (`Bazaar.Soul.md` §1, §2): GitHub identity, emails, OAuth grants, browser sessions, API keys, SSH keys, site accounts, cookies, MFA metadata. The store lives outside the agent VM disk.
- **Mounted folder** (C02, round 2): metadata plus a session-cookie profile, detached on hard taint. Canary credentials and a separate share and OS account per agent are required (15). The owner accepted the risk the research advised against.
- **Secret custody** (C05, round 2): the Identity Service holds provider and GitHub App keys from the start. Git pushes run host-side.
- **Claude lane** (C14, round 4): the owner's Anthropic API key and FreeLLMAPI tokens, by availability. Subscription (Pro/Max) logins stay off every route.
- **Browser** (C22, round 7): full Chromium, a first-class Passport consumer. No blanket "Passport-free browser VM".
- **Taint and tiers** (C06, round 2; C18, round 6; C21, round 7): external content taints hard, agent text softly. Tier 2 is gated on hard taint. Tier names follow 15 (Tier 0 autonomous, 1 notice, 2 owner approves, 3 human performs, plus Deny). Reader sessions read external content and hand over summaries; actor sessions never read it.
- **Owner merge** (C25, rounds 8 and 12): merges happen in the apps on signed owner approval. Both credential forms are supported (a dedicated owner GitHub App with merge rights, or the owner's linked GitHub credential), chosen in the setup wizard and changeable in settings.
- **Erasure** (C01, round 2): personal fields are per-person encrypted; erasure destroys the key and appends a tombstone. The GC keys are defined in 04. The Passport keys below are a separate hierarchy.
- **GitHub identity** = GitHub Apps in org `codex-alchemist-dev` (`Bazaar.Server.md` §1). Fork-and-PR is built as decided (C13, round 3). Migrations use the explicit `migrate` command (C44).

## Design

**Components**
- **Passport store** [PROPOSED]: ciphertext rows in host Postgres, in a schema that agent-facing database roles cannot reach.
- **Identity Service** [PROPOSED]: a low-privilege host process. It is the only holder of decryption keys (through the KEK provider). It exposes `RequestAccess`, brokered calls, a credential-lease broker and a token minter.
- **`ISecretStore`** (C05): the one server-side store for every secret that is not a bootstrap value. It holds provider API keys (Anthropic, FreeLLMAPI, other gateway upstreams), GitHub App private keys, OAuth refresh tokens and owner-class credentials. Only the KEK reference and the database credential are bootstrap values, resolved by 03. Consumers are host-side: the gateway (05) and the git provider (`IGitProvider`, C12). No VM, agent tool or browser reads the store. [PROPOSED] Each read names a purpose that policy must allow.
- **`secret://bazaar/` resolution** [PROPOSED]: `SecretStoreResolver` (in `Bazaar.Secrets`) implements `ISecretResolver` over `ISecretStore`, so setup, gateway and backup references resolve one way. `secret://bazaar/<a>/<b>/...` maps to the installation scope, and the secret name is the segments joined with `.` and lowercased (`secret://bazaar/providers/anthropic/key` reads `providers.anthropic.key`). A path whose name fails `SecretName` is refused. The read is made by host component `secret-reference-resolver` with purpose `secret-reference.resolve`, so policy must hold `SecretGrant("secret-reference-resolver", "installation", null, "secret-reference.resolve")` (narrow it with a name per secret where the operator wants). A missing secret, a denial, an empty value or a store fault all throw `SecretResolutionException` with a fixed reason; no value or inner message is surfaced. Host wiring waits for a durable record repository, audit sink and agent registry.
- **Provider keys** [PROPOSED, owner sign-off pending]: every provider key sits in `ISecretStore` as `providers.<provider id>.key` in the installation scope and is read through `secret://bazaar/providers/<provider id>/key`: `anthropic`, `freellmapi`, `claude-code` (API key mode only), and each gateway upstream as `secret://bazaar/providers/<id>/<name>`. The resolver chain is bootstrap (`env:`, `file:`), the platform resolvers, then `secret://bazaar/` over the store (`DeferredSecretStoreResolver`, which looks the store up on first use and fails closed, naming `Bazaar:Secrets:Kek`, when none is configured). The option defaults are the canonical references. A provider adapter never reads a key from the environment or a file itself; an architecture test fails on any adapter that reads the process environment outside a short, reasoned allow-list. `env:` and `file:` stay for the KEK reference and the database credential only. Default grant [PROPOSED]: `ProviderKeySecretPolicy` wraps the operator's policy and allows exactly two things, both in the installation scope on names that start with `providers.`: the resolver's read (`secret-reference-resolver`, `secret-reference.resolve`) and the one-time import's write (`provider-key-import`, `secrets.manage`); every other request goes to the operator's policy unchanged. **Migration** [PROPOSED]: a provider key option that still holds a legacy `env:` or `file:` reference is imported once. `ProviderKeyMigrator` (`IProviderKeyReferences`) reads the legacy value through the bootstrap resolver the first time the key is needed, writes it as `providers.<id>.key` when the store holds none, and from then on the provider reads the store only; a changed variable never overwrites the stored key. A legacy reference with no store configured fails closed. A variable that is unset imports nothing, and the key can be added later through the setup wizard or the admin tool.
- **Leased credential values** [PROPOSED]: the value behind a lease is read from `ISecretStore` in the agent's own scope under the name `credential.<credential id as 32 lowercase hex digits>`, by host component `lease-matcher` for purpose `lease.match` (`SecretStoreLeasedCredentialValueSource` in `Bazaar.Server.Security`). It feeds the leased-credential matcher of doc 15 through `ILeaseObserver`, and nothing else. Default grant [PROPOSED]: `LeaseMatcherSecretPolicy` wraps the operator's policy and allows exactly this read (component `lease-matcher`, purpose `lease.match`, any agent scope, a name of the form `credential.` plus 32 lowercase hex digits) and nothing else; every other request goes to the operator's policy unchanged, so the grant cannot be used to read any other secret. A credential with no such secret (a cookie or OAuth row that lives only in the `credential` table) is not matched; the miss is logged by lease id only. A policy denial throws, and Identity logs it without failing the access decision.
- **Owner-class credentials:** the owner merge credential, in either form from C25. No agent lease can name an owner-class credential. The server performs merges only on signed owner approval (21, 28).
- **Asymmetric signing keys** [PROPOSED, owner pending; DECISIONS-LOG round 45]: a second key kind beside the HMAC access-token key, in `Module.Identity` (`Cdax.Identity.Signing`). It gives other modules a detached signature and a public key without ever giving them a private key.
  - **Purposes.** A key is named by a purpose string, one live key per purpose. First users: `export` (doc 44 section 6.3 and doc 76 snapshot tokens, ECDSA P-256 with SHA-256, fixed-size signature), `status` (doc 77 section 7, `status.json.sig`), `update` (doc 46 and doc 49 release and module-rebuild signatures). `wag` (doc 97, PROPOSED: the optional Workload Authorization Grant assertion key, ES256, one live key; created only when `Bazaar:Wag:Enabled` is on, and its rotation needs the same owner approval as every purpose). The update key's custody (Identity plus owner approval, or an offline key) is the open owner card; this section builds the port, not that decision.
  - **Algorithms.** `EcdsaP256Sha256` (built from the .NET base library; public key as SubjectPublicKeyInfo, signature as IEEE P1363 `r || s`) and `Ed25519` (raw 32-byte public key). The .NET base library has no Ed25519, so `Ed25519` is a contract value that an engine from the host or a package must supply; until one is registered the service refuses it with `UnsupportedAlgorithm` and never falls back to another algorithm. Doc 77 section 7 names Ed25519; whether `status.json.sig` may carry `alg` ECDSA P-256 instead is a question for the owner.
  - **Port.** `ISigningKeyService`: `CreateAsync`, `RotateAsync`, `SignAsync`, `VerifyAsync`, `GetPublicKeyAsync`, `ListAsync`. There is no method that returns a private key, and no setting adds one. A signature names the key version and algorithm; `ListAsync` returns every version's public key so old signatures and exports keep verifying.
  - **Sealed at rest.** The private key is generated inside the service, wrapped by `IKeySealer` (reference: AES-256-GCM under the one KEK, doc 14 "One KEK for the secret store") with the purpose, version and algorithm as associated data, so a record cannot be moved to another purpose. `ISigningKeyStore` holds only the sealed bytes and the public half. A host adapts `IKeySealer` to its `IKekProvider` and `ISigningKeyStore` to Postgres, the same split as the passkey stores.
  - **Rotation.** `RotateAsync` makes a new version live and retires the old one: the old sealed private key is destroyed (crypto-shred), its public key stays. Rotation needs an approval from `ISigningApprovalGate` and fails closed when none is registered or it declines. `identity.signing.rotate_requires_approval` is on by default and may be tightened only; the floor is on.
  - **Public export.** The public key is not secret. `identity.signing.export_requires_approval` (default off) lets an operator require approval before `GetPublicKeyAsync` and `ListAsync` answer.
  - **Audit.** Every create, rotate, sign, export and refusal goes to `ISigningAuditSink` with the purpose, version, algorithm, public-key fingerprint (SHA-256 of the public key) and outcome, and never any key or message bytes. The sink is written before the result is returned; a sink failure on create or rotate undoes the change. A host sink writes 15's `audit_log`. Signing is audited by the digest of the message, not the message.
  - **Consumers [PROPOSED, 2026-11-30]:** `Bazaar.Server.Identity.Signing` adapts the port to doc 77's `ISnapshotSigner` (purpose `status`, key id `status-<version>`, `alg` `ecdsa-p256-sha256`) and doc 76's `ISnapshotSigner` (purpose `export`, signature envelope in doc 76 section 6.3), and gives the key service an `IKeySealer` over the host `IKekProvider` (the sealed value is the KEK id, length-prefixed, then the wrapped bytes, so a rotated KEK still opens old keys). A signer whose key service, store or KEK is missing refuses; it never signs with another key. **Durable store and wiring [PROPOSED]:** migration `identity/0004` adds `identity_asymmetric_key(purpose, version, algorithm, public_key, fingerprint, sealed_private_key, created_at, retired_at)`, primary key `(purpose, version)` so two hosts creating the same version lose cleanly; `sealed_private_key` is emptied when a rotation retires the version. `PostgresAsymmetricKeyStore` (in `Bazaar.Server.Identity.Postgres`) is the store. When the host has the KEK, that store and the audit log, `Bazaar.Server.Identity.Signing` builds the key service itself and writes each record to 15's `audit_log` as `identity.signing.<operation>` (purpose, version, algorithm, fingerprint, message digest, outcome). With no approval available, rotation is refused. **Approval gate [PROPOSED]:** `OwnerSigningApprovalGate` files one owner Tier 2 approval per operation, purpose and live key version through `IOwnerApprovalEnqueuer` (doc 15 enqueue entry point; tool `identity.signing.rotate`, action key `identity.signing.rotate.<purpose>.v<version>`). The first ask answers not yet; after the owner's device-signed approval a retry succeeds once and spends the approval, and the next version needs its own. Denied, expired, unsigned, rate-limited and faulted answers are all refusals. The `ModuleRebuild:Signer` adapter waits on a Kodo ECDSA trust-root verifier (doc 46 names RSA only today) and on the update key custody card.
  - **Not here.** The device-held `owner-approval` key (doc 32 section 5a) stays on the device; this service never holds it. Hash chains stay in Tabula (doc 48 section 5.5a).
- **Owner approval signing key:** the device-held key that signs a merge approval is not defined here. Doc 32 owns that key class (28 flagged the gap). Until 32 defines it, this doc makes no claim about it.
- **Approvals and audit** are owned by 15 (`approval`, `audit_log`). This doc calls them and defines no tables for either.
- **Settings:** this doc's configurable values are in the Settings table below and are registered in 03.

**Access flow** (`RequestAccess`) [PROPOSED]
1. **Account check:** is there a Passport entry for this agent and service? If not, return `HumanRequired` for creation. Agent-created accounts, if the owner allows them, are Tier 2 by default, and unverified platforms are Denied (15, 36; C21).
2. **Session check:** read the session's taint from 15.
3. **Policy:** 15's tier table maps (agent, service, action) to a tier.
4. **Approval:** Tier 0 proceeds. Tier 1 notifies the owner after the fact. Tier 2 waits for a per-action owner approval, with no blanket "always allow". Tier 3 is human-performed and the agent cannot start it. A hard-tainted session cannot obtain a Tier 2 lease. It must use the fresh-session path with an approved summary (15).
5. **Issue:** write the audit event first. If that write fails, nothing is issued. Then return a credential lease or a brokered result.

**Release modes** (in order of preference)
1. **Brokered call** [PROPOSED]: the Identity Service makes the upstream call and returns only the result. This is the default for provider keys and GitHub API calls.
2. **Injection** [PROPOSED]: a short-lived cookie or token is written into one browser session, for one service, for one lease.
3. **Mounted session-cookie profile** (owner decision, C02): the only mounted secret class. See Mounted folder.

**Injection beyond cookies (PROPOSED, 2026-12-09; owner name pending)** [brief 2 of `docs/research/reports/vendor-releases-2026-12-10.md`, Part 0]. Release mode 1 (brokered call) remains the default. Release mode 2 (injection) is widened from cookies to the other credential shapes below, all decided on the host.
- **Shapes.** Bearer or API-key header, Basic auth, and a cookie for one browser session (the existing case). Each lease names one shape, one header or cookie name, and a host set. Query-string credentials are not supported.
- **Where injection happens.** In the proxy (doc 16 WP9), for plain HTTP only, because the proxy does not intercept TLS. The proxy strips any caller-supplied value for the injected name, then sets the leased value only when the destination matches the lease's host set and the SNI (or Host) equals one of that set. A value is never returned to the guest.
- **HTTPS.** Header injection on TLS needs TLS interception, which doc 16 rules out by default. So for HTTPS the default is brokered call (mode 1). A TLS-interception mode is an owner decision, not built here: if the owner allows it, it is an operator setting (off by default), with a per-install CA that is never trusted by the guest for owner-class credentials, and it is audited.
- **Taint.** A hard-tainted session cannot receive a new injection lease (same rule as the access flow above). An existing lease is revoked when taint rises (doc 15 detaches it).
- **Owner-class credentials** (the merge credential) are never injected into a VM by any shape.
- **Placeholder rule.** The guest may hold a placeholder string where a secret would go; the proxy replaces it only on a matching destination. A placeholder sent elsewhere is sent as typed and carries no value.
- **Build notes (PROPOSED, 2026-12-09; owner name pending).** The broker lease kind is `InjectedHeader` (scope prefix `header-ref:`). The request names `shape` (`bearer`, `api_key`, `basic`, `cookie`), `name` (api_key and cookie only) and `hosts` (1 to 8 exact lower-case host names; no wildcard, address literal or port) in its permissions map. Bearer, api_key and basic need a provider-key, app-key or OAuth grant; cookie needs a cookie grant. The broker's cross-kind rules (kill switch, hard taint, owner-class refusal, ttl ceiling, audit first) apply unchanged. The proxy side is `IProxyCredentialSource` plus `CredentialInjectionFilter`: it matches the request host exactly against the host set, strips the caller's value for the name, refuses the request if the source fails, and writes an `egress.inject` audit row with lease id and shape only. The adapter is the module `Bazaar.Server.VmEgress.CredentialInjection` (`LeaseInjectionCredentialSource`): it lists the agent's active `header-ref:` leases, has the broker re-check each one (kill switch, revocation), returns nothing under hard taint, and reads the value from the secret store as host component `vm-egress-injection`, purpose `egress.inject`, agent scope, name `credential.<credential id N>`; a narrow secret grant allows exactly that read. A live lease whose secret, broker or taint reader cannot be reached refuses the request; with no injection lease the request passes untouched.
- **Tests.** A value is never returned to the guest; a value sent to a different host set is not injected; a caller-supplied header of the same name is stripped; a hard-tainted session gets no lease; an owner-class lease cannot be created.

**Mounted folder** (C02)
- Contents: (a) metadata (service names, handles, expiry); (b) the session-cookie profile for allowlisted account profiles, materialised for active sessions.
- Never mounted: API keys, App keys, OAuth refresh tokens, TOTP seeds, recovery codes, passkeys, DEKs, the Passport store, audit data.
- **Canary credentials** [PROPOSED]: decoy entries seeded in each folder, for the services listed in `identity.canary_services`. Any use is a 15 detection event that applies hard taint. This response is a fixed floor, not a setting: a canary hit applies hard taint, detaches the mount and holds the agent's sessions for review.
- Detached automatically on hard taint (15's gate). Each agent has its own share and OS account (15).
- **Worktree separation** (17): coding worktrees never sit in the cookie-bearing mount folder. The mount is not reachable from the shell tool (`CapabilityClass` Exec, 17), so a command run in a worktree cannot read cookies.
- [PROPOSED] The cookie profile is encrypted at rest on the host and decrypted into the mount only while a session is active.

**Browser** (C22)
- Full Chromium inside the agent's existing VMs. No separate browser VM by default. Placement is decided in 16.
- **Anonymous profile:** no credentials, used to read arbitrary pages. This is the reader side of C18.
- **Account profiles:** allowlisted sites only. Cookies come from the mount or are injected by the broker. Both are detached on hard taint.
- [PROPOSED] The allowlist is set by owner policy. Profile isolation is proven by a spike (35).

**Envelope encryption** [PROPOSED]
- One data key (DEK) per Soul, with an installation-scope DEK for provider and App keys. Each secret is AEAD-encrypted with a unique nonce.
- DEKs are wrapped by a host key-encryption key (KEK) behind a provider interface. This doc owns the `soul_dek` table. The GC per-person key table is in 04.
- Rotation re-wraps DEKs; it does not re-encrypt every row. Soul deletion destroys that Soul's DEK (crypto-shred).
- **One KEK for the secret store** [PROPOSED, DECISIONS-LOG round 44; applies the DECIDED round 41]: `ISecretStore` wraps its scope keys under the same `IKekProvider` that `identity.kek_provider` selects (`Bazaar:Identity:KekProvider`). It has no custody setting of its own; `Bazaar:Secrets:Kek` and `Bazaar:Secrets:KekId` are removed and a stale value fails the start. Each OS provider registers itself behind its own platform guard, and the host composition does no OS check. With no provider registered the store fails closed. `Bazaar:Secrets:Enabled` (default true) is the only switch.
- **Versioned KEK ids, rotation within one kind** [PROPOSED, owner sign-off pending; no new owner choice, it lifts the limit that a KEK id is fixed per provider kind]: a KEK id is `<kind>-kek-v<format>` for generation 1, which is every id written today, and `<kind>-kek-v<format>.g<N>` (N 2 or more, no leading zero) for a later generation. An id with no `.g` suffix is read as generation 1, so every existing wrap header and every stored `kek_id` stays valid and is never rewritten by this change. A provider holds a keyset: one active generation (the one `KekId` names and `WrapAsync` uses) and zero or more retained generations that `UnwrapAsync` still opens by id. The keyset is stored where the provider keeps its key (file: a sibling keyset file sealed the same way as the key file; Windows: one DPAPI-protected blob per generation; TPM: one sealed blob per generation) and the active pointer changes in one atomic step. Rotation within a kind: create generation N+1 as a candidate that is openable but not active, re-wrap with the existing rewriter, test call (open one record per scope under N+1), activate by moving the pointer, then keep generation N for a retention period (`Bazaar:Identity:Kek:RetiredGenerationRetentionDays`, default 30). A generation is deleted only after `IKekRewrapStore` shows no wrap names it and the retention period has passed, and the deletion is audited; an operator may not shorten it below the floor of 1 day. A build that predates this change refuses a wrap whose id has a `.g` suffix with `KekUnwrapException` (fail closed), so downgrading after a within-kind rotation needs the old generation re-wrapped first; the rotation audit entry says so. OpenBao keeps its own transit key versions and stays out of scope here.
- **Retired generation cleanup and the re-wrap pass** [PROPOSED, owner sign-off pending; no new owner choice]: a scheduled Jobs job (`kek.generation_cleanup`, default every 24 hours, setting `Bazaar:Identity:Kek:CleanupIntervalHours`, off when the host KEK kind has no generations) calls the audited retirement for every retained generation of the active provider; it never deletes a generation inside its retention period or while any wrap names it. For the stores that keep wraps outside `secret_scope_key`, a re-wrap pass (`kek.generation_rewrap`, same schedule, runs before the cleanup) moves their wraps off a retained generation through each store's `IKekRewrapStore` (the Guid-keyed stores such as `soul_dek` and the column DEK stores are included), is resumable, audited, and does nothing when no retained generation exists. A store that cannot be re-wrapped (missing, unavailable) blocks deletion of that generation and is named in the job's result, so a generation is never deleted on a guess. **Stores with a re-wrap path (2026-12-09):** `person_key`, `soul_dek` (which also holds the legacy signing-key and GitHub App key wraps), `column_dek` (migration `column_seal/0002` grants the runtime role `UPDATE (wrapped_dek, kek_id)`), the access-token signing key wraps kept in the secret store (`signing-key.<dek id>` plus `identity_signing_key.kek_id`, index row first, then the secret, so a crash fails closed and the next pass finishes it), and the sealed asymmetric signing keys (`identity_asymmetric_key.sealed_private_key`, a keyed store; the KEK id sits in front of the wrapped bytes, see `KekSealedValue`). Each registers where its owning module registers its Postgres store, so the job finds it.
- **Generation 1 anchor** [PROPOSED OPTIONS, owner decision pending; the shipped behaviour is option A]: generation 1's key is the key file that already exists (file), the existing DPAPI blob (Windows) or the existing sealed blob (TPM), and the keyset only adds later generations beside it. Because the anchor is also what the sealed-file marker and the downgrade guard check, deleting or replacing it is a separate choice. A: keep generation 1 forever, never delete it (shipped; safe and reversible; a leaked old key file still opens any generation-1 wrap that might exist, though none should after a full re-wrap). B: anchor handover: after a full re-wrap and the retention period, the anchor file is rewritten to hold a pointer to the keyset (marker version 2), the generation-1 key bytes are destroyed, and downgrade is refused by the marker; this removes the old key but changes the key file format and so needs the owner's approval and a backup of the file before it runs. C: operator-run destruction only (an audited admin command, with the same preconditions as B), never automatic. Recommended: A as the default, with C available for operators who need the old key gone.
- **One secret store** [PROPOSED]: `secret_scope_key` and `secret_record` (module `Bazaar.Secrets`, Postgres provider `Bazaar.Server.Secrets.Postgres`) are the only tables that hold secret values and data keys. Retirement is three steps: copy (rows are copied into the store and marked `copied_at`, legacy rows untouched), switch readers, then a later migration that refuses while a live row has no `copied_at`. What moves: GitHub App private keys become installation-scope secrets `github-app.<agent id>`; the access-token signing key's wraps become installation-scope secrets `signing-key.<dek id>`, with the table `identity_signing_key` (migration `identity/0003`) keeping only which keys exist, which is live and when each retired (the store cannot list or order); `soul_dek` is dropped. The `credential` table stays as the Passport registry (agent, service, kind, handle, tier, status, expiry, which `PostgresCredentialDirectory` reads), and loses its `ciphertext`, `nonce` and `dek_id` columns; credential values live in the agent's scope as `credential.<id>` (see "Leased credential values"). Default grant [PROPOSED]: component `identity`, installation scope, names `github-app.*`, `gitlab-token.*` and `signing-key.*`, nothing else (`IdentitySecretPolicy`).
- **Access-token signing key** [PROPOSED] (doc 32 section 5): an install-scope key with scope `access-token`, one live row in `soul_dek`. It signs HMAC-SHA256 access tokens. It is wrapped by the same KEK, rotated on `auth.signing_key_rotation_days`, and crypto-shredded once its retired window and the token lifetime have passed. Only the Identity Service holds it. Never exported, never logged, never in the Soul export.

| KEK option | Fit | Research finding |
|---|---|---|
| Windows DPAPI, machine scope | Default for the first host | Protects from other OS users and a copied disk, not from administrators. [verified, Microsoft Learn] |
| OpenBao transit | Possible if self-hosted | Windows server support not documented on the fetched page. [unverified] |
| Linux (TPM-bound or systemd credentials) | Needed for the Linux provider | PROPOSED option; see "Linux TPM-sealed KEK" below. The decided Linux default remains `file`. |

**Linux TPM-sealed KEK** [research PROPOSED; the five open questions are DECIDED (owner, 2026-11-19), see the end of this section]

Facts (sources are the official tpm2-software docs, the tpm2-tools man pages and the systemd man pages):
- tpm2-tools can seal a small secret under a TPM primary key: `tpm2_createprimary -C o`, then `tpm2_create -C <primary> -i <secret> -u obj.pub -r obj.priv` (the secret is a sealing object, input from a file or `-` for stdin), `tpm2_load`, and `tpm2_unseal -c <ctx>`; `tpm2_evictcontrol` can persist the object at a handle. The sealed object has a stated maximum size of 128 bytes, so the sealed value is a 32-byte KEK, never bulk data. [tpm2-tools `tpm2_create` man page; tpm2-software "Disk Encryption" article, 2020-04-13]
- Unsealing can be bound to PCR state: `tpm2_policypcr -l sha256:<pcrs> -L policy`, then seal with `-L policy` and unseal inside a policy session. A raw PCR policy breaks on legitimate firmware, bootloader or kernel changes. The same article describes authorized policies (`tpm2_policyauthorize` with an offline signing key) so intended updates do not need a reseal. [tpm2-software "Disk Encryption" article]
- Setting a policy on `tpm2_create` clears `userwithauth` unless a password is also set, so an empty password cannot bypass the policy. [`tpm2_create` man page]
- Authorization is not identity: the TPM cannot tell who presents the authorization, and anyone holding both the disk and the TPM can unseal if the policy is satisfied. Examples that write the secret to disk must be avoided. Losing the TPM or the policy signing key can make the sealed secret unrecoverable. [tpm2-software "Disk Encryption" article]
- systemd already wraps this: `systemd-creds encrypt --with-key=` accepts `host` (`/var/lib/systemd/credential.secret`, root-only), `tpm2`, or `host+tpm2` (the default when a TPM2 is present). `--tpm2-pcrs=` binds to PCR indexes (empty by default, meaning no PCR binding); `--tpm2-public-key=` binds to a signed PCR policy (default PCR 11, signatures from `systemd-measure`). Encryption is AES256-GCM. Credentials are pinned to the TPM2 SRK from systemd v262. `--with-key=null` gives no confidentiality and must not be used for the KEK. [systemd-creds man page]

PCR policy options (the shipped default is DECIDED below: option 3):
1. No PCR binding: the KEK is tied to the one TPM chip only. Survives updates; weakest against a booted, compromised OS.
2. Raw PCR policy (for example secure-boot state): stronger, but breaks on legitimate updates, so a recovery path through the escrowed KEK copy is mandatory.
3. Signed PCR policy (`tpm2_policyauthorize` or `systemd-creds --tpm2-public-key`): survives updates; adds a policy signing key to custody.

Fallback: a host with no TPM, a container, or a failed unseal uses the decided `file` provider (a protected key file). Any TPM option is a separate provider choice, never a silent downgrade: a TPM-configured host that cannot unseal fails closed and reports to the operator. Key escrow (above) applies unchanged, because a TPM-sealed KEK is not recoverable on other hardware.

VM caveats:
- A Bazaar.Server running inside a VM sees only a virtual TPM. QEMU provides one through swtpm (`--tpmstate dir=<path>`, TIS or CRB front ends), and its state is a host directory that the hypervisor operator can read. Snapshots and migration need identical swtpm and QEMU command lines, and mismatched swtpm or libtpms versions can make the destination reject the state, so a restored or migrated VM may be unable to unseal. [QEMU TPM device docs]
- Agent VMs (doc 35) never hold the KEK; this applies only to the host that runs the Identity Service.

Decisions (owner, 2026-11-19; DECISIONS-LOG round 30):
- **DECIDED:** `identity.kek_provider` gains an explicit `tpm` value (enum: `dpapi`, `file`, `tpm`, `openbao`). It is auditable and fails closed; it is not folded into `file`.
- **DECIDED:** the shipped PCR policy is a signed one: PCR 7 plus a policy authorised by an offline-held signing key, so firmware and kernel updates do not brick unseal. The signing key is held in the owner's recovery bundle. If the owner declines to hold a key, the fallback is a raw PCR-7-only policy, with the escrowed KEK copy as the recovery path.
- **DECIDED:** use `systemd-creds` where systemd is present (maintained sealing UX, less custom code). A direct tpm2-tools path is used only on non-systemd hosts.
- **DECIDED:** a vTPM (swtpm, Hyper-V, QEMU) is accepted but classed as weaker custody, because the hypervisor host can read its state. Setup shows a warning and the audit log records the custody class. A vTPM never counts as hardware custody for the doc 48 floors.
- **DECIDED:** on a Linux host that is itself a VM, the default is `file`, unless a vTPM is present and the operator opts in to `tpm` with the weaker-custody warning above.

**KEK location and creation [PROPOSED, doc 63].** The KEK file moves from `<data root>/keys` to `<boot root>/keys`, because the data root becomes an encrypted volume whose key is wrapped by the KEK. The host opens the KEK at start and never creates it: a missing or empty key file is a refusal (`data_volume_not_initialised`), not a reason to mint a key. Only setup and the restore wizard create one.

  - **Development opt-out exception [PROPOSED, 2026-12-12; owner approval pending; cites doc 63 section 8].** The rule above has one exception: with no boot root, a host started with `DOTNET_ENVIRONMENT=Development` and `Bazaar:Host:DataVolume:DevOptOut=true` creates a KEK under the data root on first run. It is audited at every start and is not for real data. Production refuses that start (`data_volume_not_initialised`, exit 78). No other path lets the host create a KEK. The DECIDED text above is unchanged.

**Key escrow** [PROPOSED]: a sealed offline KEK copy, held by the owner by default (setting below). Losing every copy means every credential is re-issued. The restore drill decrypts from that copy.

**GitHub Apps** [PROPOSED]
- One App per agent. Its private key is stored in `ISecretStore`.
- Installation tokens are minted host-side by signing a JWT. Each token is narrowed to the repositories and permissions of one lease.
- Token lifetime: one hour per GitHub's documentation. **Unverified until test T4 (doc 21).** No revocation claim relies on it.
- Rate limits (verified): 5,000 requests per hour baseline; content-creating requests are limited to 80 per minute and 500 per hour.
- Git pushes use a minted token inside the host-side git provider. The token never enters a VM.
- **Commit author** [PROPOSED]: the Identity side implements `IAgentGitIdentity` (doc 17) from the agent's App. Author name is the agent's display name (read through a small name port the host binds). Author email is the App's bot noreply address `<bot user id>+<app slug>[bot]@users.noreply.github.com`, found by `GET /app` (App JWT) for the slug and `GET /users/<slug>[bot]` for the id, then cached per agent for the process lifetime. An agent with no registered App, a refused GitHub call or an unusable name throws, so the commit fails closed; nothing is defaulted. The operator-set `Coding:Harness:Git:AppNoreplyEmail` source stays as the single-App fallback. Messages carry the HTTP status only.
- Fork-and-PR is built as decided (C13). If GitHub refuses the fork call, the feature degrades to installed repositories only (21).

**GitLab access tokens** [PROPOSED, 2026-12-13, owner pending]: GitLab has no installation-token exchange, so the Identity Service holds the operator's access token per agent as the installation-scope secret `gitlab-token.<agent id>` (value: the token, and optionally a newline and its expiry in ISO 8601; read purpose `gitlab-token.read`, `SecretStoreGitLabKeyStore`). The owner-class merge token is the reserved name `gitlab-token.owner-merge`, served with no lease to calls made inside `OwnerCredentialScope` (same rule as `github-app.owner-merge`). `IGitLabTokenPort` (`Bazaar.Server.Identity.Abstractions`) serves a token only when the agent holds an active lease whose scope is `gitlab:repo:<full project path>` (nested groups included; the lease is the narrowing, because a GitLab token cannot be narrowed at call time), and an expired stored token is not served. The operator stores one with `Bazaar.Server.Host gitlab-token import --agent <id> --token-file <path> [--expires <ISO 8601>]`; the token comes from a file so it stays out of shell history. Doc 21, "GitLab credentials", has the forge side.

**Owner merge credential** (C25, round 12): both forms are supported. Either form is stored as owner-class in `ISecretStore`. The choice is `identity.merge_credential`. Built form [PROPOSED, 2026-12-12]: `owner_app` only. The App is the installation-scope secret `github-app.owner-merge` (reserved name, `OwnerCredentialScope.CredentialName`), which the minter serves without an agent lease to calls made inside `OwnerCredentialScope` (doc 21, "Owner merge credential, built form"). `linked_user` is not built.

**OAuth device flow** [PROPOSED]: the owner starts each flow. The user code appears in a GC or the dashboard for confirmation on the device. The Identity Service polls the token endpoint (RFC 8628). Refresh tokens are stored encrypted. Agents never receive them.

**TOTP** [PROPOSED]: seeds are encrypted in the Passport. Codes are generated on demand for allowed services. Recovery codes are never agent-readable. Passkeys stay with the owner or on a hardware key. Tiers come from the TOTP settings below.

**Kill switch** [PROPOSED]
- Per agent: revoke all credential leases and App tokens, stop the agent's VMs, mark presence offline, quarantine output.
- Global: stop all egress and all Tier 1+ tools.
- Both are tested on a schedule.

## Module layout

Identity is a feature module on `Bazaar.Core` (`docs/design/40-core-feature-modules-audit.md` section 4). Projects:

- `Bazaar.Server.Identity.Abstractions`: `IdentityContracts`, and the lease interfaces and `CredentialLease`. Other modules reference only this project. The KEK contract (`IKekProvider`, `KekUnwrapException`, namespace `Bazaar.Server.Identity.Keys`) stays in `Bazaar.Server` for now; the KEK thread decides its move.
- `Bazaar.Server.Identity`: the implementation (leases, browser profiles, GitHub App tokens, mount, TOTP). Namespaces stay `Bazaar.Server.Identity.*`.
- `Bazaar.Server.Identity.Postgres`: the durable lease store.

Sign-in contracts (handoff codes, passkey ports and credentials, access-token callers) and the in-memory reference stores are extracted to `Module.Identity` (`Cdax.Identity`, `external/Module.Identity`), as recorded in doc 85 section 13. Providers stay in `Bazaar.Server.SignIn*`.

Security types used here (`ToolTier`, taint) come from `Bazaar.Server.Security.Abstractions`. No Server feature code is added to `Bazaar.Server` or `Bazaar.Core`.

## Data and interfaces

```
-- Sketches only; not migrations. Migrations are applied by `migrate` (C44).
soul_dek(scope, dek_id, wrapped_dek bytea, kek_id, created_at, retired_at)
   -- scope = soul_id, 'install' for provider and App keys, or 'access-token' for the token signing key (doc 32 section 5)
credential(credential_id, soul_id null, service, kind, handle, ciphertext bytea,
           nonce bytea, dek_id, tier, status, created_at, rotated_at, expires_at)
   -- kind: provider_key | app_key | owner | oauth | cookie | ssh | totp | recovery
credential_lease(lease_id, agent_id, credential_id, scope, issued_at, expires_at, revoked_at)
browser_profile(profile_id, agent_id, profile_kind, ciphertext bytea, dek_id, updated_at)
```

`lease` is the runtime lease of 06 (C04); this doc uses `credential_lease`. `audit_event` and `approval` are 15's (C16).

```csharp
// Sketch only.
record AccessRequest(AgentId Agent, ServiceId Service, string Action, string Purpose);
abstract record AccessDecision;
sealed record Granted(LeaseId Lease, DateTimeOffset ExpiresAt) : AccessDecision;
sealed record NeedsApproval(ApprovalId Request, Tier Tier) : AccessDecision;
sealed record HumanRequired(string Reason) : AccessDecision;
sealed record Denied(string Reason) : AccessDecision;

interface IIdentityService {
    Task<AccessDecision> RequestAccessAsync(AccessRequest request, CancellationToken ct);
    Task<BrokeredResult> CallAsync(LeaseId lease, BrokeredCall call, CancellationToken ct);
    Task RevokeAsync(RevocationScope scope, CancellationToken ct);
}
```

### Settings [PROPOSED] (DECISIONS-LOG round 13; registry in 03)

"Owner" means the operator of the install. A change is written to 15's `audit_log`. Floors cannot be loosened by any setting.

| Key | Type | Default | Scope | Who may change | Change needs approval? |
|---|---|---|---|---|---|
| `identity.kek_provider` | enum: `dpapi`, `file`, `tpm`, `openbao` | **DECIDED (owner, 2026-11-16):** `dpapi` on a Windows host, `file` (a protected key file) on other hosts. **DECIDED (owner, 2026-11-19):** `tpm` is an explicit opt-in value on Linux (see "Linux TPM-sealed KEK"); a Linux VM host defaults to `file` | install | owner, in setup wizard | yes (DEK re-wrap) |
| `identity.kek_recovery_location` | text (write-once location for the sealed KEK copy) | sealed offline copy held by the owner | install | owner | yes |
| `identity.lease_ttl_minutes` | int | 15 | install | owner | yes if raised |
| `identity.approval_expiry_hours` | int | 24 | install | owner | yes if raised |
| `identity.approval_channel` | enum: `client_and_gc`, `gc_only` | `client_and_gc` | install | owner | yes; `gc_only` still needs the owner's authenticated session |
| `identity.totp.tier_ordinary` | tier | Tier 2 | install | owner | yes if lowered; floor Tier 2 |
| `identity.totp.tier_sensitive` | tier | Tier 3 | install | owner | yes if lowered; floor Tier 2 |
| `identity.totp.sensitive_services` | list of service IDs (money or identity) | empty; setup wizard asks the owner to tag services | install | owner | yes |
| `identity.signup_whitelist` | list of service IDs | empty | install | owner | yes; needs counsel (platform terms, account creation) |
| `identity.canary_services` | list of service IDs | every service with a mounted cookie profile | install | owner | yes if reduced |
| `identity.audit_anchor_target` | text (location the host cannot overwrite) | unset; setup wizard requires one before any mount is enabled | install | owner | yes |
| `identity.signing.rotate_requires_approval` | bool | true | install | owner | yes if turned off; floor on [PROPOSED] |
| `identity.signing.export_requires_approval` | bool | false | install | owner | no [PROPOSED] |
| `identity.merge_credential` | enum: `owner_app`, `linked_user` | no default; chosen in setup wizard (round 12). Registered 2026-11-20 with the shipped default `linked_user` (the setup plan default) and the companion `identity.merge_credential.app_id_ref` (a `secret://bazaar/` reference, empty for `linked_user`); the setup apply writes both (doc 45 step 10). | install | owner (the setup operator writes it at install) | yes; not enforced by the registry, which cannot see the stored value: the merge flow acts only on a signed owner approval (OPEN) |

## Behaviour and edge cases
- **Audit first:** the event is written to 15's `audit_log` before any lease is issued.
- **Lease TTL:** `identity.lease_ttl_minutes` (default 15) for brokered credentials. GitHub tokens are capped by their own lifetime (unverified).
- **Approvals** expire after `identity.approval_expiry_hours` (default 24); an expired approval is never reused.
- **Revocation** is immediate for brokered calls and leases. A minted GitHub token stays valid until it expires (up to one hour, unverified); this is accepted.
- **Hard taint:** the mount and account browser profiles detach, and Tier 2 leases are refused. Canary use is a 15 detection event that applies hard taint.
- **Erasure:** Soul deletion destroys its DEK; a tombstone is appended. Backups keep old DEKs until the erasure window ends (33). Legal sufficiency needs counsel.
- **Master-key loss:** every credential is re-issued; Soul memory and history survive.
- **Replay, restart, quarantine:** approval and lease IDs are single-use. Leases and approvals persist across restarts, so no silent widening. Quarantined agents cannot request leases, and their existing leases are revoked.
- **Reader sessions** are tool-less and request no leases [PROPOSED].
- **Secrets in output:** brokered results are scanned for credential patterns before they reach a GC or the Vault.

**Lease observers** [PROPOSED]
`ILeaseObserver` (in `Bazaar.Server.Identity.Abstractions`) lets another module hear lease changes without Identity depending on it. `IdentityService` calls every registered observer after a lease is stored and audited (`OnIssuedAsync(CredentialLease)`) and after a revocation is stored and audited (`OnRevokedAsync(RevocationScope)`, agent-wide or global, including the revocation done when a quarantined agent asks). The lease carries ids and timing only, never a secret value; an observer that needs the value resolves it itself host-side through `ISecretStore`. The lease id (`lease.Id.Value.ToString()`) is the stable key an observer pairs issue and revoke on. A throwing observer is logged and never changes an access decision or a revocation. The first user is the leased-credential matcher in Security (doc 15).

## Testing
- **Real Postgres:** agent-facing roles cannot read the Passport schema. Crypto-shred leaves ciphertext unreadable. The restore drill decrypts from the offline KEK copy.
- **Fakes:** KEK provider and GitHub endpoint cover token mint, scope narrowing, expiry, and a push token that never reaches a VM path.
- **`ISecretStore`:** an agent-facing caller asking for a provider or App key is denied; host-side callers succeed.
- **Policy and approvals:** every (tier, taint) combination via 15's table. A hard-tainted session cannot obtain a Tier 2 lease. Tier 2 blocks until approved. An agent cannot approve its own request.
- **Settings floors:** a TOTP tier below its floor, or a canary response below hard taint, is rejected at save time.
- **Injection:** a cookie for service A is never returned for service B.
- **Mounted folder:** only metadata and the cookie profile. No file matches a key, DEK, Passport or audit schema. Canaries are present. The mount detaches on simulated hard taint. No worktree path overlaps the mount.
- **Browser:** the anonymous profile holds no cookies; account cookies go only to allowlisted sites.
- **Audit first:** a failed audit write yields no lease. **Kill switch:** after the per-agent switch, no lease succeeds.

## Work packages
1. Schema and migrations for `soul_dek`, `credential`, `credential_lease`, `browser_profile` (real-Postgres fixture).
2. KEK provider interface, DPAPI provider on Windows, fake provider for tests.
3. DEK wrap, rotation and crypto-shred (after 2).
4. `ISecretStore` with bootstrap separation and purpose checks (after 1, 2).
5. `RequestAccess` and credential-lease store, audit-first (after 1, 15's policy and audit).
6. GitHub App token minter and host-side push token (after 4, 5).
7. OAuth device-flow runner, including owner-class credentials (after 4).
8. TOTP generator (after 5).
9. Browser profile store, cookie materialisation, injection, canary seeding (after 1, 3, 5).
10. Mounted-folder writer enforcing the allowed-class list (after 9).
11. Kill switch and revocation scopes (after 5, 6).

## Conflicts
- **Windows KEK custody vs recovery on new hardware** (33 C1, open): DPAPI machine scope needs a second master-key copy to recover. The provider and recovery location are settings; the recovery gap itself stays open in 33.
- **Erasure legal sufficiency** (C01): key destruction is not yet validated by counsel.
- **GitHub App token lifetime** is unverified until test T4 (21 C3).
- **Cookie profile in backups** (for 33): 33 snapshots Soul folders, and the mount holds cookies. 15 excludes cookie profiles from backups by default [PROPOSED]; doc 33, "Cookie profile exclusion [PROPOSED]", confirms.
- **Canary detection and per-agent share and OS account** (for 15): 15 must define the detection event that canary use raises.
- **Owner approval signing key** (for 32, flagged by 28): the device-held key class is not yet defined.
- **Already decided, for other docs:** 16 and 17 drop any blanket Passport-free browser VM (C22). 16 Q2's second share stays an explicit exception (C02). 03 and 05 reduce their resolvers to bootstrap values (C05). 27 renames its client store interface (C05).

## Questions for the owner
ANSWERED: the mounted folder holds metadata plus a session-cookie profile, detached on hard taint (DECISIONS-LOG round 2).
ANSWERED: the browser is full Chromium, with anonymous and account profiles inside the existing VMs (DECISIONS-LOG round 7).
ANSWERED: fork-and-PR stays as decided; if GitHub refuses, the feature uses installed repositories only (DECISIONS-LOG round 3).
ANSWERED: erasure uses per-person keys and tombstones; legal sufficiency still needs counsel (DECISIONS-LOG round 2).

1. **Second holder of the sealed KEK copy.** Default: none; the owner holds the one sealed copy. A second holder receives key material, which is a custody change, so it is your decision. Confirm, or name a second holder.
2. **Passkeys.** Default: owner-held only, never in the Passport. Storing them in the Passport would break the never-mounted list. Confirm.
3. **Cookie profile at rest.** Default: encrypted on the host, decrypted into the mount only while a session runs. This is a security floor that no setting can loosen. Confirm.
4. **Tier 2 gating (Claude's reading, to confirm).** Per-action approval always applies (15). Hard taint additionally blocks Tier 2 in the tainted session (C06). Confirm.

MOVED TO SETTINGS: identity.kek_provider, identity.kek_recovery_location, identity.lease_ttl_minutes, identity.approval_expiry_hours, identity.approval_channel, identity.totp.tier_ordinary, identity.totp.tier_sensitive, identity.totp.sensitive_services, identity.signup_whitelist, identity.canary_services, identity.audit_anchor_target (DECISIONS-LOG round 13)
