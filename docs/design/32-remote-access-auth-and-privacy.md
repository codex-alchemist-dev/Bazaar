# Remote Access, Authentication, Authorization and Privacy

Status: RECONCILED with DECISIONS-LOG (2026-10-25), cross-doc pass done · Owner questions: 3
Depends on: 01-gc-data-model.md, 02-wire-protocol-and-sync.md, 03-server-host-and-providers.md, 04-postgres-schema-and-migrations.md, 14-identity-service-and-passport.md, 15-security-taint-and-approvals.md, 33-backup-dr-and-export.md · Used by: 02-wire-protocol-and-sync.md, 27-client-architecture.md, 28-windows-client.md, 29-android-client.md, 30-linux-client-and-packaging.md, 33-backup-dr-and-export.md

## Purpose
How a client reaches a home-hosted server, how humans prove who they are, what each principal may do, and how Bazaar behaves when an instance has several human members under privacy law. It implements the `IConnectionAuthenticator` hook in 02 and supplies the human identity that 15 requires for approvals.

## Decided inputs
- Remote access is the operator's choice; the setup guide documents Tailscale, Headscale, WireGuard and Cloudflare Tunnel. Tailscale's Personal plan is non-commercial per its terms (owner, 2026-10-24).
- Ingress: the home host accepts no inbound connections by default. It polls GitHub and mail providers; an overlay or tunnel is optional for real-time webhooks (owner, DECISIONS-LOG round 8, C30, 2026-10-25).
- A read-only status page is allowed and never shows chat, code or Vault content (Server.md §1). A narrow interactive sign-in page is allowed, separate from the status page (owner, 2026-10-24). Its three-route scope is decided (DECISIONS-LOG round 11, C42, 2026-10-25; section 4).
- No device pairing (owner, 2026-11-16). Every client is built by its company's server and bound to it, so it connects automatically. A person signs in as a user, and each sign-in mints a revocable per-device credential.
- Other humans join as coworkers treated as seniors; DMs are two-member GCs; the owner reads all, others may request access (CLAUDE.md; 01).
- An instance is normally one person's or company's private workspace; with several human members, global privacy-law compliance settings apply (Server.md item 17).
- Erasure: personal fields are stored as per-person encrypted payloads from day 1; erasure destroys the key and appends a tombstone; structure, authorship and timestamps stay (owner, DECISIONS-LOG round 2, C01, 2026-10-25). Legal sufficiency is OPEN (needs counsel).
- Approvals come from a platform-signed human identity, never an agent (15).
- Shared limits come from 15's quota table (owner, DECISIONS-LOG round 10, C36, 2026-10-25).
- Push wake-ups are bare hints; content is fetched over the authenticated connection (owner, DECISIONS-LOG round 5, C41, 2026-10-25).

## Design

### 1. Connection options and trust model
The server opens no inbound ports or tunnels itself. Options are documentation plus config.

| Option | Third party in path | Inbound port | Notes |
|---|---|---|---|
| Tailscale | Control plane; data is WireGuard, relays see ciphertext | none | Personal plan non-commercial; company use needs a paid plan (needs counsel); seat per human |
| Headscale | operator only | none | no seats, operator runs control server |
| WireGuard | none | one UDP port | most manual; CGNAT blocks it |
| Cloudflare Tunnel | Cloudflare terminates TLS, sees plaintext | none | WebSocket fit unverified; weakest self-hosted posture; operator option only |
| Port forward + DDNS | none | yes | discouraged |

[PROPOSED] Trust rule: the network is never the only gate. Overlay membership is reachability, not identity; every connection presents a per-device credential.

### 2. TLS for a home server [PROPOSED]
`ICertificateProvider` sources: operator PEM/PFX; ACME for an operator domain; overlay-issued certificate (unverified). Plain `ws://` only on loopback. Pairing may record the server key hash (trust-on-first-use pin). No mTLS in v1.

### 3. Device pairing [REMOVED, owner 2026-11-16]
There is no pairing flow: no offer, no `user_code`, no `device_code`, no pairing QR code, and no native approval of a new device. The owner's rule covers every Bazaar client, because each client is built by its company's server and bound to it (docs 37 section 4a, 41, 45 section 2.1). A client connects to its server automatically and signs in as a user (section 4 for the browser path, and section 5 for the credentials that sign-in issues).

Bootstrap: owner creation uses the one-time code printed at the first start, from loopback only (doc 45 section 1).

**Getting the client onto a device.** Users never run build scripts. Each company's server installer builds that company's clients in one click and leaves the installers (for example `.msix`, `.apk`) in an output folder (doc 37 section 4a). Installing a built client on a device, by QR code or link, is not yet designed (Question 4).

### 4. Interactive sign-in page [DECIDED scope (C42, 2026-10-25); route details PROPOSED]
**Tension, resolved by the owner:** the owner's 2026-10-24 exception allows a narrow sign-in page, and round 11 approved this three-route scope (off by default, no content shown). An earlier CLAUDE.md line, "no web client, ever", was an agent's paraphrase and the owner removed it on 2026-11-17 (DECISIONS-LOG round 26). The fence below stops the page growing into a client.

Purpose: sign a human in from a new device with a passkey, then hand off to a native client. Separate listener and routes from `/status` (02).
- Routes, exactly three, covering sign-in, pairing approval and recovery:
  - `/signin`: passkey assertion.
  - `/signin/register`: pairing approval. A passkey is enrolled here only after the native approval in section 3 has been given. The approval itself stays native.
  - `/signin/recover`: recovery-code sign-in.
- Handoff: success redirects to `bazaar://signin?code=...`, a 60 s single-use handoff code. The native client redeems it at `/auth/handoff` (an API route on the 02 surface, not a page) for a normal device credential. There is no separate "done" page.
- Shown: server display name, the sign-in control, generic error text.
- Never shown: GC or agent names, member or device lists, counts, version beyond a build id, logs, links to data, any response distinguishing valid from invalid usernames.
- No session cookie beyond the ceremony, with one exception: `audience=admin` (doc 51 section 5, PROPOSED) redirects to `/admin/session/redeem`, which sets the admin panel's own short-lived cookie. The panel is the only place a browser renders Bazaar content, and only for accounts holding an admin capability.
- Off by default; operator enables it and sets the bind address.

**Handoff store and audience binding [PROPOSED].** `Bazaar.Server.SignIn` (doc 40 section 4) holds the handoff codes: 256-bit random, 60 s, single use, stored only as a SHA-256 hash, in a bounded in-memory store. Each code is bound to an audience, `admin` (the panel, redeemed at `/admin/session/redeem`) or `native` (redeemed at `/auth/handoff`). Redeeming for the wrong audience fails and burns the code. `POST /signin/assert` takes `audience` (query or body) and answers `{"redirect": ...}`: `/admin/session/redeem?code=...` or `bazaar://signin?code=...`. Passkey verification is a port (`IPasskeyAssertionVerifier`); until an adapter is registered every assertion fails. Settings: `signin:enabled` (native, default off) and `signin:adminEnabled` (admin audience, default on while the panel is on); the routes are served when either is on. Every failure answers the same 401 body. `/signin/register` and `/signin/recover` return 501 until their own work packages land. The rate-limit bucket name is `signin`; enforcement belongs to the rate-limit module.

**Passkey verification and registration, `Bazaar.Server.SignIn.WebAuthn` [PROPOSED].** This module (component id `sign-in-webauthn`, depends on `sign-in` and `audit`) replaces the deny-all verifier and the 501 on `POST /signin/register`. It is hand-written WebAuthn rather than the `Fido2` package: `Fido2` 4.3.3 pulls the native `NSec` library and is not trim or AOT compatible, and 5.0 is preview only. The scope is small and fixed: ES256 (P-256) keys, attestation `none` only, discoverable credentials, user verification required.
- **Assertion checks (all required):** operator-configured relying-party id and exact origins; client data type, the server-issued single-use challenge, allowed origin, not cross-origin; rp-id hash; user presence and verification; backup-state flag consistent with backup eligibility; ES256 signature; the user handle (the principal id) when the authenticator returns one; a strictly increasing sign count, stored by compare-and-set so a clone or a racing replay cannot both win. A counter that is zero on both sides is accepted, because synced passkeys often have none. Every failure returns null with no reason.
- **Settings (operator config keys, safe default is closed):** `signin:rpId` (shared with the page; no default), `signin:webauthn:origins` (list or comma-separated; https, or http for `localhost` only; each host must be the rp id or a subdomain), `signin:webauthn:bootstrapPrincipalId`, `signin:webauthn:bootstrapEnabled` (default true). With no rp id or origin the module refuses every assertion and registration. **Setup default [PROPOSED, coordinator decision 2026-11-30, reversible]:** for a production instance `storage bootstrap` writes `signin:enabled=true`, `signin:rpId=localhost` and `signin:webauthn:origins=http://localhost:7390` into `config/volume.json`, so the owner can sign in on the server machine. Remote origins are the operator's to add through two setup plan keys **[PROPOSED, coordinator decision 2026-11-30, reversible; owner name pending]**: `signin.rpId` (string, default `localhost`; a bare host name with no scheme, port or path) and `signin.origins` (list of origins, default `http://localhost:7390`). Validation at plan load: an origin is https, or http only when its host is `localhost`; every origin host equals `signin.rpId` or is a subdomain of it; at most 8 origins; `signin.rpId` may not be an IP address. A plan that fails validation is refused and writes nothing. `storage bootstrap` writes the validated values into the same `signin` section of `config/volume.json`, so a plan with no sign-in keys gives exactly the loopback default above. Changing either key later is an operator change, audited, and a changed rp id invalidates every registered passkey (passkeys are bound to the rp id), so the plan warns before it applies one. The client's default endpoint is `http://localhost:8080/` so its sign-in page opens on a matching origin; `http://127.0.0.1` would not match the `localhost` rp id. The bootstrap principal is the owner row setup creates, so setup does not write it here. **Owner row as the default bootstrap principal [PROPOSED, coordinator decision 2026-12-12, reversible; owner name pending]:** when `signin:webauthn:bootstrapPrincipalId` is not set, the server resolves the bootstrap principal itself as the install's one `human` row with role `owner` (the unique-owner row of the remote migration, the same row the setup gate and `firstrun.seed` look for). An explicit `signin:webauthn:bootstrapPrincipalId` always wins (an operator who names someone else gets exactly that). No owner row means no principal and no code (closed). Nothing is written to `config/volume.json` for it, so a plan that creates the owner needs no restart-with-an-id step and nothing for the operator to copy. The check runs twice: at start (the code is issued only if the principal has no passkey) and on every bootstrap request (the principal must still be the one the code was issued for). Loopback-only bootstrap is a floor, not a setting.
- **Storage:** table `webauthn_credential` in migration namespace `sign_in_webauthn`: credential id, public key (SubjectPublicKeyInfo DER), sign count, label, principal id, device id, timestamps. No private key, attestation statement or secret. The device id is what the handoff carries, so revoking it ends sessions.
- **Registration ceremony.** `POST /signin/register/begin` (authorise, issue challenge, return the creation options) then `POST /signin/register` (verify the attestation, store the public key). Same write protection as the rest of the page (JSON body, `Origin` in the allowed list) and one generic 401 for every refusal. Only two callers may register:
  1. A human who is already signed in (adding another passkey), through the `IRegistrationPrincipalResolver` port. The host supplies the adapter over its session; until it does, this path resolves nobody.
  2. **Operator bootstrap [PROPOSED, the most robust option; doc 45 section 1 and the section 3 bootstrap line already say the same for owner creation].** At start, when the bootstrap principal (`signin:webauthn:bootstrapPrincipalId`, or by default the owner row, see Settings above) has no passkey, the server prints a one-time code (160 random bits) to its standard error, never to a log. The code is held only as a hash in memory, bound to that principal, single use, and burned after five wrong attempts. It works only from loopback and only while the principal has no passkey. A restart issues a new code while the principal still has none. Issuing the code and every registration are audited (`signin.bootstrap.issued`, `signin.passkey.registered`, `signin.passkey.register.denied`); the code, credential id and keys are never written to the audit log or any log. If the audit entry cannot be written the new credential is revoked and the call fails.
- **Open (this resolves Question 3 only as far as the default):** `/signin/register` is passkey enrolment for a signed-in human or the bootstrap operator, with no pairing approval step, matching Question 3's default. The owner still has to confirm the wording change to the decided C42 scope.
- **`/signin/recover` stays 501.** Recovery-code sign-in is a separate work package (recovery codes are table `recovery_code` in the remote schema). The route is reserved and answers a generic 501 until then.
**Recovery-code sign-in, `/signin/recover` [PROPOSED, 2026-11-30; owner name pending; not built].** The flow below is a proposal. Doc 32 and doc 48 fix only the table `recovery_code(id, human_id, hash, used_at)`, the setting `recovery.printed_codes_enabled` and the rule that biometric verification applies to sign-in on a new device and to every recovery step (doc 48 section 8). Nothing else is decided, so the route stays 501 until the owner answers Question 6.
- **Issue.** A signed-in human with a fresh biometric assertion can generate a set of 10 codes (default; setting `recovery.code_count`, PROPOSED). Each code is 16 characters from the same 32-letter alphabet as the enrolment code (80 bits), shown once, grouped for reading, and stored only as a SHA-256 hash in `recovery_code`. Generating a new set retires every unused code of the old set (`used_at` set). With `recovery.printed_codes_enabled` off no set is generated.
- **Redeem.** `POST /signin/recover`, JSON `{ "code", "audience" }`, same write protection, body cap and generic 401 as the rest of the page. The server looks up the hash, requires `used_at` null, burns the code in the same statement (compare-and-set), and on success answers like `POST /signin/assert`: `{"redirect": ...}` with a 60 s single-use handoff code bound to the human and a new device id. The audience is `native` only; the admin panel does not accept recovery codes. Every refusal answers the one generic 401 and never says whether the code was unknown, used or malformed.
- **Second factor.** The native client redeems the handoff at `/auth/handoff` as today. Doc 48 section 8 requires a biometric step for sign-in on a new device and for recovery, so the redeemed credential is a restricted one until the device completes biometric verification (Question 6a).
- **Abuse limits.** Rate-limit bucket `signin` (doc 32 section 7); five wrong attempts for one principal lock recovery for that principal for 15 minutes (setting `recovery.lockout_minutes`, PROPOSED).
- **Audit and alerts.** `signin.recovery.codes_issued`, `signin.recovery.used` and `signin.recovery.denied` go to the audit log (never the code, never its hash). A successful redeem alerts every existing device of that human with the owner-decision wake kind, so a stolen code is noticed. If the audit entry cannot be written the redeem fails.
- **Owner recovery is separate.** Losing every owner device is the doc 48 section 7 flow (bundle, quorum, time lock), not this route.

**`POST /auth/handoff` request and reply [DECIDED-in-code by the PR that built it; owner review at merge].** The native client redeems the handoff code it received at `bazaar://signin?code=...` here. The route lives in `Bazaar.Server.SignIn` and reaches the token service through `ITokenService.IssueAsync` (doc 32 section 5, `Bazaar.Server.Remote.Abstractions`).
- Request: `POST /auth/handoff`, JSON `{ "code", "device_class", "client_build" }`. `code` and `device_class` are required; `client_build` is optional. A missing field, an empty field or a body that is not JSON answers 400 `{"error":"malformed_request"}`; the body is capped at 4 KiB.
- Reply 200: the same body as `POST /auth/refresh`: `{ "access_token", "token_type": "Bearer", "expires_in", "refresh_token" }`. The device the pair is issued for is the `DeviceId` in the identity bound to the code, and the human is its `PrincipalId`; the client does not choose either. `device_class` comes from the request.
- Every refusal of the code (unknown, already used, expired, issued for the `admin` audience, over-long or otherwise malformed) answers one identical 401 `{"error":"invalid_grant"}`. The reason goes to the server log only, and the code is never logged. The code is burned on the first redeem and when it is redeemed for the wrong audience. A device that already holds credentials is not refused when its passkey signs in again: the redeem **resumes** that device (section 5, "Resuming a device" [PROPOSED, owner's choice by card 2026-12-10]); only a device revoked for another reason than sign-out is refused the same way, after the code is burned.
- 503 `{"error":"unavailable"}` when no token service or no access-token issuer is registered. With no token service the code is not touched, so the client can retry.
- Transport: the same rule as `/auth/refresh`: 403 `{"error":"forbidden"}` for plaintext off the machine unless `wire.allow_plaintext_overlay` is set. The route answers 404 unless `signin:enabled` is on, and POST only otherwise.
- Rate-limit bucket `signin`; enforcement belongs to the rate-limit module.
- **Passkey check, superseded [PROPOSED; coordinator decision 2026-11-30 under owner full-autonomy, owner can reverse]. (coordinator decision, needs owner confirmation)** An earlier design put the passkey verifier in `Bazaar.Server.SignIn.Passkeys` on the `Fido2` library (Fido2NetLib 4.x). That project is superseded by `Bazaar.Server.SignIn.WebAuthn` (section above), which is the only `IPasskeyAssertionVerifier`. `Fido2` is not used because 4.x pulls the native `NSec` library and is not trim or AOT compatible.
- **Passkey enrolment, superseded [PROPOSED; same coordinator decision 2026-11-30]. (coordinator decision, needs owner confirmation)** The earlier `Fido2`-based enrolment and the `passkey_credential` table are replaced. There is one credential store, the `Cdax.Identity.Passkeys.IPasskeyCredentialStore` port (Module.Identity), whose table is the single `webauthn_credential` table. Enrolment is the `/signin/register/begin` + `/signin/register` flow described above (a signed-in human, or the operator bootstrap code). **OPEN, depends on owner question 4:** how a person with no passkey and no signed-in session gets the first one (section 5b's console enrolment code for the first device, and whether the owner's approval key is enrolled in the same ceremony). Until that is decided there is no way to the first passkey except a row written by an operator, and no page UI for enrolment is built.
- **One parser set [PROPOSED; same coordinator decision 2026-11-30].** `Bazaar.Server.Biometric` reuses the same WebAuthn authenticator-data and client-data parsers as passkey sign-in, so there is one parser set, shared, and no second copy. The shared set is the pure library `Bazaar.WebAuthn.Parsing`; passkey sign-in and Biometric each pass their own `WebAuthnPolicy` (sign-in allows synced passkeys and the operator origin list; Biometric refuses synced credentials and accepts only `bazaar-device:<deviceId>`).
- **Development passkey check** [PROPOSED]: while `Bazaar:DevAuth:Enabled` is on, the host registers a development `IPasskeyAssertionVerifier` whose accepted "assertion" is the dev token, signing in as the dev principal on a fresh device id. It gives the dev token nothing it does not already have over the wire. It exists so the end-to-end test (`SignInAgainstRealServerTests`: challenge, assert, handoff, whoami, refresh against the real host) can run before the WebAuthn adapter does. With dev auth off the shipped deny-all verifier stays.


ASP.NET Core Identity passkeys (page updated 2026-10-13): "deliberately scoped to authentication scenarios", "isn't intended as a general-purpose WebAuthn library", needs a WebAuthn browser. So passkeys serve only this page, not native clients. Set the RP ID explicitly (`IdentityPasskeyOptions.ServerDomain`) rather than inferring it from the Host header; passkeys work only on the registered domain, so a hostname change breaks them (recovery codes cover it). Attestation state is unsigned JSON, so keep it server-side. Exact .NET 10 API names are unverified; confirm in a spike.

### 5. Tokens, revocation, WebSocket auth [PROPOSED]
| Credential | Lifetime | Stored |
|---|---|---|
| Access token (bearer, device + principal scope) | 15 min | memory |
| Refresh credential (256-bit, rotated each use) | 30 days sliding, 90 absolute | client: Android Keystore, Windows DPAPI, Linux secret service; server: hash only |
| Handoff code | 60 s, single use | server hash |

Reuse of a retired refresh credential revokes the device and audits it. Lifetimes are settings (`auth.*`, Settings table). Revocation is immediate: live sockets close 4403, a device revision is checked on connect and `auth.refresh`, and the device's approval key (5a) is revoked with it. The owner revokes any device; a coworker revokes their own.

**HTTP auth routes (access-token side).** Both routes carry the same transport rule: plaintext off the machine answers 403 `forbidden` unless the operator allowed an overlay (`wire.allow_plaintext_overlay`).

| Route | Purpose | Status |
|---|---|---|
| `POST /auth/refresh` | Exchanges a live refresh secret for a new access token and refresh secret; any refusal answers 401 `invalid_grant`, reason in the server log only; 503 `unavailable` with no token issuer | BUILT (code merged) |
| `GET /auth/whoami` | Reads the signed-in person from an access token (below) | PROPOSED, built in PR #1145; not merged until the PR lands |
| `POST /auth/signout` | Signs the calling device out: revokes that one device so its refresh secret stops working at once (below) | PROPOSED, drafted on top of the whoami PR |

**Person suspension (PROPOSED, coordinator decision 2026-11-22).** `human.status` is `active`, `suspended` or `removed`. Suspending an active non-owner person (`IPersonSuspension.SuspendAsync`, `Bazaar.Server.Remote`) sets `suspended` and, in one transaction, revokes every device of the person (so their refresh credentials stop working) and every approval key (5a). It is audited (`person.suspended`, plus `device.revoked` with reason `person_suspended` per device), needs the `admin.members` capability (the same as the web panel's members area), and is refused for an owner and for one's own account. A suspended person cannot refresh (`TokenRefreshFailure.PersonNotActive` if a device row were still live) and no device can be issued for them (`TokenIssueFailure.PersonNotActive`, the native handoff), and `/auth/whoami` and admin panel sessions end at once. It is reversible: `UnsuspendAsync` sets `active` again and audits `person.unsuspended`; revoked devices and keys stay revoked, so the person pairs and enrols again. A removed person is never changed by either operation. Surfaces: the TUI Users screen (doc 58); the web panel has no revoke-person call yet.

`GET /auth/whoami` takes `Authorization: Bearer <access token>` and answers 200 `{ "human_id": "<guid>", "display_name": "...", "role": "owner" | "coworker", "device_id": "<guid>" }`. A missing, malformed, expired or badly signed token, a revoked device, and a suspended or removed human all answer the same 401 `{"error":"invalid_token"}`, byte for byte; the reason goes to the server log only and the token is never logged. 403 `forbidden` for plaintext off the machine (as above); 503 `unavailable` when no access-token verifier is registered. It is read-only and writes no audit entry. The token proves signature and expiry only, so the route also reads the `device` and `human` rows: that is what makes revocation and removal immediate here. GET only; `/auth/whoami` needs no change to the method guard in the host.

`POST /auth/signout` takes `Authorization: Bearer <access token>` and no body. It revokes the device named in the token through `ITokenService.RevokeDeviceAsync` (the same revocation path as an owner revoking a device; audited by that path, with the signed-in human as actor) and answers 204. Signing out twice is not an error: a device that is already revoked is left unchanged. Every token refusal answers the same 401 `{"error":"invalid_token"}` as `/auth/whoami`; 403 `forbidden` for plaintext off the machine; 503 `unavailable` when no access-token verifier or token service is registered. It signs out this device only; other devices of the same person stay signed in. The client discards its stored credentials after a 204 or a 401.

**Resuming a device [PROPOSED; the owner chose it on a decision card, 2026-12-10, so the same passkey on the same device signs back in as the existing device and keeps its history and trust].** `POST /auth/signout` records its reason: `device.revoked_reason` is `signout` (migration `remote/0005`, nullable; every other revocation, an owner or coworker revoking a device, person suspension and refresh reuse, leaves it null). When the handoff code's `DeviceId` already exists, `ITokenService.IssueAsync` resumes it instead of refusing, in one transaction, and only when all of these hold: the device belongs to the code's human, the human is active, and the device is either not revoked or revoked with reason `signout`. Resuming retires any live refresh credential of the device, clears `revoked_at` and `revoked_reason` when set, bumps `revision`, inserts a fresh live credential (so the absolute lifetime starts again) and audits `device.resumed`. A device revoked for any other reason stays revoked and the redeem is refused with the generic 401, so a revocation by an owner, by suspension or by reuse detection cannot be undone by the passkey. The device's approval key (5a) is revoked with the device on sign-out as for any revocation and is not resumed: enrolling it again is the section 5b ceremony. **Token revision [PROPOSED; the owner asked to close the window, 2026-12-10].** An access token carries the device's `revision` at issue time (`rev`, integer; a token with none counts as 1, the revision of a new device). Every check that already looks the device up (the HTTP caller middleware, whoami, sign-out, the wire connect, enrolment and registration callers) also refuses a token whose `rev` is lower than the device's current `revision`. Revoke and resume both bump `revision`, so a token issued before a sign-out stays dead after the device resumes; `auth.refresh` and a resume issue tokens at the new revision. Tokens issued before this rule have no `rev` and are accepted only by a device that has never been revoked or resumed, so they lapse within `auth.access_token_minutes`. The claim is a number only, never a person or device label.

**Access token signing key** [PROPOSED]
- **Algorithm and key.** The access token is signed with HMAC-SHA256 under a 256-bit signing key. The key is an install-scope data key: one row in `soul_dek` with scope `access-token` (one live row per scope). It is wrapped by the host KEK (doc 14, envelope encryption). The Identity Service holds it. No other module sees the key; they get only a verifier or an issuer, behind one interface.
- **Token format:** `v1.<kid>.<payload>.<mac>`. `kid` is the `dek_id` of the signing key. `payload` is base64url JSON `{"sub": device id, "hum": human id, "exp": unix seconds}`. `mac` is base64url HMAC-SHA256 over the ASCII text `v1.<kid>.<payload>`.
- **Refusal.** A token is refused if its `kid` is unknown, its `mac` does not verify, `exp` is in the past, or its device is revoked or does not belong to the human in `hum`. These checks replace the HTTP caller check. There is no pairing (section 3).
- **Rotation.** A new key is created every `auth.signing_key_rotation_days` (default 30, install scope) and on demand. The previous key verifies only, until its `retired_at` plus the access token lifetime (`auth.access_token_minutes`) plus 60 s clock skew. Then its wrapped key is cleared (crypto-shred, as `soul_dek` already allows). Issue uses only the live key.
- **Fail closed.** If the KEK cannot unwrap the signing key, no access token is issued (503 unavailable) and none verifies.
- **Custody.** Signing keys are never exported, never written to logs, and never in the Soul export (33). A restore from backup needs the KEK, like every other wrapped key.
- **Open:** asymmetric signing (Ed25519) if a second verifier outside the server is ever needed. Today only the server verifies, so a symmetric key is enough.

WebSocket: credential in the upgrade `Authorization` header, or in the first `hello` frame within 5 s (02). No cookies; `Origin` absent or allow-listed. Membership is re-checked per subscription, not only at connect.

### 5a. Owner approval signing key [PROPOSED]
Doc 14 and doc 28 defer the key class for a signed owner approval to this section. A merge approval (15's `approval.signature`; 21's squash merge; 29's approve card) needs a key that the server can check and that no agent or server process can use.
- **Class `owner-approval`.** One key pair per owner device enrolled for approvals. The private key is generated on the device and never leaves it. The server stores only the public key, device id and human id. The key signs approvals; it never authenticates a session and is not a bearer credential.
- **Storage floor (not a setting).** Hardware-backed where the platform offers it. Android: Keystore, with a fresh biometric prompt per signature (29). Windows and Linux: TPM or platform key store (unverified; spike). A software-only key cannot approve a merge.
- **Algorithm:** ECDSA P-256, chosen for hardware support [PROPOSED; unverified per platform].
- **Signed payload:** approval id, action, `args_hash`, PR head SHA where the action is a merge (a new head invalidates the approval, 29), deciding human id, device id, issued-at, expiry and a server nonce. The server checks signature, key not revoked, nonce unused and expiry before it acts.
- **Timing bounds (implementation detail of the single-use, short-lived intent; `OwnerSignatureOptions`).** The server does not trust the client's `issued-at` and expiry. It refuses a payload whose expiry is not after issued-at or is more than the maximum lifetime after it (default 5 minutes), and one whose issued-at is ahead of the server clock by more than the clock skew (default 60 seconds). Operators may only tighten these: the lifetime ceiling is 15 minutes and the skew ceiling is 60 seconds, and larger values are clamped. Verdicts `InvalidLifetime` and `IssuedInFuture`.
- **Holders:** the owner only in v1 (Q1). A coworker gets an approval key only if the owner delegates a scope (`approval.coworker_scopes`). Agents never hold one.
- **Lifecycle:** enrolment path is open, because section 3 (pairing) is removed (Question 4). It is audited when it exists. Device revocation revokes the key at once. Keystore loss or device reset requires a new enrolment, by the path in Question 4. Rotation means a new enrolment.
- **Data:** `approval_key` (section Data and interfaces). Enrolment, each use and revocation go to `audit_log` (15).


#### 5a.1 Windows approvals (owner decision via coordinator, 2026-11-18)

Status: DECIDED for the Windows head, by the owner's delegation of 2026-11-18. It applies the storage floor above and adds a presence check. Android (doc 29) is unchanged.

- **Key.** The `owner-approval` key on Windows is an ECDSA P-256 key created in the TPM through the Microsoft Platform Crypto Provider. It is non-exportable and has no software fallback for approvals. A device without a usable TPM cannot enrol an approval key, and it cannot approve a merge.
- **Presence.** Each approval signature needs a fresh Windows Hello verification (the platform's user consent verifier). Cancelled, unavailable or failed verification refuses the approval and signs nothing. A signature cannot be produced without presence, and the key is never used for anything else.
- **Refusals are explicit.** No TPM, no Hello, a cancelled prompt and a software-only key each produce a named refusal. None of them falls back to a weaker path.
- **Linux.** See 5a.2.
- **Desktop adapters [PROPOSED, 2026-11-22].** `Bazaar.Client.Approvals.Desktop` adapts the TPM signer and Hello presence to the client approval gate's `IDeviceApprovalSigner` and `IBiometricPrompt` (doc 52, merge button).

#### 5a.2 Linux approvals [PROPOSED, 2026-12-12; the storage-floor spike for Linux; not an owner decision]

Applies the 5a storage floor to the Linux head. The floor says a software-only key never approves, so the Linux key is a TPM 2.0 key, not a file key.

- **Key.** The `owner-approval` key is an ECDSA P-256 signing key made in the TPM with `tpm2-tools` (`tpm2_createprimary`, `tpm2_create` with attributes `fixedtpm|fixedparent|sensitivedataorigin|userwithauth|sign`, `tpm2_evictcontrol` to a persistent handle, `tpm2_readpublic`, `tpm2_sign`). The private half never leaves the TPM. The handle (default `0x81010B2A`, the owner-approval key; operator setting `Bazaar:Client:Approval:TpmHandle` on the client) is a setting only so two keys can coexist; the client never evicts a handle it did not create. The TPM device and TCTI follow `tpm2-tools` (`TPM2TOOLS_TCTI`, default `/dev/tpmrm0`); a user needs access to the device (group `tss`), and the client never uses root. No `tpm2-tools`, no TPM, or no key at the handle is the named refusal `NoTpm`; a key with attributes other than the list above, or one that is not P-256, is `SoftwareKey`. Nothing falls back to a software key, to a file, or to the desktop keyring.
- **Presence.** Linux has no Windows Hello. Each approval needs an explicit confirmation step in the client: a modal that shows the action line and the first 8 hex characters of the content hash (the same text the Windows Hello prompt carries) and two buttons, Approve and Cancel. Escape, closing the window, a timeout (60 seconds) and no UI at all (headless) are Cancelled or Unavailable and sign nothing. The confirmation is a presence check, not an identity factor; a session unlocked by someone else can approve. That weaker presence is why enrolment (5b) of a Linux key must be owner-signed from another enrolled device, and why the merge still needs the server's checks (fresh nonce, bound head, short lifetime). Tightening it (a TPM auth value or PIN entered in the dialog, `tpm2_create -p`) needs no wire change and is open.
- **Wire.** The signature is the 64-byte IEEE P1363 form, same payload and `OwnerSignedPayload.Build` bytes as Windows and Android. The same `IOwnerMergeApprover`, `IOwnerActionGate` and tool-grant gate accept it, so the server cannot tell the platforms apart.
- **Enrolment (not built).** The server accepts an approval key only with hardware attestation (5b step 4) and today only `DeviceClass.Windows` can pass. A Linux TPM attestation (a `tpm2_certify` statement signed by an attestation key chaining to the TPM vendor roots) is a separate server module and is not designed here; until it exists a Linux key cannot be enrolled and the server refuses its approvals, so the Linux client shows the signed merge as ready but the server's refusal is the final word. The provisioner returns an empty attestation, never a faked one.
- **Module.** `Bazaar.DeviceApproval.Linux` (the signer, provisioner and presence adapter, over `IProcessRunner`-style argument lists, no shell, key material and signatures never logged) and `Bazaar.Client.DeviceApproval` (the platform interface and the merge, owner-action and tool-grant compositions both heads share). Tests run against `swtpm` where it is installed and skip otherwise.
- **Built (2026-12-12).** `TpmApprovalSigner` (checks the key's attributes on every use and verifies its own signature against the key's public half before returning it), `TpmApprovalKeyProvisioner` (creates a key only at an empty handle), `ConfirmPresenceVerifier` (60 s timeout reads as cancelled). The Linux head's `LinuxDeviceApprovalPlatform` and `ApprovalConfirmDialog` plug into the shared `MergeSessionResolver.ComposeAsync`, which registers the merge approver, the pull-request pane's owner gate and the tool-grant gate for the signed-in person (the grant gate only when a sender is passed; the Windows head passes none). The head never creates a key; enrolment (5b) owns that. Proof: `tests/Bazaar.Client.Linux.Tests/Approvals/LinuxSigningGateTests.cs` drives the real dialog, a swtpm key and the real approver, then checks the result with the server's own `OwnerSignatureVerifier` (valid once, replay refused, changed head refused). Settings read by the head: `BAZAAR_APPROVAL_TPM_HANDLE` (default `0x81010B2A`, anything that is not `0x` plus eight hex digits is ignored) and `TPM2TOOLS_TCTI`. Not proven: a real hardware TPM, `/dev/tpmrm0` permissions, and the server accepting a Linux key (no Linux attestor, so enrolment still refuses).

### 5b. Owner device enrolment [PROPOSED]

**Status: PROPOSED (coordinator request 2026-11-20; answers Question 4 by its stated default, now designed). Not an owner decision.** Pairing is removed, so a device becomes an owner approval device only through the ceremony below. It enrols two keys in one step: the `owner-approval` key (5a) and the biometric credential (doc 48 section 8.1).

**Who may start it.**
- *First device.* The owner is signed in on the device and types a one-time enrolment code that the server console shows at setup (or `bazaar enrol-code` on the server host prints). The code is 10 characters from a 32-letter alphabet, single use, hashed at rest, valid 15 minutes. It is the second factor: possession of the server console.
- *Further devices.* The owner is signed in on the new device, and an already enrolled owner device signs an owner-signed `device.enrol` approval (5a payload; `args_hash` covers the new device id and the new approval key's SHA-256). That approval needs a fresh biometric assertion from the approving device, like any other high-risk action.
- *No enrolled device left.* The recovery path of doc 48 section 7 applies; this section adds nothing to it.
- A coworker device never enrols an approval key unless the owner delegated a scope (5a, holders).

**The ceremony.**
1. The device asks for an enrolment challenge. The server returns a random 32-byte nonce, valid 5 minutes, single use, bound to the human id and the device id.
2. The device generates the approval key pair in hardware (5a storage floor; 5a.1 on Windows) and a platform credential (doc 48 section 8.1). The credential's WebAuthn challenge is `SHA-256("bazaar.enrol.v1" 0x00 nonce humanId deviceId SHA-256(approval public key SPKI))`, so one signature ties the credential to that exact approval key, device and nonce.
3. The device sends an `EnrolmentRequest`: device id and class, the approval public key (SPKI), the credential id, the attestation object and client data, and the key attestation of the approval key (Android key attestation chain, Windows TPM attestation).
4. The server checks, in order, each fail-closed with a fixed reason code: the nonce is live and unused; the starter proof of the previous paragraph holds; the device id and class match the signed-in device; the approval key is P-256 and its attestation shows hardware backing with biometric required on every use (Android) or a TPM key (Windows); the credential attestation chain verifies and the signed challenge matches; the credential is single-device (backup flags clear). A credential with no attestation, or one whose chain does not verify, enrols as unattested: its factor claims never count, so it cannot approve a high-risk action, and the approval key is refused unless its own hardware attestation held. The approval key and the credential are written in one transaction with the audit row, and the nonce is consumed in the same transaction.
5. Attestation trust roots (Google's key attestation roots, Microsoft TPM roots, FIDO metadata) are operator-updatable data, shipped defaults pinned. A chain that does not end in a trusted root is refused.

**What it records.** `approval_key` (5a) gets the new row. The credential row (doc 48 section 8.1: credential id, public key, attested factors, sign count, device id, human id) is new. Every step of the ceremony, success or refusal, goes to `audit_log` (15) with the reason code and never key material.

**Routes and modules (PROPOSED, 2026-11-22).** `POST /enrol/challenge` (no body) answers the nonce; `POST /enrol/complete` takes the `EnrolmentRequest` as JSON with base64 binary fields (`Bazaar.Contracts.Enrolment`) and answers one fixed reason code. Both need a bearer access token of the owner. The human id and the device id come from the token and never from the body: the body repeats the device id only so a mismatch is refused (reason `device_mismatch`, audited) before the ceremony runs. A non-owner token answers 403, a token without a device id answers 403, and a missing or bad token answers 401. Reasons are the verdict names in snake_case; `already_enrolled` answers 409, a malformed body 400, an oversized body 413, any other refusal 403. Server: `Bazaar.Server.DeviceEnrolment.Http` maps the routes over `IDeviceEnrolment`. Client: `Bazaar.Client.DeviceEnrolment` (`DeviceEnrolmentClient`) drives the device side through `IApprovalKeyProvisioner` (`Bazaar.DeviceApproval.*`; the Windows one creates the TPM key), `IPlatformCredentialCreator` and `IEnrolmentStarterSource`, and posts nothing unless the key, the credential and the starter all exist. Both sides compute the credential challenge with one shared function (`EnrolmentChallengeFormula`).

**Strict default.** The shipped attestors (`RefusingApprovalKeyAttestor`, `RefusingCredentialAttestor`) refuse every enrolment, so an attestation that cannot be verified is never trusted. A host registers the real per-platform attestor before `AddBazaarDeviceEnrolment`. The tests use named fakes and never register them in a host.

**Per-approval presence on Windows (PROPOSED, 2026-11-22; the owner has not decided biometric-only).** Windows Hello's standard behaviour is accepted for the per-approval presence check (5a.1): a Hello PIN passes as well as a face or fingerprint check, because the platform's user consent verifier does not distinguish them. This is the default because it is what Hello does; tightening to biometric-only later is a change in the presence verifier and, for the credential, in the attested-factor policy of doc 48 section 8.1, and needs no change to this ceremony.

**Not built yet (each behind an interface, none invented here).** The Android key attestation chain verifier, the Windows TPM attestation (format and verifier are PROPOSED below, not verified on hardware), the WebAuthn attestation trust roots (the registration verifier is built, below), the Windows WebAuthn credential creator, and how an approval from an enrolled device travels to a new device (`IEnrolmentStarterSource`). A software approval key is never accepted (5a, 5a.1); the Windows attestor is the one below, and every other device class stays refusing. The Postgres `IEnrolmentStore` is built (next paragraph).

**Postgres store and tables (PROPOSED, 2026-11-22).** `Bazaar.Server.DeviceEnrolment.Postgres` (`PostgresEnrolmentStore`, `AddBazaarDeviceEnrolmentPostgres`, TryAdd) is the only writer of the enrolment rows that `PostgresOwnerKeyRegistry` reads. Its migration is `device_enrolment/0001` (embedded in the module, namespace `device_enrolment`, depends on `remote` and on `audit_log`, common 0004). Tables: `enrolment_challenge` (`nonce` 32 bytes primary key, `human_id`, `device_id`, `expires_at`, `spent_at`), `enrolment_code` (`code_hash` 32 bytes primary key, `human_id`, `expires_at`, `spent_at`; the code itself is never stored), and `biometric_credential` (`credential_id` primary key, `human_id`, `device_id`, `public_key` SPKI, `sign_count`, `attested_factors` text array limited to the doc 48 section 8.1 factor names, `created_at`, `revoked_at`; a partial unique index allows one live row per device). `approval_key` (5a) is written by the same transaction: id, human id, device id, SPKI, `created_at` = the ceremony time. `CommitAsync` is one transaction under a per-device advisory lock: it checks the device row (human, class, not revoked), spends the nonce (unspent, unexpired, bound to this human and device), spends the console code when given (unspent, unexpired, this human), refuses when the device already holds a live approval key or credential, inserts the key and the credential, and appends the `approval_key.enrolled` row to the `audit_log` chain (ids only). Any refusal rolls everything back, so a failed attempt spends neither the nonce nor the code. Expiry is judged on the caller's clock. A credential id already held by another device answers `AlreadyEnrolled` (no throw). Not in this slice: the refusal audit (`IEnrolmentAudit`), purging expired challenge and code rows, and a Postgres `IBiometricCredentialStore` over `biometric_credential`.

**Console code and credential attestor (PROPOSED, 2026-12-07).** `Bazaar.Server.Host enrol-code` (a thin caller of `IEnrolCodeService`, `Bazaar.Server.DeviceEnrolment.Postgres.EnrolCodeCommand`) prints the first-device code once. It needs no ceremony verifiers. It refuses (exit 1, no code) when there is no active owner or an owner device already holds a live approval key, audits `enrolment_code.issued` (ids and expiry, never the code), and uses the 15-minute single-use lifetime above. It does not create a device row: the owner is signed in on the device first (`/auth/handoff` issues the device), as this section says. Module `Bazaar.Server.DeviceEnrolment.WebAuthn` (`device-enrolment-webauthn`, depends on `device-enrolment` and `sign-in-webauthn`) replaces `RefusingCredentialAttestor` when `signin:rpId` and the origins are set: attestation `none`, ES256, user presence and verification, rp-id hash, allowed origin, the enrolment challenge, credential id equal to the raw id. Both backup flags clear makes it single-device. It always enrols the credential unattested, so its factor claims never count.

**Windows TPM approval-key attestation (PROPOSED, 2026-12-07; owner: "whatever's the better call", pending confirmation; not verified on hardware).** The `ApprovalKeyAttestation` list of a Windows device is the W3C WebAuthn `tpm` statement layout, in this order: `[0]` certInfo (TPMS_ATTEST, certify), `[1]` pubArea (TPMT_PUBLIC of the approval key), `[2]` signature by the attestation identity key (AIK), `[3]` the AIK certificate (DER), `[4..]` intermediate certificates (DER). Module `Bazaar.Server.DeviceEnrolment.Tpm` (`device-enrolment-tpm`) checks, in order, each fail-closed: pubArea is an ECC P-256 signing key whose point equals the approval SPKI, with `fixedTPM`, `fixedParent`, `sensitiveDataOrigin` and `sign` set; certInfo has magic `0xFF544347`, type certify, `extraData` = SHA-256 of the approval SPKI (the nonce and device binding already sit in the credential challenge, 5b step 2), and an attested name equal to the name algorithm and hash of pubArea; the signature verifies over certInfo with the AIK public key (RSASSA-PKCS1 SHA-256 or ECDSA SHA-256); the AIK certificate is not a CA, carries the AIK EKU `2.23.133.8.3`, and chains to a trusted root at the server clock, with no revocation fetch. Only `DeviceClass.Windows` can pass; other classes are refused. Trust roots (TPM manufacturer and Microsoft roots) are operator data in the directory `Bazaar:DeviceEnrolment:Tpm:TrustRootsDirectory` (PEM or DER files). The module ships **no** roots, so with the directory unset or empty every attestation is refused. `UserAuthPerUse` is reported false: Windows presence is enforced by the Hello check at signing time (5a.1), not by the key. Open: confirm the blob a real Windows Platform Crypto Provider produces maps to this list, and pin the default roots (spike on the owner's PC).

**One-time console code (PROPOSED, 2026-12-09).** The console code starts the owner's first device only. `CommitAsync` refuses a code redemption, under a per-human advisory lock and with nothing spent, once the human holds any live `approval_key`, so a second code cannot enrol a second device; further devices use the owner-signed `device.enrol` approval. A revoked device also reads as revoked on its biometric credential (the credential store joins `device`), without a write into the remote tables.

**Lifecycle.** Revoking a device revokes both keys at once (5). Re-enrolment after a suspected clone, Keystore loss or device reset runs this ceremony again with a new device row; the old credential stays revoked. A device can hold one live pair; a second enrolment on the same device id is refused until the first is revoked.

**Open inside this proposal.** The shape of the console code command and its screen is left to the server install design (doc 37). What a client does when it has no hardware attestation at all is decided by section 8: it stays read-only for high-risk actions.

### 6. Roles and permissions [PROPOSED]
Principals: `owner` (one per instance in v1), `coworker` (human, senior), `agent`, `service` (SDK/system). ASP.NET policy-based authorization over a Postgres membership table; no OpenFGA in v1.

| Capability | owner | coworker | agent |
|---|---|---|---|
| Members, devices, privacy settings, backups | yes | no | no |
| Read any GC/DM | yes (audited on DMs) | as member or by grant | as member |
| Create GC, invite | yes | yes | per policy |
| Give human approval (15) | yes | only scopes the owner delegates | never |
| Write audit/log | no | no | no |

Per-GC: `gc_member` (01) decides reads and writes; owner read-all is a server rule, not a row. DM access request (01): the requester files a `gc_access_request` and a `system` event in the GC log; both DM members and the owner are notified; the owner may approve alone; access is read-forward from the grant `seq`; the grant is visible to both members. An agent's request or approval is never honoured as human consent.

The owner's merge approval is a signed human approval (15), signed by the key in section 5a. The GitHub credential that performs the merge is held by 14 (a dedicated owner GitHub App or the owner's linked credential, chosen in setup; DECISIONS-LOG round 12, C25).

### 7. Rate limiting [PROPOSED]
ASP.NET rate limiter, separate buckets for `/ws`, `/signin`, `/status`. Shared values (socket frames, sockets per device) belong in 15's quota table (C36). This doc's own sign-in limits are the `signin.*` settings above; their starting values are unsourced draft values. Socket starting values (20 frames/s, 1 MiB per socket, 4 sockets per device) move to 15. Breaches are audited.

### 8. Audit
Hash-chained audit log `audit_log`, owned by 15 (`IAuditLog`). Events: revocation, refresh reuse, sign-in, role change, DM access request/grant/deny, owner DM read, export, erasure.

### 9. Privacy settings model [PROPOSED]
One `privacy_settings` record per instance; one-person defaults, stricter profile when a second human joins.
- **Controller:** the operator (person or company); the Bazaar project receives no instance data and is not a processor (needs counsel). A privacy contact is named in settings.
- **Data inventory:** a registry of fields that can hold personal data (identity, device, GC content, mail, memory/Vault, audit, gateway logs, backups) with purpose, retention and erasure method; a test checks it against the schema.
- **Consent and notice:** a joining coworker sees what is recorded, that the owner can read DMs and that agents process messages; acceptance is audited. Optional items get per-item, withdrawable consent.
- **Retention:** per category; GC entries are kept by default.
- **Export:** per-person job (JSON + attachments) via 33.
- **Erasure hook:** `IErasureParticipant` per subsystem.
- **Profiles:** `privacy.profile` (`personal`, `company-global`) and `privacy.overlays` for EU/UK, California, Philippines (content needs counsel).

**Implementation notes (PROPOSED, owner pending).** Module `Bazaar.Server.Privacy` (with `.Abstractions`) registers `privacy.profile` and `privacy.overlays` with the table defaults and refuses values outside the documented sets; every change is held for owner approval (Tier 2). Presets are code constants (`PrivacyPresets`): each overlay lists only the doc's "For counsel" topics, and no legal wording ships. `IJoinNoticeService.HumanJoinedAsync` takes the active human count after a join (owner included). From the second human on it audits `privacy.join_notice_issued` (notice id, text version and hash, profile and overlays in force, and a review flag when the profile is still `personal`); the first human gets nothing. `RecordConsentAsync` audits `privacy.consent_recorded` per item, and `accepted: false` is a withdrawal. The notice text is a neutral placeholder, **counsel text OPEN**. The service never changes the profile itself. Nothing yet calls `HumanJoinedAsync`: the instance has no code path that creates a coworker `human` row (only the owner row exists), so whichever module adds that path calls the service. Open: the human-join event owner and counsel wording.

**GC-log erasure [DECIDED mechanism, C01, 2026-10-25; legal sufficiency OPEN].** Personal fields are per-person encrypted payloads from day 1; erasure destroys the key and appends a tombstone; structure, timestamps and authorship stay. The first migration (04) carries the key table and encryptable fields. Still open: (a) backups keep old keys until expiry, so backup retention must equal the erasure window (33); (b) third-party names in agent text are hard to attribute; (c) whether the remainder is still personal data and whether key destruction counts as erasure (no court decision found; counsel).

**For counsel (research, not advice):** EU/UK lawful basis for employer reading of DMs, Article 17(3) exceptions, controller/processor roles with model providers, transfers to US gateways; California employee data scope and notices; Philippines Data Privacy Act ss. 4 and 6, NPC registration and breach duties; Tailscale and Cloudflare commercial terms.

## Data and interfaces
Tables owned here (C16). `gc_member`, `gc_access_request` and the GC log are owned by 01; `audit_log` by 15.
```sql
human(id, display_name, role, status)
device(id, human_id, label, class, refresh_hash, revision, revoked_at)
webauthn_credential  -- the single passkey table; columns are set by the WebAuthn module (section 4 above)
recovery_code(id, human_id, hash, used_at)
privacy_settings(instance_id, profile, overlays jsonb, contact, retention jsonb)
privacy_request(id, subject_ref, kind, status, due_at, completed_at)
approval_key(id, human_id, device_id, public_key, alg, created_at, revoked_at)
crash_install(install_id, device_id, shared, registered_at)  -- owned by the diagnostics module (doc 43 section 12.1) [DECIDED]
```
```csharp
interface ITokenService { Task<TokenPair> RefreshAsync(string refresh, DeviceInfo d); Task RevokeDeviceAsync(Guid deviceId, PrincipalRef by); }
interface IAuthorizer { ValueTask<bool> CanAsync(PrincipalRef p, string action, ResourceRef r); }
interface IErasureParticipant { Task<ErasurePlan> PlanAsync(PersonRef p); Task ExecuteAsync(ErasurePlan plan); }
```

### Settings
Registered in doc 03's settings registry and surfaced in the setup wizard or advanced settings (docs 27, 32). Every change is audited (15). "Yes" means the change needs owner approval through 15's flow. Shipped floors that are not settings: the sign-in page shows no content; approval keys are never software-only; agents never approve.

| Key | Type | Default | Scope | Who may change | Change needs approval? |
|---|---|---|---|---|---|
| `auth.access_token_minutes` | int | 15 | install | owner | no |
| `auth.refresh_sliding_days` | int | 30 | install | owner | yes, if lengthened |
| `auth.refresh_absolute_days` | int | 90 | install | owner | yes, if lengthened |
| `auth.signing_key_rotation_days` | int | 30 | install | owner | yes, if lengthened [PROPOSED] |
| `approval.coworker_scopes` | list | empty (no coworker approvals) | install | owner | yes |
| `signin.enabled` | bool | false | install | owner | yes, when enabled |
| `signin.bind_address` | string | unset (required when enabled) | install | owner | yes |
| `signin.attempts_per_ip_10min` | int | 10 | install | owner | yes, if raised |
| `signin.handoff_ttl_seconds` | int | 60 | install | owner | yes, if raised |
| `tls.certificate_source` | enum: `pem`, `acme`, `overlay` | `pem` | install | owner | no |
| `recovery.printed_codes_enabled` | bool | true | install | owner | no |
| `privacy.profile` | enum: `personal`, `company-global` | `personal` | install | owner | yes; needs counsel |
| `privacy.overlays` | list: `eu-uk`, `california`, `philippines` | all three | install | owner | yes; needs counsel |
| `privacy.owner_dm_read_marker` | bool | true | install | owner | yes, if turned off; needs counsel |
| `compliance.dsr.due_days` | int, 1 to 365 | 30 | install | owner | yes, if lengthened past 30; needs counsel [PROPOSED] |
| `compliance.reports.overlay_dir` | string (path) | empty (no overlays) | install | owner | no [PROPOSED] |
| `compliance.export.output_dir` | string (path) | empty (exports refused) | install | owner | no [PROPOSED] |

## Behaviour and edge cases
- Lost device: revoke from another device, or from the host CLI. The CLI does not issue a new bootstrap code once the owner exists.
- Revoked coworker: devices close; they keep what they saw (01).
- Privacy requests carry a due date; missed ones notify the owner.
- Push wake-ups carry no content and no ids; the device fetches over the authenticated connection (02, 29).
- Public ingress: GitHub and mail are polled (21, 22); no port is opened for them by default.

## Testing
Real Postgres, fake clock, in-memory WebSocket host, Avalonia.Headless for the Approvals panel. Cases: refresh reuse revokes device; revoked socket closes 4403; header and first-frame auth; rate caps; DM unreadable until granted; owner DM read audited; agent cannot approve; sign-in page exposes exactly three routes; sign-in page snapshot has no forbidden content; handoff single use; inventory matches schema; erasure plan on fake participants, including key destruction and tombstone. Owner approval key: signature verifies; wrong device, revoked key, reused nonce, expired approval and a changed PR head are each rejected; a software-only key is refused for merge; the Android path requires a fresh biometric prompt (fake Keystore).

## Work packages
1. Schema and migrations (needs 04).
2. `TokenService` with rotation and reuse detection.
3. Bootstrap console code for the owner's first start (no pairing service; owner 2026-11-16).
4. `IConnectionAuthenticator` implementation (needs 2, 02).
5. `IAuthorizer` over `gc_member`; DM access-request flow (needs 01).
6. Rate-limiter configuration (shared values from 15).
7. Approvals panel in Client.Core (needs 27, and Question 4 for how it is reached).
8. Sign-in page, passkeys, handoff, recovery codes (needs 2; scope decided, route details to spike).
9. `ICertificateProvider`, TLS and network setup guide.
10. Audit integration (needs 15).
11. Privacy settings, data-inventory registry, export job (needs 33).
12. Erasure participants and the per-person key table in the first migration (needs 04; legal sufficiency with counsel).
13. Owner approval key enrolment, `approval_key` table and signature verification (needs 15 package 3, and Question 4; section 5a).

## Conflicts
- The CLAUDE.md "No web client" line that this item flagged (C42) was removed on 2026-11-17 (DECISIONS-LOG round 26). The sign-in scope itself is decided.
- Cloudflare Tunnel puts a third party in the TLS path against the self-hosted posture. Remains as an operator option only (C30).
- Tailscale Personal terms vs a company instance (needs counsel).
- Append-only log vs erasure rights: the mechanism is decided (C01), but backup retention (33) and legal sufficiency remain open.
- Owner reads all DMs vs coworkers' expectations and employer-monitoring law (`privacy.owner_dm_read_marker`, `privacy.overlays`; needs counsel).
- For 02 (C15): its HTTP surface must list `/signin`, `/signin/register`, `/signin/recover`, `/auth/handoff` (no `/pair/*`, owner 2026-11-16), and its "socket is the only channel" line must go.
- For 01 (C09): the `gc_access_request` and `system` event for DM access must exist in its log model.
- For 33 (C01): backup retention must equal the erasure window; its "until every snapshot expires" wording must follow.
- Section 3 is removed (no pairing, owner 2026-11-16). The decided sign-in scope still lists a `/signin/register` route as "pairing approval". Its meaning is open (Question 3).

## Questions for the owner
1. Is the owner the only human approver in v1 (one owner per instance)? Default: yes. Changing this changes the principal model (section 6) and the approval key holders (5a).
2. May the other DM member approve an access request alone? Default: no; the owner approves, and the other member is notified and can object (matches 01 Q4). This touches the owner-reads-all DM rule.
3. The decided sign-in scope has three routes, one of them "pairing approval" (`/signin/register`). With device pairing removed (owner 2026-11-16), should that route be passkey enrolment for an already signed-in owner, with no approval step? Default: yes, and the scope wording changes with it. This changes a DECIDED item (C42), so it needs the owner's word.
4. How is the owner approval key (5a) enrolled, and how is a new client sign-in approved, now that pairing is removed? Options: during owner sign-in on the device, with a second factor; or only at the server console. Default until decided: owner sign-in plus second factor on the device. Designed in section 5b (PROPOSED): a console enrolment code for the first device, an owner-signed approval from an enrolled device for further ones.
5. **Answered by the owner on a decision card, 2026-12-10 (recorded here as PROPOSED until the owner confirms the wording):** after sign-out the same passkey on the same device signs back in as the existing device, keeping its history and trust. See "Resuming a device" in section 5. The earlier built default (refuse the second redeem) is replaced.
6. Recovery-code sign-in (section 4, PROPOSED). May the owner confirm (a) that a recovery code alone yields only a restricted credential until a biometric step on the new device (doc 48 section 8), (b) 10 codes of 16 characters, native audience only, (c) the five-attempt, 15-minute lockout, and (d) that a human other than the owner may hold recovery codes? Default: as written in section 4. Until answered, `/signin/recover` stays 501.

MOVED TO SETTINGS: auth.access_token_minutes, auth.refresh_sliding_days, auth.refresh_absolute_days, approval.coworker_scopes, tls.certificate_source, recovery.printed_codes_enabled, privacy.overlays, privacy.owner_dm_read_marker (DECISIONS-LOG round 13)

ANSWERED: The sign-in page exception is approved with the three-route scope (sign-in, pairing approval, recovery), off by default, showing no content (DECISIONS-LOG round 11, C42).
ANSWERED: GC-log erasure uses per-person encrypted personal fields from day 1, with key destruction and a tombstone; the legal position goes to counsel (DECISIONS-LOG round 2, C01).

### Crash install binding [DECIDED, owner card 2026-11-19]
A crash report carries a random `install_id` (doc 43), which is not a device id and is not hardware-derived. The server binds it to the authenticated device on the first `crash.submit` that carries it (`crash_install`, owned by the diagnostics module). Later submissions of that install id from another device are refused. A device may hold several install ids over time (reinstalls), so one device maps to many installs. The owner of an install is the `human_id` of its device, and a person's installs are those of all their devices, including revoked ones (erasure reaches them). An install bound with `shared = true` has no owner and its reports are sealed under the company key (doc 43 section 11.3). The Identity thread does not own this table; it only supplies the authenticated device id.
