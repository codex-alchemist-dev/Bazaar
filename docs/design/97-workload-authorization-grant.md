# Workload Authorization Grant (WAG) support

Status: PROPOSED (owner name pending; nothing below is DECIDED) · Owner questions: 3 (answered by card, 2026-12-09) · Spec: `draft-carleton-workload-authz-grant-02` (IETF individual Internet-Draft, Informational, 2 November 2026, expires 6 May 2027)
Depends on: 14-identity-service-and-passport.md, 15-security-taint-and-approvals.md, 48-gap-decisions-security-identity.md (credential broker), 06-agent-runtime.md, 32-remote-access-auth-and-privacy.md, 42-deps-as-modules.md · Used by: none yet

## Purpose
WAG lets a platform that hosts many agents act as a Workload Identity Provider (WIdP). It signs a short JWT that names one agent. A third-party OAuth authorization server (AS) that trusts the platform once accepts the JWT at its token endpoint (RFC 7523 JWT bearer grant) and issues an access token under its own policy. No per-agent registration happens at the AS. Bazaar already keeps every agent's credentials behind the credential broker, so WAG would be one more credential kind the broker can release. This doc records how it maps, what it takes, and how Bazaar behaves without it. It adopts nothing yet.

## What the spec says (revision 02)
- Grant: `grant_type=urn:ietf:params:oauth:grant-type:jwt-bearer`, `assertion=<WAG>`, `resource=<RS>` (RFC 8707, recommended). Client authentication optional. The AS must not require a registration per agent and must not issue refresh tokens.
- JWT: header `typ` is `oauth-wag+jwt`. Claims `iss` (https issuer of the WIdP), `sub` (opaque, immutable agent id, never reassigned), `aud` (the AS issuer), `exp`, `iat`, `jti`; optional `scope`, `nickname` (display only, never an input to authorization) and any further claims such as `roles`. Assertions should be short-lived.
- Trust: an administrator of the AS registers the WIdP once (issuer, keys by JWKS or `jwks_uri`, optionally a tenant claim). The AS verifies only under keys of the matched issuer. It records an agent under (issuer, `sub`), never `sub` alone.
- AS metadata advertises `urn:ietf:params:oauth:grant-profile:wag` in `authorization_grant_profiles_supported`.
- Open in the draft: proof of possession (the grant is a bearer assertion), `jti` replay rejection (optional), agent ownership (issue 13). The editors say every part may change or be withdrawn, and that it is not a shipped or committed design.

## Where Bazaar already matches
| WAG | Bazaar today |
|---|---|
| Agent identity is opaque, per agent, never reassigned | Agent ids are per-agent strings, and Passport, broker and audit all key on them (doc 14, 48). |
| Short-lived, per-use credential | Broker leases: default 5 minutes, ceiling 15, hard ceiling 60, refused rather than clamped (doc 48). |
| Access decided by the relying party, not self-declared | The broker grant (`broker_agent_grant`) is the owner's decision and bounds every lease; a WAG `scope` claim would be a request, never a grant. |
| One signing authority, rotatable keys, keys never exported | `ISigningKeyService` (doc 14): purpose-keyed ECDSA P-256 keys, sealed under the KEK, rotation needs owner approval, public keys listable. WAG's ES256 maps to `EcdsaP256Sha256`. |
| Agents never hold long-lived secrets | Brokered call is the preferred release mode (doc 14): the host makes the upstream call and returns only the result. |
| Per-agent attribution | One GitHub App per agent (doc 14) already gives per-agent attribution at GitHub. WAG gives the same at any AS that adopts it. |

## Where Bazaar differs
- **Direction.** Bazaar's broker today is a client of providers that need their own credentials (GitHub App tokens, cookies, provider keys). WAG makes Bazaar an issuer that third parties trust. That is a new role and needs a publicly reachable issuer URL with `jwks_uri`, which collides with "instances are private by default" and "no web client, ever" (doc 32; only a read-only status page and a narrow sign-in page are allowed). It needs an owner decision (question 2).
- **Counterparties.** No AS that matters to Bazaar is known to accept WAG today. GitHub uses GitHub App JWTs and installation tokens, and the model providers use API keys. WAG is useful only once a service Bazaar agents use registers Bazaar's issuer. The draft itself is exploratory.
- **No proof of possession.** A stolen assertion is a bearer credential until `exp`. Bazaar's lease model revokes at the next broker call; an assertion already minted cannot be recalled. Mitigation here: assertions live no longer than 60 seconds, are minted only host-side, and the broker performs the token request itself (brokered call), so the assertion never enters a VM or an agent turn.
- **Claims leak identity.** `nickname` and `roles` would tell a third party who the agent is. Bazaar's privacy rules treat that as an operator choice with the most protective default.
- **Grant authority.** WAG leaves "what may this agent do" to the AS. In Bazaar the owner-approved grant still bounds what the broker will even request.

## Proposed design (all PROPOSED)
Everything is an optional module; the one broker core change is the kind registry in item 1.

1. **Module `Bazaar.Server.CredentialBroker.Wag`** with `Bazaar.Server.CredentialBroker.Wag.Abstractions`. Abstractions: `IWagIssuer` (mints an assertion for one agent, one AS audience and one resource), `IWagClaimSource` (supplies optional claims; default supplies none), `IWagTokenClient` (does the RFC 7523 token request; the only network seam). **Gap found:** today `BrokerLeaseKind` is a closed enum (`GitHubRepositoryToken`, `InjectedCookie`) and `CredentialBroker` branches on it, so there is no plug-in point for a new credential kind. Adoption therefore needs a small broker change first: an open kind registry (`IBrokerLeaseKindHandler`, keyed by kind id) that the two built kinds also use. That change is its own docs amendment to doc 48 and its own PR, and WAG is its first outside user. Until then the module cannot register.
2. **Issuer and keys.** A new signing purpose `wag` in the Identity signing service (ES256, one live key, rotation owner-approved as for every purpose). The module signs through `ISigningKeyService` only and never sees a private key. `kid` is the key version. The assertion `typ` is `oauth-wag+jwt`; `iss` is the operator-set `Bazaar:Wag:Issuer`; `sub` is `agent/<agent id>`; `jti` is a fresh random id; `exp` is at most `iat` plus `Bazaar:Wag:AssertionSeconds` (default 60, floor 1, ceiling 300).
3. **Release mode.** Brokered call only. The agent asks for `service`, `resource` and `purpose`. The broker checks the kill switch, revocation, quarantine and taint, requires an owner-approved grant naming that AS and resource (a new grant row kind `wag`, written only through the owner-approved `grant-scope` action, like every grant), writes the audit entry first, mints the assertion, makes the token request and returns only the result or a handle to a short-lived injected token. No assertion and no access token is returned to the VM unless the grant says so.
4. **Claims.** Default claims: `iss`, `sub`, `aud`, `exp`, `iat`, `jti`, and `scope` copied from the grant (never wider). `nickname` and `roles` are off by default (`Bazaar:Wag:IncludeNickname`, `Bazaar:Wag:IncludeRoles`, each an operator choice per AS grant, audited when on).
5. **Issuer publication.** Bazaar serves no public endpoint by default. An operator who enables `Bazaar:Wag:PublishMetadata` gets one read-only document (`/.well-known/oauth-authorization-server`-style issuer metadata with `jwks_uri` and the JWKS), behind the same exposure controls as the status page (doc 32). Or the operator pastes the JWKS into the AS by hand, which the spec allows ("JWK Set entered directly"). Rotation then needs a manual re-paste, and the audit entry for a rotation says so.
6. **Guard rails.** Assertions are minted on demand and never stored. A refused token request surfaces the AS `error`, `error_description` and `error_uri` text only after secret-pattern scanning (doc 14), and "who must act" (administrator or platform) is shown to the owner. A per-AS cap on assertions per minute (`Bazaar:Wag:MaxAssertionsPerMinute`, default 30). Replay is the AS's job, but Bazaar never reuses a `jti`.
7. **Interoperability and versions.** The module targets revision 02 and records the revision it implements in the audit entry. When a later revision changes the `typ`, claim names or the metadata value, the module adds the new form behind a setting and keeps the old one for one release. The two URNs and the media type are written as constants in one file.

**Built status (2026-12-09, code only, the doc stays PROPOSED).** Lease kind `WagAccessToken` (scope prefix `wag-token:`) is served by `WagLeaseKindHandler` in the Wag module and registered only when `Bazaar:Wag:Enabled` is true, so with the module off or absent the broker refuses it `Unavailable`. A lease names the AS in `Service`, one resource (an absolute http(s) URI) in `Repositories`, and optional scopes as the keys of `Permissions` (no scope named means the grant's scopes); the base grant row is an `oauth` credential and the owner-approved route is unchanged. The grant detail (AS issuer, token endpoint, allowed resources and scopes, `IncludeNickname`, `IncludeRoles`) is `IWagGrantStore`; its Postgres table `broker_wag_grant_detail` lives in `Bazaar.Server.CredentialBroker.Wag.Postgres` (migration namespace `credential_broker_wag_postgres`) and is read through the active base grant, so a revoked grant has no detail. Wave 4 (2026-12-09): the owner-approved `grant-scope` request may carry an optional neutral `detail` (`kind` `wag`, a JSON `body` with `asIssuer`, `tokenEndpoint`, `resources`, `scopes`, `includeNickname`, `includeRoles`) for a grant whose base row is `oauth` (repositories and permissions of the base row stay empty; the detail holds the resources and scopes). The Grants module sees only the seam `IGrantDetailWriter` (kind name, `Check`, `SaveAsync`); the Wag module implements it (`WagGrantDetailWriter`, registered only when `Bazaar:Wag:Enabled` is true), and no Wag type reaches the Grants project. The canonical detail (object members sorted) is part of the approval's arguments hash, so an approval for one detail cannot write another, and a request with no detail hashes as before. With no writer for the kind, request and apply answer 422 `detail_unsupported` and nothing is filed or consumed. Apply writes the base grant (which now returns its grant id), then the detail; if the detail write fails the base grant is retired (compensation, not one transaction, because the two tables belong to two modules), the failure is audited as `credential.grant.detail_failed` and rethrown (503 `grant_write_failed`), and the approval stays consumed. If the retire also fails the base row has no detail row and a WAG lease refuses. The broker calls the new default-implemented `IBrokerLeaseKindHandler.ValidateAgainstGrantAsync` (Abstractions API 2.1.0); `WagLeaseKindHandler` overrides it and reads the grant detail without a blocking wait, and its synchronous form refuses `Unavailable` rather than pass an unchecked request. Host composition: `Bazaar.Server.Host` references the two Wag projects, lists both components in `distribution.json` (both `EnabledByDefault` false), binds the Postgres store only when `credential-broker-wag-postgres` is enabled, and reads migration namespace `credential_broker_wag_postgres` in `HostMigrations` (the table exists even while the module is off). With the module off the host registers no `WagAccessToken` handler and no detail writer. Still not built: the `wag` signing purpose is created lazily by Identity on first use and its owner-approved rotation wiring, issuer metadata publication (item 5), and a setup-wizard step. `WagOptions.AllowLoopbackHttp` (default false) lets the token client use plain http to `127.0.0.1` or `::1` only. The assertion never leaves the handler; an AS error surfaces as the broker's mint-failure path with only the exception type in the refusal detail.

## Settings (all under `Bazaar:Wag`, module `Bazaar.Server.CredentialBroker.Wag`)
| Key | Default | Range | Effect |
|---|---|---|---|
| `Enabled` | false | bool | Off: no `wag` key, no kind, no endpoint. |
| `Issuer` | none | https URL, no query or fragment | `iss`. With none set the module refuses to mint. |
| `AssertionSeconds` | 60 | 1 to 300 | Assertion lifetime; above the ceiling is refused, not clamped. |
| `MaxAssertionsPerMinute` | 30 | 1 to 600 | Per AS; over the cap the request is refused with a typed reason. |
| `IncludeNickname`, `IncludeRoles` | false | bool, set per AS grant | Owner choice 2026-12-09 (card): off by default, per-AS opt-in, audited when on. |
| `PublishMetadata` | false | bool | Owner choice 2026-12-09 (card): paste-only by default; publication is an explicit opt-in. |

Owner choices recorded 2026-12-09 on decision cards in the project thread (the tap, not typed words): build WAG (typed, "BUILD WAG when you have the time."), paste-only issuer keys, nickname and roles off by default. This doc stays PROPOSED, owner name pending.

## Degrades cleanly without it
- Not installed or `Bazaar:Wag:Enabled` off (default): no `wag` signing purpose is created, no kind is offered, no endpoint exists, and a lease request for the kind is refused with the typed reason `Unavailable`. Nothing else in the broker, Identity or the gateway changes.
- Installed but the signing service, the audit sink or the database is missing: the module refuses (fail closed). It never signs with another purpose's key.
- Uninstalled after use: grants of kind `wag` stay as inert rows; the `wag` public keys stay listable so old audit entries verify.
- An architecture test covers that no other project references the Wag module.

## What adopting it would take
1. Docs: this doc becomes owner-approved (nothing is DECIDED here); a one-line cross-reference in doc 48 and doc 14 once approved.
2. Code, about five small work packages: the broker kind registry (item 1); abstractions plus constants and JWT writer (ES256 through `ISigningKeyService`); broker kind plug-in and grant row kind; token client with tests against a fake AS (the AS side needs only a JWKS and a token endpoint); publication route behind exposure controls.
3. Setup wizard step, shown only when the module is installed.
4. A real AS to test against. None is available yet, so interoperability stays unverified until one is.

## Owner questions
1. Build now, or hold the code until a service we use accepts WAG? (Recommendation: file the docs now, hold the code.)
2. May an instance publish a public issuer and JWKS endpoint, or stay paste-only? (Recommendation: paste-only by default, publication an explicit operator setting.)
3. May `nickname` and `roles` ever be asserted to third parties? (Recommendation: off by default, per-AS opt-in.)

## Sources
- draft-carleton-workload-authz-grant-02: https://www.ietf.org/archive/id/draft-carleton-workload-authz-grant-02.txt (tracker: https://datatracker.ietf.org/doc/draft-carleton-workload-authz-grant/)
- RFC 7523, RFC 7521, RFC 8707, RFC 8414, RFC 8725.
