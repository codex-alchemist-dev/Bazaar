# Spike S-CONFINED: confined Windows command runner (dedicated user, write-restricted token, SID-keyed WFP filter, fail-closed self-probe)

Branch: `spike/S-CONFINED` (code in `spikes/S-CONFINED`; only this record reaches main). Design source: `docs/design/48-gap-decisions-security-identity.md` section 2.1 "Command runner profile and WFP alternative (PROPOSED)" and `docs/design/17-coding-agent-harness.md` "Confined runner (PROPOSED)". The idea follows Anthropic's published sandbox-runtime Windows design (Apache-2.0); no code was copied.

Docs section this spike informs: doc 48 section 2.1 (Command runner profile, Enforcement-completeness report) and doc 17 (Confined runner, `Bazaar.Server.Verification.Confined`).

## Question
Can a Windows runner start a build command as a dedicated local user with a write-restricted token, confine its network with a Windows Filtering Platform (WFP) filter keyed on that user's SID (loopback to one host proxy port only), and refuse to start unless real probes prove both properties (fail closed)? What are the limits (SMB, WSL, Schannel TLS, others)?

## Pass criteria (fixed before the first run)
Run on the owner's PC, under `V:\git`, loopback only. Each run must satisfy all of:
- P1 A write by the confined process outside its work directory fails, and the same write by the same user with a plain token succeeds (positive control, so the probe can fail).
- P2 A write inside the work directory succeeds.
- P3 A TCP connect to 127.0.0.1 on the allowed proxy port succeeds; a connect to another loopback port, to `::1`, and to an external address is refused by the filter (WSAEACCES 10013, which tells a filter block from a closed port); `listen` is refused.
- P4 With either control sabotaged (filter not installed, token not restricted) the self-probe reports `Tested = false` and no run would start.
- P5 The limits named by the owner (SMB, WSL, Schannel TLS) are measured or, where not measurable, stated as not measured.

Fail consequence: the alternative stays PROPOSED only and the AppContainer provider (no network) stays the single Windows provider, with package restore through a host-side cache.

## Time-box
2 d (hard stop). Used well under it.

## Method
Prototype `spikes/S-CONFINED` (throwaway console project, standalone like S12; the production module `Bazaar.Server.Verification.Confined` is separate work and is not started here). Run elevated with Windows `sudo`.

- `LocalUser`: creates a dedicated local user with `NetUserAdd` (member of Users only, random password), deletes it at the end of every run.
- `WfpSession`: opens a dynamic WFP session (`FWPM_SESSION_FLAG_DYNAMIC`, so every filter disappears when the handle closes or the runner dies) and adds five filters on one sublayer, all conditioned on `FWPM_CONDITION_ALE_USER_ID` matching the user SID: block connect v4, block connect v6, block listen v4, block listen v6 (weight 1), and permit connect to 127.0.0.1 and one port (weight 10).
- `Launcher`: `LogonUserW` (interactive), a kill-on-close job object (active process 32, 1 GB per process, UI restrictions, die-on-unhandled-exception), a private window station and desktop whose DACL names only the user, the restricting SIDs and SYSTEM, and `CreateProcessWithTokenW`.
- `Stub`: the process started from the plain token. It sets `SEM_FAILCRITICALERRORS | SEM_NOGPFAULTERRORBOX`, derives a write-restricted token (`CreateRestrictedToken`, `WRITE_RESTRICTED | DISABLE_MAX_PRIVILEGE`) from its own token and starts the real child with `CreateProcessAsUser`. Deriving from the caller's own token needs no `SeAssignPrimaryTokenPrivilege`.
- Restricting SIDs: a per-run SID that is the only one granted on the work directory, plus Everyone, Users, Authenticated Users, SYSTEM and the logon-session SID.
- `Child` probe battery (runs inside the confined process): the P1 to P3 probes plus UDP send, DNS lookup, Schannel TLS to the allowed port, SMB read and write, `wsl.exe -l -q` and `wsl.exe --exec true`.
- Self-probe (`SelfProbe.Run`): runs the battery twice, confined and as a control (same user, plain token, filters still on), and sets `Tested` only when every required property is proved and the controls prove the probes can fail. The host also connects to the "blocked" port itself, so a refusal is the filter and not a dead listener.
- Environment: Windows 11 Pro build 26300, .NET SDK 11.0.100, owner's PC, user logged in interactively. Raw output is in `spikes/S-CONFINED/results/` (machine SID, host name and logon SID are redacted).

## Runs
Three runs (`results/selftest-run1.txt` to `-run3.txt`), then two sabotage runs and one SMB run.

| Run | Measure | Value |
|---|---|---|
| 1 | Self-probe | `Tested = True`; P1, P2, P3 as required; TLS in confined token fails |
| 2 | Self-probe | `Tested = True`, same probe table |
| 3 | Self-probe | `Tested = True`, same probe table |
| sabotage nofilter | filters not installed | `Tested = False`: three connects not refused, listen allowed |
| sabotage norestrict | plain token instead of restricted | `Tested = False`: token not restricted, write outside succeeded |
| SMB | loopback share `\\127.0.0.1\bzrspike` | see Limits |

Median and spread: the property outcomes were identical in all three runs (pass/fail results, not timings, so there is no spread to report).

## Result
**pass.** All five criteria met on the owner's PC. A dedicated user with a write-restricted token and a SID-keyed WFP filter confines writes and the network as designed, and the start-up self-probe fails closed: with either control removed the result is `Tested = false` and nothing would start. The confined process reaches only 127.0.0.1 on the one allowed port. The same write succeeds for the plain token and fails for the restricted one (`UnauthorizedAccessException`), and every blocked connect returns WSAEACCES 10013, so the refusals are the filter and not unreachable hosts. The filter applies equally to the restricted and the plain token, since it matches the user SID. Cleanup was checked after the runs: no `bzrconf*` user, no share, no leftover process, no WFP filter named for the spike.

## Limits found
1. **Schannel TLS fails in the write-restricted token (confirmed).** The same .NET `SslStream` handshake to the allowed loopback port succeeds with the plain token (TLS 1.3, `TLS_AES_256_GCM_SHA384`) and fails with the write-restricted token with `0x8009030E` (`SEC_E_NO_CREDENTIALS`, "No credentials are available in the security package"). So .NET `HttpClient`, NuGet, winget and similar clients cannot do HTTPS inside this token. Package restore must go through a host-side cache or a host proxy that terminates TLS outside the sandbox (an HTTP proxy for `CONNECT` does not help, because the TLS client in the child is the part that fails).
2. **SMB is not confined by the filter.** With the filter on, the plain-token process read and wrote a file over a loopback SMB share (`\\127.0.0.1\bzrspike`) while every TCP connect from the same process was refused, because the SMB redirector connects from kernel context and not as the user. The write-restricted token was denied on both the read and the write, but that is a side effect of the restricted token not authenticating over the network, not a property of the WFP filter, and it was not measured against a remote server (that would leave the machine). Treat SMB as unconfined and rely on the token and on not mounting shares for the user.
3. **WSL: not measured as an escape.** The dedicated user has no WSL distribution, so `wsl.exe -l -q` and `wsl.exe --exec true` both fail with `Wsl/E_ACCESSDENIED` for the confined and the control token. `wsl.exe` itself starts. A distribution registered for the dedicated user would run in a VM whose network stack is outside the ALE layers the filter uses, so the filter would not confine it; this is reasoned, not measured, and I did not install a distribution or touch the owner's WSL (no `wsl --shutdown`). The runner should refuse to start where the dedicated user has a WSL registration, and the dedicated user must never get one.
4. **Restricting SIDs trade strength for start-up.** With only the per-run SID as restricting SID, `cmd.exe` and `dotnet.exe` die at start with `0xC0000142` (`STATUS_DLL_INIT_FAILED`). Starting needs the restricting list to include Everyone, Users, Authenticated Users, SYSTEM and the logon-session SID. The effect: the write restriction only blocks writes to objects where the user has write access through a path that none of those SIDs share. In the probe the canary directory carried an ACL naming only the user, and the write was blocked. A directory whose ACL grants Users or Authenticated Users write (for example a drive root with inherited Authenticated Users modify) stays writable. The runner must treat "no group-writable directory reachable by the dedicated user" as a precondition and the self-probe should probe a canary with a group ACE as well.
5. **Reads are not restricted.** A write-restricted token restricts writes only. The confined process read the canary file. Read confinement needs ACL hygiene or the AppContainer provider.
6. **Error dialogs (found during this spike).** The first launches of the restricted child failed with `0xC0000142` and the default error mode raised "dotnet.exe - Application Error" dialogs on the owner's screen. Cause: the child was created by the Secondary Logon service (`CreateProcessWithTokenW`), so it did not inherit the caller's error mode. Fix in the prototype: the plain-token stub sets `SEM_FAILCRITICALERRORS | SEM_NOGPFAULTERRORBOX` and then creates the restricted child, which inherits it; the host process also sets it, and the job uses die-on-unhandled-exception. A failed start is now a silent exit code. A production runner must set the error mode before any launch that can fail at load time, and a start that has not been proved quiet must not be tried on an interactive desktop.
7. **Other facts the runner design must absorb.**
   - A child started with no standard handles died in .NET startup (`0xE0434352`) under the restricted token; starting it through `cmd.exe /c ... > file 2>&1` (valid stdio) works. Use real stdio handles.
   - `CreateProcessWithTokenW` has a 1,024-character command-line limit; pass long arguments in a file.
   - DNS: the confined process got `HostNotFound` (11001) for an external name. Name resolution goes through the DNS Client service on the process's behalf, so the lookup is not blocked by the filter and a query can leave the machine. Whether the query reached the network was not captured; treat DNS as an exfiltration channel.
   - UDP: a connected UDP send returns success whether or not the filter drops the datagram, so the UDP probe proved nothing. A UDP probe needs a receiver on the allowed side.
   - IPv6 loopback and external addresses are blocked (10013). `listen` is blocked, so a build tool that starts a local TCP server inside the sandbox will fail; named pipes are not blocked.
   - Privilege needs: creating the user and installing the filter need an elevated caller (the service account may lack both: installer step, owner approval). `CreateProcessWithTokenW` needs `SeImpersonatePrivilege` and the Secondary Logon service. A dynamic WFP session ties the filters to the runner's handle, so a runner crash removes the filters; the job's kill-on-close removes the child at the same moment, so there is no window with a live child and no filter.
   - The private window station and desktop is required (the plain default desktop denied the new user at init), and its DACL must name the restricting SIDs as well.
8. **Not measured:** AF_HYPERV sockets, named-pipe reach to other local services, anonymous-token impersonation paths, a remote SMB server, and any run with the real build toolchain (`dotnet build`). This spike did not test a build.

## Consequence
- **DECISIONS-LOG (for the main session to write; not written here):** S-CONFINED passes. Doc 48 section 2.1 "Command runner profile and WFP alternative" can be marked RESEARCHED by this spike, still PROPOSED for adoption (owner pending). Limits 1 to 5 above belong in the enforcement-completeness report: network `Full` for TCP connect and listen, `Partial` for DNS, UDP unmeasured, SMB `None`, file write `Partial` (depends on ACL hygiene), file read `None`, token `Partial`.
- **Doc 17 / doc 48 text to add (docs PR before the module):** the Schannel limit stands, restore goes through a host-side package cache or a TLS-terminating host proxy; the runner refuses to start for a dedicated user with a WSL registration or any reachable group-writable directory; the self-probe set above (including the positive controls) is the definition of `Tested`.
- **Open question for the owner:** the installer step that creates the dedicated user and installs the WFP session needs administrator rights and `SeImpersonatePrivilege`; which service account the runner runs as is the owner's call. The prototype was run elevated.
- **Next work:** the production module `Bazaar.Server.Verification.Confined` implements `IProcessRunner` over this design behind `ISandboxConfinementProvider`, with the stub launch path, the error-mode rule and the probe set. A run of a real `dotnet build` through the cache path is the next spike question.
