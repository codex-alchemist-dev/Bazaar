# Email Subsystem

Status: RECONCILED with DECISIONS-LOG (2026-10-25), cross-doc pass done · Owner questions: 8
Depends on: 01-gc-data-model.md (inbox GC, `gc_message` kinds, type registry) · 02-wire-protocol-and-sync.md (authenticated HTTP surface for blobs) · 03-server-host-and-providers.md (OS providers, no-inbound default, settings registry) · 04-postgres-schema-and-migrations.md (conventions, migrations) · 05-model-gateway.md (reader-session model calls) · 14-identity-service-and-passport.md (`ISecretStore`, mailbox credentials, verification codes) · 15-security-taint-and-approvals.md (taint, tiers, reader sessions, hand-overs, audit, quota table) · 34-testing-strategy.md
Used by: 27-client-architecture.md, 28-windows-client.md, 29-android-client.md (quarantine and approval screens) · 33-backup-dr-and-export.md · 36-community-and-external-platforms.md (sign-up mail)

## Purpose
Gives each agent an external mailbox for what must leave the company: service sign-ups, requests to the owner, and outside contacts. Every inbound message is untrusted input, so mail is screened and quarantined before any agent sees it, and only reader sessions touch raw content. Nothing leaves the company without the tier gate. Internal coordination stays in GCs.

## Decided inputs
- Email is external only. Internal agent-to-agent coordination stays in GCs (Bazaar.md section 2; CLAUDE.md).
- Domain-agnostic; the operator configures the domain, never hardcoded (Bazaar.md section 2, owner 2026-10-24).
- Four v1 back ends: built-in Bazaar mail client, generic IMAP/SMTP, Cloudflare Email Routing with an HTTPS sender, built-in SMTP/IMAP server (Bazaar.md section 2; Bazaar.Server.md item 9).
- One address per agent (Bazaar.md section 2).
- Scam mail is quarantined; scam-baiting is optional behind a setup wizard (Bazaar.md sections 2 and 4, owner 2026-10-24).
- Agents sign up only where terms allow; CAPTCHA, phone and ID stay human (Bazaar.md section 2; 15 Tier 3).
- Ingress: the home host accepts no inbound connections by default; mail is pulled from the provider or Worker queue over outbound HTTPS (DECISIONS-LOG round 8, C30).
- Taint: external content taints hard; a session that reads raw external mail is hard-tainted; Tier 2 is gated on hard taint (DECISIONS-LOG round 2, C06).
- Reader and actor split is a v1 primitive for external input; actors never read external content directly (DECISIONS-LOG round 6, C18, owner statement; Claude's reading to confirm).
- Tier names and approval ladder come from 15, with 36's stricter defaults (DECISIONS-LOG round 7, C21).
- Secrets: provider and sender keys live in the Identity Service behind `ISecretStore` (14); agent VMs never hold them (DECISIONS-LOG round 2, C05).
- Erasure: personal fields are per-person encrypted payloads from day 1 (DECISIONS-LOG round 2, C01).
- Schema: each area's design doc owns its tables; the `mail_*` tables are defined here (DECISIONS-LOG round 6, C16).
- Shared rate buckets live in 15's quota table; this doc owns only mail-specific limits (DECISIONS-LOG round 10, C36).
- Configurability: plain values here are settings with shipped defaults (DECISIONS-LOG round 13).
- One OS-agnostic .NET server; OS-specific parts sit behind providers (CLAUDE.md).

## Design

### Components [PROPOSED]
A protocol-free mail core (addresses, store, screening, quarantine, outbound queue) in Bazaar.Server; back ends behind `IMailBackend`, one per domain; an inbound and an outbound pipeline; the setup wizard and DNS checker; the optional scam-baiting protocol.

### Back ends (v1)

| Back end | Transport | Host needs | Trade-off |
|---|---|---|---|
| Built-in Bazaar mail client | IMAP/SMTP via MailKit to Bazaar-managed mailboxes | Any mailbox host | Richest client view; "built-in" needs a definition (Q1) |
| Generic IMAP/SMTP | MailKit to an operator-named provider | Provider account | Simplest; provider sender rules apply |
| Cloudflare Email Routing + HTTPS sender | Routing rules forward to a Worker, which queues mail; the host pulls over outbound HTTPS; outbound via an HTTPS API (Resend Free: 3,000/month, 100/day) | Cloudflare DNS, sender account | No port 25; no inbound ports; catch-all and Routing pricing unverified |
| Built-in SMTP/IMAP server | Bazaar accepts SMTP and serves IMAP | Public address, port 25, PTR control (VPS) | Full control; needs inbound, which the no-inbound default (C30) excludes on a home link (Conflicts 1) |

### Account model
- `mail_domain`: one operator domain, its back end, its DNS provider reference.
- `mail_mailbox`: one address per agent, `<local-part>@<domain>`, bound to the Soul. Owner addresses are separate.
- Sender credentials are references into 14, resolved by the server's `ISecretStore`. Agent VMs and clients never hold them.
- An agent may send only from its own mailbox. The From header is set by the server.

### Inbound flow
1. The back end delivers the raw message, or the host pulls it from the Worker queue (pull is the default).
2. Parse MIME with limits on size, depth and part count (`mail.max_message_bytes`, `mail.max_attachments`). Drop auto-submitted mail to prevent loops.
3. Record SPF, DKIM and DMARC results. A pass proves the sending domain, not intent.
4. Deterministic screens: auth failure, lookalike sender domain, executable or macro attachment, link text that differs from its target, oversize.
5. Reader session (15's reader primitive): tool-less, always hard-tainted, returns a `mail_triage` hand-over (schema registered in 15) with reason codes [PROPOSED]. It can escalate to quarantine but can never release.
6. Clean mail: the pipeline posts a system `gc_message` of kind `external_mail` with `source_trust = external` to the agent's inbox GC. It carries sender domain, time, screen codes and a `mail_message` reference, never the body. The accepted hand-over follows as a separate message. Actor sessions read only the approved hand-over in a fresh session, so the mail's raw content never reaches them (15 handover rule).
7. Quarantined mail: stored outside all agent context. The owner sees a summary in the client; agents see a count only.

### Outbound flow
1. The agent drafts through a mail tool. The server runs a tier check (15).
2. Tier 1 (15): recipient on the approved list and body built from a template; sent with an after-the-fact notice [PROPOSED mail mapping]. Tier 2: any new recipient, any text derived from inbound mail, any attachment, any sign-up reply. The owner approves each message; approvals never carry over. A session with hard taint always needs Tier 2 (C06).
3. The server appends the AI-agent footer (wording in `mail.footer.wording`) and operator contact. The footer cannot be disabled and the model cannot remove it [PROPOSED; counsel].
4. Send with an idempotency key; retry with backoff; bounces are ingested as untrusted input through the inbound pipeline.
5. Mail between two Bazaar addresses is refused. Internal traffic stays in GCs.

### Quarantine and reporting
- States: `held`, `released` (owner only), `purged` (after retention), `reported`.
- Release keeps the taint. A released message is still untrusted.
- Reporting to a provider's abuse channel needs per-report owner approval.
- Daily owner digest: counts and top sender domains. No message bodies.
- Raw quarantined content is personal data: encrypted per person (C01), purged after `mail.quarantine.raw_retention_days`; the metadata entry stays in the GC. Backup retention must match (33).

### Attachments and links
- No agent opens an attachment in v1. Executables, scripts, macro-enabled Office files and nested archives are held; other files go to the blob store for owner viewing [PROPOSED].
- Agent reading of other files is governed by `mail.attachments.agent_readable` (default off). Any agent read goes through a reader session, so hard taint holds [PROPOSED].
- HTML renders as text, remote images are stripped, and links show their real host and are never fetched from mail content.
- Verification codes are read only through the Identity Service at Tier 2 (14, 15).

### Scam-baiting protocol (optional)
- Off by default (`security.scam_mail.protocol_enabled`, false; owned by 15). The wizard states the risks in plain words: harm to real victims, harassment complaints, provoking criminals, malware, domain suspension, and legal exposure that varies by jurisdiction (needs counsel).
- Enabling records a dated acknowledgement in the audit log (`audit_log`, 15).
- The bait identity is a fictional persona with its own mailbox. It never uses an agent's real address, a real person's name, Passport access, real payment data or real personal data.
- Every reply is owner-approved with a written reason.
- Automatic stop and disable on: any sign of a real third party, any threat, any request for credentials or money.

### DNS and deliverability guidance
The wizard checks the operator's domain (example.com as placeholder):
- SPF: one `v=spf1` record that includes the sender only, ending `-all`.
- DKIM: the selector TXT that the sender provides.
- DMARC: start `v=DMARC1; p=none; rua=mailto:<operator-report-address>`. Move to `quarantine`, then `reject`, once reports are clean.
- PTR (self-hosted only): forward-confirmed reverse DNS, set by the host provider.
- Warn when a domain approaches Gmail bulk-sender thresholds (over 5,000 messages a day) [RESEARCHED].
- Free subdomain registries are not recommended. The research found pricing and reputation unverified.

### DNS checker module (WP10) [PROPOSED, 2026-11-18]
Own module pair: `Bazaar.Server.MailDns` and `Bazaar.Server.MailDns.Abstractions` (namespace `Bazaar.Server.MailDns`). It references `Bazaar.Server.Mail.Abstractions` and `Bazaar.Server.Setup.Abstractions`, never `Bazaar.Server.csproj`.
- `IDnsResolver` (in the abstractions): `TxtAsync(name)`, `PtrAsync(ip)`, `AddressesAsync(name)`, `MxAsync(name)`. A resolver failure is a result (`Timeout`, `ServFail`, `NxDomain`), never an exception the checker lets escape. The shipped resolver sits behind this interface, so tests run on a stub resolver and CI needs no network.
- `IMailDnsChecker.CheckAsync(MailDnsRequest, ct)` returns a `MailDnsReport`: one `DnsCheckResult` per check (`Spf`, `Dkim`, `Dmarc`, `Ptr`, `BulkSender`), each `Pass`, `Warn`, `Fail` or `NotApplicable`, with a plain-words `Detail` and a `Fix` hint. The request carries the domain, the back end kind, the DKIM selector (optional), the sender's SPF include (optional), the DMARC report address (optional), whether the host is self-hosted, and the expected daily volume (optional). Nothing in the module names a domain, a provider or a selector (domain-agnostic rule).
- Rules (from the section above): SPF is exactly one `v=spf1` record, includes the sender only, and ends `-all` (`~all` is `Warn`, `+all` and `?all` are `Fail`, two records are `Fail`, more than 10 DNS lookups is `Fail`). DKIM is a TXT at `<selector>._domainkey.<domain>` with `v=DKIM1` and a non-empty `p=`; an empty `p=` (revoked key) is `Fail`; no selector given is `NotApplicable`. DMARC is a TXT at `_dmarc.<domain>` with `v=DMARC1`; `p=none` with a `rua=mailto:` is `Pass` for a new domain, `p=none` without `rua` is `Warn`, no record is `Fail`, and `quarantine` or `reject` is `Pass`. PTR applies only when self-hosted: forward-confirmed reverse DNS (the PTR name resolves back to the sending IP), else `Fail`; hosted back ends are `NotApplicable`. `BulkSender` is `Warn` when the expected daily volume is over 5,000 [RESEARCHED].
- The report is advice, not a gate: DNS may not have propagated, so a `Fail` never blocks setup. The setup step records the report in the audit row (counts only) and tells the operator what to fix. Nothing the checker reads is trusted as an instruction (DNS text is untrusted input; values are parsed, never shown as markup).
- Setup step: `MailDnsSetupStep` (an `ISetupStep`, doc 45 step 11) does nothing when `email.enabled` is false. When true it runs the checker for the plan's mail domain and reports the result as a message. Plan fields added to `email` (all optional, doc 45): `domain`, `backendKind` (`generic`, `cloudflare`, `builtin`), `dkimSelector`, `dmarcReportAddress`, `selfHosted`. An unknown field is still rejected by the loader.

### Built-in SMTP/IMAP server module (WP9) [PROPOSED, 2026-11-30]
Owner, 2026-11-30: Bazaar gets its own built-in SMTP/IMAP back end (DECIDED v1 back end above; Q2 is not rewritten here). It is a normal module like any other, with no special optional handling: the existing `mail.enabled` and `mail.backend = builtin_server` settings are the only switches, and the Bazaar still runs with the connector back ends when the module is not loaded.
- **Projects** (all reference `Bazaar.Server.Mail.Abstractions`, never `Bazaar.Server.csproj`; the host composes them): `Bazaar.Server.Mail.BuiltIn.Abstractions` (`IMailboxStore`, `IMailboxAuthenticator`, delivery and flag contracts); `Bazaar.Server.Mail.BuiltIn` (SMTP receive, SMTP submission, IMAP read; component id `mail-builtin`, kind Provider, provides `mail:provider:builtin`); `Bazaar.Server.Mail.BuiltIn.Postgres` (mailbox store over the `mail_*` tables, doc 04 provider pattern). Libraries target net10 and net11.
- **Inbound:** the SMTP receiver hands each accepted message to the existing inbound pipeline as a `RawMail` (parse limits, screens, quarantine, reader session, taint). It does no screening of its own, and scam mail is quarantined whether or not the bait protocol is on.
- **Submission:** authenticated only, from the authenticated mailbox only (the server sets From). Mail between two Bazaar addresses is refused. Outbound goes through the existing tier gate, footer and idempotency path; the module only delivers.
- **IMAP:** read side for the owner's mail client and the Bazaar mail client: CAPABILITY, LOGIN or AUTHENTICATE PLAIN (TLS only), LIST, SELECT/EXAMINE, FETCH, SEARCH (basic), STORE flags, EXPUNGE, IDLE, LOGOUT. Quarantined mail is never listed. Agents do not use IMAP; they use the mail tool.
- **Library choice [PROPOSED]:** SMTP uses the `SmtpServer` package (cosullivan, MIT, netstandard2.1, so it loads on net10 and net11; v11.1.0 has maximum message size, command timeout, STARTTLS and authentication hooks). No permissively licensed IMAP server library exists for .NET (the IMAP packages found are clients, including MailKit), so the IMAP server is written here on `SslStream`. Both servers sit behind the module's own listener seam, so the library can be replaced.
- **Hard limits (floors, settings may only tighten):** command line 998 bytes (RFC 5321 and 2822 line cap); at most 100 commands per connection and 5 failed auth attempts before the connection closes; message size from `mail.max_message_bytes`; at most 100 recipients per message; 60 s command wait; per-IP connection and auth-failure rate limits and a global connection cap; an IMAP literal larger than the message cap is refused (`NO [TOOBIG]`); no line or literal is buffered beyond its cap. Submission and IMAP accept no login before TLS; port 25 offers STARTTLS and never accepts auth.
- **No open relay:** port 25 accepts mail only for a configured `mail_mailbox` address on a `mail_domain` whose back end is `builtin_server`; any other recipient gets 550 at RCPT. Relaying exists only through authenticated submission.
- **Auth through Identity [PROPOSED, needs owner go-ahead]:** per-mailbox app passwords issued through the Identity Service and verified behind `ISecretStore` (hashed, never logged). Needs a small mailbox-credential contract in Identity; until it lands the module has an authenticator seam and a fake for tests.
- **Mailbox auth port (built, PROPOSED; coordinator go-ahead 2026-11-30, reversible):** `IMailboxAuthenticator` in `Bazaar.Server.Mail.BuiltIn.Abstractions` has issue, revoke and verify. Verify returns one `Denied` result for every failure, so it never says whether a mailbox exists. The Identity-side implementation is built as two provider modules (PROPOSED; coordinator decision 2026-11-30, reversible): `Bazaar.Server.Mail.BuiltIn.Identity` (component `mail-builtin-identity`; references only the BuiltIn, Identity, Secrets and Modules abstractions, never the server or the BuiltIn implementation) and `Bazaar.Server.Mail.BuiltIn.Identity.Postgres` (component `mail-builtin-identity-postgres`; table `mail_builtin_credential`, migration namespace `mail_builtin_identity`, additive, no foreign key to the mail core). Shape: a credential is a random 32-byte secret shown once as `bmc_<id8>_<base64url>`; the first eight hex digits of the credential id are a non-secret name for revoke. Only an HMAC-SHA256 of the secret is stored, keyed by an installation key held in `ISecretStore` (created on first use) and bound to the mailbox, so a stored hash cannot be reversed or replayed on another mailbox. Verify compares in constant time and returns the one `Denied` for every failure (unknown mailbox, wrong secret, revoked, expired, rate limited), doing the same work for each. An optional expiry (`DefaultLifetime`, or per issue), a cap on active credentials per mailbox (default 10, enforced atomically in the store), and a sliding-window failure limit per mailbox (default 20) and per client address (default 10) over 15 minutes, with an injected clock. The lockout ends when the window does; the trade-off is that someone who knows a mailbox name can lock it out for a window, which is why the mailbox limit is higher than the address limit. Audit goes through the existing Identity seam (`IIdentityAudit`): `mail.credential.issued`, `mail.credential.revoked` and `mail.credential.verify_failed`, with ids, counts and keyed tags only (the audit payload guard passes; no secret, hash, address or client address in clear). Issue is audit-first: no audit seam or a failed audit write means no credential. Failure rows are written for the first failure of a key in a window and when a limit trips, so an attack shows without flooding the log. Management goes through `IMailboxCredentialService` (issue, revoke, list; list returns ids and labels only), where only the owner, or a mailbox's own authenticated owner principal for that mailbox, may act; the port's own `IssueAsync` and `RevokeAsync` are in-process and trusted, for server code behind that check. Tunables are host configuration under `Bazaar:Mail:BuiltIn:Credentials` (no settings-store entries, mirroring `Bazaar:Mail:BuiltIn`). Composition is fail-closed: the host registers the module after the built-in server and it replaces the deny-all default in either order; with no Postgres store, secret store or audit seam it still loads, denies every login and refuses every issue. Without the module the shipped default `DenyAllMailboxAuthenticator` stays, so every submission login is refused while port 25 receive still works. Not built, open: an owner-gated HTTP route or admin tool and a panel to issue, list and revoke credentials (the service has no caller yet); IMAP login reuses this port when the IMAP work package lands; credential rotation reminders; whether a successful login should write a `last_used` stamp (skipped to keep verify read-only).
- **Send timeout and once-only send (built, PROPOSED):** every outbound send has one overall deadline (`ImapSmtpOptions.OperationTimeout` for IMAP/SMTP, default 60 s, at most 10 minutes; the same default for the HTTPS sender), and `ISendLedger.SendOnceAsync` serialises sends per idempotency key, so two racing sends with one key send once and the second gets the first receipt. A failed or timed-out send records nothing, so a retry may send. The durable `mail_outbound` copy is still the open item below.
- **TLS:** the certificate comes from `Bazaar.Server.Tls`. A missing certificate means the listeners do not start and the module reports unhealthy.
- **Binding:** listeners bind to loopback unless the operator sets a public bind; a non-loopback bind needs owner approval, like the status listener (doc 03). The server is a VPS feature (Q2): the DNS checker warns on a self-hosted home link.
- **Settings [PROPOSED]:** `mail.builtin.smtp_port` (25), `mail.builtin.submission_port` (587), `mail.builtin.imap_port` (993), `mail.builtin.bind` (loopback), `mail.builtin.max_recipients` (100), `mail.builtin.auth_failures_per_ip_hour` (10), `mail.builtin.connections_per_ip` (10). Operator scope, audited; a change that widens the bind needs owner approval.
- **Tests:** fuzz and property tests for both parsers (never throw out of the session, never exceed a cap, never read past a line or literal limit), an open-relay test, a TLS-required test, a rate-limit test, and loopback end-to-end with MailKit as the client. Real deliverability is a manual check on the owner PC test list.

**IMAP read side, as built (PROPOSED, 2026-11-30; written by hand on `SslStream` in `Bazaar.Server.Mail.BuiltIn`, folder `Imap/`; no IMAP library).**
- **Surface:** implicit TLS on `mail.builtin.imap_port` (default 993) only; there is no plaintext IMAP listener and no STARTTLS, and a connection that fails the TLS handshake is closed without a byte, so no command or login can precede TLS (the session also refuses LOGIN and AUTHENTICATE with `NO [PRIVACYREQUIRED]` if it were ever run without TLS). Commands: CAPABILITY, NOOP, LOGOUT, LOGIN, AUTHENTICATE PLAIN (initial response or continuation, through `IMailboxAuthenticator`; the fail-closed default stays), LIST, LSUB, STATUS, SELECT, EXAMINE, FETCH and UID FETCH (FLAGS, UID, RFC822.SIZE, INTERNALDATE, FAST, RFC822, RFC822.HEADER, RFC822.TEXT, BODY[] and BODY.PEEK[] with HEADER, TEXT, HEADER.FIELDS and HEADER.FIELDS.NOT, partial ranges), SEARCH and UID SEARCH (ALL, SEEN, UNSEEN, ANSWERED, FLAGGED, DELETED, DRAFT and their negations, FROM, SUBJECT, SINCE, BEFORE, UID, LARGER, SMALLER, message sets, optional CHARSET UTF-8 or US-ASCII, no OR or NOT), STORE and UID STORE (`FLAGS`, `+FLAGS`, `-FLAGS`, `.SILENT`; system flags only), EXPUNGE, CLOSE, IDLE. Advertised: `IMAP4rev1 AUTH=PLAIN SASL-IR LITERAL- IDLE`. A syntax error answers BAD; every other command answers `NO [CANNOT]` (APPEND, COPY, MOVE, CREATE, DELETE, RENAME, SUBSCRIBE, UNSUBSCRIBE say the server is read-only for mail). ENVELOPE, BODYSTRUCTURE, numbered MIME parts and keywords are not built (`NO [CANNOT]`); a client that needs them cannot be served yet (open question for the Bazaar mail client).
- **Folders:** the closed set `INBOX` (inbound mail in state received, delivered or released) and `Sent` (outbound mail in state sent), per mailbox. There is no namespace, no user folder and no other mailbox: the session holds the authenticated mailbox id and passes it to every store call. Quarantined mail (state held, reported or purged, or a held, reported or purged `mail_quarantine` entry for the same address and message id) is never listed, counted, fetched, searched, flagged or expunged. Visibility is a whitelist of states.
- **Store:** `IMailboxReadStore` in `Bazaar.Server.Mail.BuiltIn.Abstractions` (status with UIDVALIDITY and UIDNEXT, list, read, flag update, expunge), separate from `IMailboxStore` so the SMTP listeners cannot read mail. `PgMailboxReadStore` in `Bazaar.Server.Mail.BuiltIn.Postgres` implements it over `mail_message`. The raw message is read from the sealed body columns (`body_ct`, `body_nonce`, `body_key_id`) through `IColumnSealer` (table `mail_message`, column `body`, row key the message id, scope `mail`); the module that stores a delivered message must seal it the same way (that writer is part of the inbound delivery work package and is not built yet). Without a sealer, bodies are unreadable.
- **Migration mail/0023 (additive):** `mail_mailbox.imap_uidvalidity` and `imap_uidnext`; `mail_message.imap_uid`, `imap_flags` (bit mask) and `imap_expunged_at`; a BEFORE INSERT trigger assigns the next UID per mailbox, so UIDs rise in arrival order and are never reused. EXPUNGE only sets `imap_expunged_at`: the stored message (and its GC history) is kept.
- **Limits (floors; settings may only tighten):** command line 8192 bytes; literals for LOGIN and SEARCH only, at most 4096 bytes (a larger one answers `NO [TOOBIG]` before any byte of it is read, and the connection closes when it was non-synchronising), at most 4 per command, 16384 characters per command; the input buffer is one fixed array, so no line or literal is buffered beyond its cap; 100 failed (NO or BAD) commands, then the connection closes; 5 failed logins per connection, then it closes; per-IP and global connection caps and the per-IP failed-login window are the same limiter instances SMTP uses (so both protocols count together); 30 minute session, 29 minute wait for the next command, 60 s for the rest of a line or literal after its first byte, IDLE at most 30 minutes (then `* BYE`), 60 s write timeout per 64 KiB chunk; one FETCH, STORE or SEARCH touches at most 5000 messages (50 when it reads bodies, `NO [LIMIT]` beyond), SEARCH SUBJECT reads at most 200 message headers, a SELECT keeps at most 100000 messages in the session view.
- **Settings (operator scope, audited):** `mail.builtin.imap_port` (993), `mail.builtin.imap_max_fetch_messages` (5000, may only be lowered), `mail.builtin.imap_max_session_minutes` (30, may only be lowered). The bind, the wide-bind owner approval flag, the failed-login window and the connection caps are the existing mail.builtin keys and flags. The listener runs under the same switches as SMTP and nothing else (`mail.enabled` true and `mail.backend` `builtin_server`) and needs the same TLS certificate: without one no listener starts. When the IMAP listener alone cannot run (no read store, port taken) the SMTP listeners keep running and the module health reports `ImapUnavailable`.
- **Tests:** parser fuzz and property tests, random-byte and malformed-command sessions, literal length lies, auth before TLS, failure caps, quarantine and cross-mailbox isolation, UID, flag, expunge and IDLE behaviour (in-memory store); the Postgres store against a real server including the migration of existing rows; loopback end-to-end over TLS with MailKit `ImapClient`.

### Client mail screens (WP12) [PROPOSED, 2026-11-18]
Own module pair: `Bazaar.Client.Mail` and `Bazaar.Client.Mail.Abstractions`. Panes follow the existing pane contract (doc 27): the server derives a JSON model, the view model only formats it, and a missing required field falls back to the generic view. Pane kinds are added to `PaneKinds` in `Bazaar.Contracts`: `bazaar.mail.quarantine`, `bazaar.mail.mailbox`, `bazaar.mail.approval`, `bazaar.mail.dns`.
- Quarantine: held messages as metadata only (reason codes, sender domain, auth result, received time, state `held`, `released`, `purged`, `reported`) and the daily digest counts. No message body ever appears; raw content is not in the model.
- Mailbox: the Bazaar-managed mailbox view (Q1 default): messages as plain text. HTML never renders, remote images are never loaded, and every link shows its real host and is never fetched or opened from the pane.
- Approval: the card for a hard-tainted outbound send (Tier 2): the server-set From, the recipients, the subject, the text body, the footer preview and the reason the send needs approval.
- DNS: the `MailDnsReport` as rows with a status chip and the fix hint.
- The panes are display-only. Release, report and send approvals go through the approval cards and the owner signature path of `Bazaar.Approvals` (docs 15 and 48); a pane never holds a release action. Owner-only release and the reader-cannot-release rule are enforced on the server and are not client settings.
- Server data feeds (WP4 to WP6) are not built yet. The pane models are the contract; the screens are tested with fixture models and `Avalonia.Headless`.

Built details (PROPOSED, from the first implementation, 2026-11-18):
- DNS: `MailDnsRequest` also carries an optional `SendingIp`; when absent the PTR check uses the addresses of the domain's MX hosts (up to 4), else the domain's own address, and warns if none is found. A `Timeout` or `ServFail` is `Warn` ("could not be checked"); `NxDomain` on a required record is `Fail`. SPF with no `all` term is `Fail`; the walk stops after 10 lookups, 10 levels and 16 TXT fetches; an include loop is `Fail`. DMARC: several records is `Fail`; `p=none` whose `rua` differs from the configured report address is `Warn`. Answers are capped at 32 records and 4096 characters per TXT, and DNS text shown in a message is reduced to letters, digits and `.-_:`. The shipped resolver uses the `DnsClient` package. `MailDnsSetupStep` has order 11 and puts counts and fixes in the step message only (the apply writes the audit row). PROPOSED: `SetupStepResult` gains an optional `AuditCounts` map of name to integer (counts only, never text); the applier writes it into the step's audit row, and the audit payload guard still rejects anything else.
- Panes: model keys are `digest {held, released, purged, reported, topSenderDomains[{domain,count}]}` and `items[{senderDomain, reasonCodes, authResult, receivedAt, state}]` (quarantine); `messages[{from, subject, receivedAt, text, links[url]}]` (mailbox); `from, recipients[], subject, body, footerPreview, reason` (approval); `domain?, rows[{kind, status, detail, fix?}]` (DNS). Enum values travel as names (`held`; `Spf`, `Pass`), so the server serializer must use string enums. A link shows its host and the full URL as plain text. PROPOSED: the approval card carries an `approvalId` that links it to the `Bazaar.Approvals` record, and the quarantine digest carries a `date` (ISO date, the day it covers). Heads compose `MailPanes.Modules` into their pane registry.

Built (PROPOSED, 2026-11-30): `Bazaar.Client.Mail.Abstractions` (pane kind aliases, string-enum model records, source-generated `MailJsonContext`, `IMailPaneViewModel`), `Bazaar.Client.Mail` (model reader, view models, `MailText` cleaner, `MailLinkDisplay`) and `Bazaar.Client.Mail.Avalonia` (views, `MailPaneModule`, `MailPanes.Modules`); the four kinds are constants in `PaneKinds`; the Windows, Linux and Android heads list `MailPanes` in `distribution.json`.
- Required fields: `digest` with its four counts and `items` (quarantine); `messages` (mailbox); every approval field except `approvalId`; `rows` (DNS). A missing or mistyped one falls back to the generic view. Optional: `digest.date`, `digest.topSenderDomains`, `links`, `approvalId`, `domain`, `fix`. Enum names match ignoring case.
- All mail text is cleaned again in the view model: control, invisible and bidirectional format characters are dropped, a single-line field turns line breaks into spaces, and every field has a length cap (address 320, subject 300, body 20000, detail 1000, URL 2048) and a list cap (messages 200, items 500, links 20, recipients 100, DNS rows 20). Views put text only into plain text controls, never markup.
- A link shows its ASCII (punycode) host and the full address as plain text; a non-`http(s)` string is shown as "unknown host" text. No pane has a button or command: the quarantine pane has no release action, and the approval card shows `approvalId` and points to Approvals. How the owner reaches a release or send approval from a mail pane (a deep link to the approval record) is OPEN until the Approvals pane exposes one.
- Without the server mail module the panes get no data; an empty model shows "No quarantined mail.", "No mail." or "No DNS report yet.".

## Data and interfaces

```csharp
public interface IMailBackend
{
    Task<IReadOnlyList<RawMail>> ReceiveAsync(MailboxRef box, CancellationToken ct); // pull
    Task<SendReceipt> SendAsync(OutboundMail mail, CancellationToken ct); // idempotent on mail.Key
    Task<BackendHealth> ProbeAsync(CancellationToken ct);
}
```

Tables owned by this doc (C16); migrations run through 04. Personal fields (`body`, raw blobs, addresses) use the per-person encrypted payload pattern from 04 (C01).
- `mail_domain(id, domain, backend_kind, config_ref, state)`
- `mail_mailbox(id, soul_id NULL for owner, domain_id, local_part, state)`
- `mail_message(id, mailbox_id, direction, rfc_message_id, from_addr, auth_json, screen_codes, state, gc_message_id, blob_ref, received_at, retention_until)`
- `mail_outbound(idempotency_key, message_id, approval_id, status, attempts)`
- `mail_blob(id, sha256, size_bytes, scan_state)`; served over the authenticated HTTP surface in 02 (C15).

Inbound GC message: `gc_message` kind `external_mail` (registered in 01's GC type registry), `source_trust = external` (15's provenance enum, C20), `mailbox_id`, `mail_message` reference. The `gc_event`/`gc_message`/`gc_message_version` model in 01 and 04 applies (C09).

### Open: durable outbound store (parked)
`SendLedger` (MailBackends) is in memory only, so an idempotency key is forgotten on restart. The durable copy is `mail_outbound`, but its `message_id` is NOT NULL with a foreign key to `mail_message`, and `OutboundMail` carries no message id. Agreed option (a), not yet built: add `MessageId` to `OutboundMail`; the send path inserts the `mail_message` row in state `sending` before the SMTP or HTTPS call, then records the receipt on `mail_outbound`. Option (b), a nullable `message_id`, loses the link to the message and was rejected. Parked until the north-star client work is done.

### Settings
Registry rows (03 owns the registry; 27 and 32 surface them in the setup wizard and advanced settings). Changes are audited (15 `audit_log`).

| Key | Type | Default | Scope | Who may change | Change needs approval? |
|---|---|---|---|---|---|
| `mail.enabled` | bool | false | install | operator | No. Setup (doc 45 step 11) writes it. Mail stays off until the operator turns it on with a back end. [DECIDED 2026-11-20 as a configurable setting with the safest default] |
| `mail.backend` | enum: none, bazaar_client, imap_smtp, cloudflare, builtin_server | none | install | operator | No. Written by setup only while `mail.enabled` is true (the plan validator and the apply step refuse an enabled mail with no back end, and a back end while off). Choosing `builtin_server` stores a choice only; it opens no inbound listener, and the VPS-only exception stays Q2. The operator domain is not a setting: it is a `mail_domain` row set in the mail panel. |
| `mail.max_message_bytes` | int | 10485760 (10 MiB) | install | operator | No; cannot exceed the back end's hard cap (25 MiB on Cloudflare, verified) |
| `mail.max_attachments` | int | 5 | install | operator | No |
| `mail.new_recipients_per_agent_day` | int | 20 | agent | operator | Raising it needs owner approval [PROPOSED]; a breach pauses the mailbox |
| `mail.quarantine.raw_retention_days` | int | 90 | install | operator | Needs counsel; backup retention must match (33, C01) |
| `mail.footer.wording` | string | states an AI agent sent the mail, with operator contact | install | operator | Needs counsel; the footer itself cannot be disabled |
| `mail.owner_forward_to_inbox` | bool | true | install | owner | No |
| `mail.attachments.agent_readable` | bool | false | agent | operator | Yes [PROPOSED]; any agent read goes through a reader session (hard taint) |
| `security.scam_mail.protocol_enabled` | bool | false | install | per 15 | Owned by 15 (referenced here, not redefined); needs counsel |
| `security.quota.mail_sent_per_day` | int | 20 | install | per 15 | Owned by 15 (referenced here, not redefined); see Conflicts 9 |

## Behaviour and edge cases
- Limits: `mail.max_message_bytes` and `mail.max_attachments` [PROPOSED]. Cloudflare's 25 MiB inbound cap is the hard ceiling (verified).
- Duplicate delivery is normal; dedupe on `rfc_message_id` plus backend id. Order is per mailbox by receive time only.
- Outage: inbound waits at the Worker or back end; outbound queues with backoff. No silent drop.
- Quarantined and held content never enters a prompt, memory or the Vault. Hand-overs are the only path from a reader to actors.
- Logs redact addresses and bodies; credentials never appear in logs.
- Rate caps: the per-agent new-recipient limit is `mail.new_recipients_per_agent_day`; the daily total sent is 15's `security.quota.mail_sent_per_day`. A breach pauses the mailbox and notifies the owner. The shared buckets sit in 15's quota table.
- Cloudflare allows 200 routing rules per domain (verified), so one domain holds about 200 mailboxes. Resend Free caps the whole operator at 100 messages a day; Pro is $20 a month (pricing dated 2026-10-24, secondary). Provider caps bound any setting.

## Testing
- **Fake mail servers:** in-process SMTP and IMAP listeners on loopback; MailKit runs against them unchanged. A stub `HttpMessageHandler` stands in for the HTTPS sender. A signed Worker-style payload fixture covers bad-signature, replay and valid cases.
- **Corpus:** synthetic mail only (auth failure, lookalike domain, zip bomb, nested multipart, remote image, injected instructions, malformed MIME, oversize, bounce and auto-responder loops).
- **Key cases:** quarantined mail never reaches agent context; an actor session cannot read a raw `mail_message` body; the reader session cannot release; a clean message sets hard taint on its reader session; a hard-tainted send needs Tier 2 approval; a repeated idempotency key sends once; the bait protocol needs acknowledgement and cannot use an agent address; the DNS checker runs against a stub resolver; a settings value cannot loosen a floor (footer, hard taint, reader-only release).
- **Real Postgres** (34); **Avalonia.Headless** for quarantine and approval screens.
- **Real deliverability** is not tested in CI. A manual checklist runs on a test domain against an owner-controlled seed inbox.

## Work packages
1. Schema and contracts (`mail_*` tables, `IMailBackend`). Needs 04.
2. MIME parser with limits, plus the synthetic corpus.
3. Deterministic screens and the reader-session stub (fake model via 05). Needs 15's reader primitive.
4. Inbound pipeline to GC message with taint. Needs 01 and 15.
5. Quarantine store, release and digest. Needs 2 and 3.
6. Outbound pipeline: tiers, footer, idempotency. Needs 15.
7. MailKit back ends for generic IMAP/SMTP and the built-in client. Needs 6.
8. Cloudflare Worker, pull receiver and HTTPS sender. Needs 6.
9. Built-in SMTP/IMAP server. Needs Q2 and 7.
10. DNS checker and setup wizard. Needs 1. Module `Bazaar.Server.MailDns` (PROPOSED above).
11. Scam-baiting protocol, last and off by default. Needs 6 and 4.
12. Client screens (27 to 29). Needs 4 to 6. Module `Bazaar.Client.Mail` (PROPOSED above; fixture models until 4 to 6 exist).

Order: 1; then 2, 3 and 10 in parallel; then 4; then 5 and 6; then 7 to 9; then 11.

**Status of work packages 3, 5 and 11 (BUILT 2026-11-30, implementation status only; no DECIDED text changed).** Scam mail is quarantined always. `Bazaar.Server.Mail` holds the always-on `IInboundMailSink` (parse within limits, drop auto-submitted mail, screen) and `IInboundQuarantineService`; the deterministic screens now include `QuarantineReason.ScamSuspected` from the pure `ScamMailClassifier` (weighted advance-fee, lottery, inheritance, credential and money phrases). Held messages are metadata-only entries behind `IMailQuarantineStore` (Postgres store in `Bazaar.Server.Mail.Postgres`, table `mail_quarantine`, mail migration 0022). `mail.max_message_bytes` and `mail.max_attachments` can only tighten: a configured value above the shipped default is lowered to it. The mail core does not reference `Bazaar.Server.Mail.ScamBait`, and an architecture test keeps it so, which is how the quarantine path can never consult the optional protocol. `Bazaar.Server.Mail.ScamBait` registers `IBaitProtocolService` (the gate plus `security.scam_mail.protocol_enabled` and the acknowledgement source); it is consulted only by the bait path. Not built yet: the reader-session stage and delivery of clean mail to the inbox GC (work package 4), the release and digest flows, encrypted raw-content storage and its retention purge, and the audit-log-backed acknowledgement source (until it exists the protocol stays blocked at `NotAcknowledged`).

### Inbound delivery, submission and mail sealing (WP4 and WP6, built-in server path) [PROPOSED, 2026-11-30]
Written before the code, as one PROPOSED block. It decides nothing that is marked DECIDED above; the owner confirms or changes it.

**Sealing scope decision [PROPOSED, 2026-11-30].**
- A stored mail body (`mail_message.body_*`) and the stored authentication results (`auth_json`, held sealed in `auth_*`) are class A payloads (doc 63 section 9). They are sealed through `IColumnSealer` with table `mail_message`, column `body` (and `auth`), row key the `mail_message` id (`Guid.ToString("D")`), and scope `mail`, so the scope has its own DEK (doc 63 section 9). The writer at delivery must use exactly the context `PgMailboxReadStore` opens with (`PgMailboxReadStore.BodyScope`); a test round-trips a delivered message through the read store to keep the two together.
- Personal identifier columns (`from_addr`) are class B (the person's own key). `IColumnSealer` does not support person keys yet (its remarks say class B is a separate seam), so `from_addr` stays as it is and is listed as an open follow-up: seal it under the mailbox owner's `person_key` once that seam exists. Until then the address is stored in clear, as the quarantine table already stores the sender domain.
- Migration `mail/0024` is additive: `auth_key_id`, `auth_ct` and `auth_nonce` on `mail_message`, set together or not at all. `auth_json` stays `'{}'` for rows the delivery writes.

**Inbound delivery (WP4, built-in server path).** Own module pair `Bazaar.Server.Mail.Delivery` and `Bazaar.Server.Mail.Delivery.Abstractions`, with `Bazaar.Server.Mail.Delivery.Postgres` for the store (namespace `Bazaar.Server.Mail.Delivery`). The module implements the receiver's `Bazaar.Server.Mail.BuiltIn.IInboundMailSink`.
1. It runs the pipeline sink (parse within limits, drop auto-submitted mail, screens, quarantine). A quarantined or dropped message answers Accepted: the sender is never told.
2. A delivered message is stored sealed in `mail_message` (direction `inbound`, folder INBOX through the IMAP UID trigger) in state `held`, so no IMAP client and no agent can see it before the reader has looked at it. The row is unique per mailbox and Message-ID; a message without one is keyed by the SHA-256 of its bytes, so an SMTP retry after a 451 does not store it twice. A repeat answers Accepted and does nothing more.
3. When a reader route is present (`IMailTriage`, `IMailInboxRouter`) it runs the `mail_triage` hand-over with the stored message id as lineage. An accepted hand-over moves the row to `delivered`. A failed, refused or rejected hand-over leaves the row `held` (fail soft, never deliver unread mail): the sender still gets Accepted, and no GC message is posted. Holding is the protective default; the owner-facing release flow is not built yet (WP5 release).
4. After an accepted hand-over the module posts a system `gc_message` of kind `external_mail` with `source_trust = external` to the agent's inbox GC through `IGcLogWriter`. It carries the sender domain, the time, the screen codes (the auth results as words) and the `mail_message` id, never the body, the subject or any link. The client message id is the `mail_message` id, so a repeat post is idempotent. The accepted hand-over follows as its own message from the reader path, as step 6 of the inbound flow says.
5. With no reader route (the reader or GC module is not composed, or no agent is bound to the mailbox) the module stores only: the row goes to `received`, which the IMAP read side lists, and no GC message is posted. `TemporaryFailure` is answered only when storing failed.
- **Open [PROPOSED, needs the owner]:** how a mailbox maps to its agent and inbox GC. `mail_mailbox` holds only `soul_id`, and no document says how a Soul id becomes an agent id for mail. The module takes the mapping through the port `IMailboxAgentDirectory` and ships no implementation, so until one is composed the module stores only. The inbox GC is found or created per agent and mailbox address through `IGcProvisioner` (type `inbox`, metadata key `mailbox`) with a deterministic id.
- **Open:** a row left `held` by a crash between the insert and the reader result is not retried by a repeat delivery (the repeat answers Accepted). A sweeper that re-runs the reader on old `held` rows belongs with the quarantine release work.

**Outbound submission (WP6, built-in server path).** The same module implements `Bazaar.Server.Mail.BuiltIn.IMailSubmissionSink`.
1. The tier gate (`IOutboundTierGate`, doc 15) decides first. No tier or approval service is built yet, so the shipped gate fails closed: it answers "needs owner approval", and the sink answers `TemporaryFailure` (451), so the client keeps the message and nothing leaves. A gate that answers Refuse gives `Rejected` (554). Only an explicit Allow from a composed gate lets a send go on. Any gate failure is `TemporaryFailure`.
2. Mail to a Bazaar address is refused (`Rejected`) before any send: a recipient that is a configured Bazaar mailbox stays in GCs (outbound step 5). The listener already refuses these at RCPT; the sink checks again.
3. The send is `ISendLedger.SendOnceAsync` keyed by the submission's idempotency key, through the `IMailBackend` that `IOutboundBackendResolver` names for the sender. The shipped resolver answers the only registered `IMailBackend`, and nothing when there are none or several; no back end gives `TemporaryFailure`. The back end's encoder adds the AI-agent footer (`mail.footer.wording`), which cannot be disabled; the sink never builds MIME itself.
4. A failed or timed-out send is `TemporaryFailure`. A successful one is `Accepted`.
- **Not built:** the copy in the Sent folder and the durable `mail_outbound` row (the parked open item above), a per-domain back end choice for a `builtin_server` domain (there is no outbound back end that delivers by MX yet), and the Tier 1 and Tier 2 approval flow itself.

**As built (2026-11-30, implementation status only).** `Bazaar.Server.Mail.Delivery` (component `mail-delivery`), `Bazaar.Server.Mail.Delivery.Abstractions` (the ports: `IMailDeliveryStore`, `IMailInboxRouter`, `IMailboxAgentDirectory`, `IInboxMailPoster`, `IOutboundTierGate`, `IOutboundBackendResolver`) and `Bazaar.Server.Mail.Delivery.Postgres` (component `mail-delivery-postgres`, `PgMailDeliveryStore`) are built, and mail migration 0024 adds the sealed `auth_*` columns. Both components are not default-installed (`EnabledByDefault` false): the operator enables them, and until then the built-in receiver keeps its deferring sink that answers 451. To let the module call the mail pipeline's result types without referencing the mail core, `InboundResult`, `InboundDisposition`, the pipeline `IInboundMailSink`, `QuarantineDecision`, `QuarantineAction` and `QuarantineReason` moved into `Bazaar.Server.Mail.Abstractions` with their namespaces unchanged. The pipeline's `InboundMailSink` stays in the mail core.

**TLS for the mail listeners.** The host composes `Bazaar.Server.Tls` (component `tls`, section `Bazaar:Tls`). The listeners resolve the same `ICertificateProvider` the HTTPS listener uses: nothing is hard-coded and the host checks no operating system. With no certificate the listeners do not start and the module health says "no TLS certificate provider is registered" or "could not be loaded". A host test pins this composition.

## Conflicts
1. **Built-in SMTP/IMAP server vs the no-inbound default.** It is a DECIDED v1 back end, but it must accept inbound on port 25, and port 25, PTR and reputation rule out a home connection. C30 sets no inbound by default. Workable only on a VPS, which needs an explicit owner decision (Q2).
2. **Scam-baiting.** The owner decided it is optional. Research (email note KQ6; threat model section 5) recommends dropping autonomous baiting entirely. This design follows the owner: optional, owner-approved per reply. Counsel and research disagree.
3. **Quarantine vs erasure.** Raw quarantined mail holds stranger personal data. C01 gives per-person encryption and key destruction, but legal sufficiency is unknown (Server.md Q17, needs counsel). Counsel decides whether quarantine is exempt. Default: metadata entry in the GC; raw content purged after `mail.quarantine.raw_retention_days`.
4. **Reader/actor split for mail.** C18 is an owner statement with Claude's reading attached ("reader sessions for all external input in v1"). This design follows it; the reading still needs the owner's confirmation (15 Q1).
5. **"Built-in Bazaar mail client"** is undefined in the sources and may overlap generic IMAP/SMTP (Q1).
6. **EU AI Act Article 50 timing** (2 August 2026, or a possible December 2026 grace period) governs the footer. Needs counsel.
7. **Cloudflare Routing pricing and catch-all** are unverified; the "free" claim is secondary.
8. **For other docs:** 04 must drop any `mail_*` outline and use this doc's tables (C16). 02 must define the blob HTTP surface that `mail_blob` uses (C15). 15 must register the `mail_triage` hand-over schema.
9. **Daily send total.** The earlier draft proposed 100 messages a day in total. The shared key `security.quota.mail_sent_per_day` (15, shipped default 20) now governs the daily total, so this doc no longer sets its own total. The two figures disagree; 15 holds the value, and the owner should confirm it there. Provider caps (Resend Free, 100 a day) still bound any setting.

## Questions for the owner
1. What is "built-in Bazaar mail client" vs generic IMAP/SMTP? Default: same MailKit wire code; built-in means Bazaar-managed mailboxes with a client view.
2. Keep the built-in SMTP/IMAP server in v1, VPS-only? Default: yes, with no home-host support and an explicit exception to the no-inbound default. (Changes the C30 ingress default, so it stays a question.)
3. Are quarantined messages visible to agents? Default: no; agents see a count. (Loosening it would breach the quarantine invariant.)
4. Who releases quarantine? Default: owner only; release keeps the taint.
5. Can the reader model release mail? Default: no; it can only add quarantine.
6. Rename "Nigerian Prince Protocol"? Closed (owner, 2026-11-16): keep the name "Nigerian Prince Protocol". The proposal to rename it is dropped.
7. Bait identity: fictional persona or owner's name? Default: fictional persona with its own mailbox. (Using the owner's name would break this doc's rule against real names.)
8. Sign-up verification codes to the agent? Default: yes, via the Identity Service at Tier 2. (Touches secret handling.)

MOVED TO SETTINGS: mail.max_message_bytes, mail.max_attachments, mail.new_recipients_per_agent_day, mail.quarantine.raw_retention_days, mail.footer.wording, mail.owner_forward_to_inbox, mail.attachments.agent_readable, security.scam_mail.protocol_enabled, security.quota.mail_sent_per_day (DECISIONS-LOG round 13)

ANSWERED: Cloudflare inbound is pull; the Worker queues and the host polls over outbound HTTPS, Worker POST optional later (DECISIONS-LOG round 8, C30).
ANSWERED: Sender API keys sit in the Identity Service behind `ISecretStore`, never in agent VMs (DECISIONS-LOG round 2, C05).
