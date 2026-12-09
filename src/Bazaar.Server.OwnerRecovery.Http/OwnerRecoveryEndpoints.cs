using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using System.Text.RegularExpressions;
using Bazaar.Approvals;
using Bazaar.Server.Biometric;
using Bazaar.Server.Components.Backup.Recovery;
using Bazaar.Server.DeviceEnrolment;
using Bazaar.Server.Wire.Connection;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Bazaar.Server.OwnerRecovery.Http;

/// <summary>
/// The owner-recovery routes (doc 48 sections 7 and 7a). Two kinds. The owner routes (<c>cancel</c>, <c>case</c>) take the owner's bearer
/// token like the enrolment routes; cancel also needs the device's signed approval and its biometric assertion (doc 48 section 8), the
/// same two checks the enrolment starter makes. The quorum routes (<c>challenge</c>, <c>initiate</c>, <c>assert</c>, <c>complete</c>)
/// are not bearer routes, since the owner has lost the devices: a backup owner is authenticated by a FIDO2 hardware-key assertion with
/// user verification over the per-case nonce. Those routes are rate limited per address and per member, and answer the same shape for
/// known and unknown members. No reply carries a nonce, key or share; the one-time enrolment code is returned once and never logged.
/// </summary>
public static partial class OwnerRecoveryEndpoints
{
    private const int _maxBodyBytes = 16 * 1024;
    private const int _maxAssertionChars = 12_000;
    private const string _ownerKind = "owner";
    private const string _refused = "refused";
    private const int _maxRetries = 3;

    [GeneratedRegex(@"^[A-Za-z0-9._:@-]{1,128}\z", RegexOptions.CultureInvariant)]
    private static partial Regex MemberIdRegex();

    [GeneratedRegex(@"^[A-Za-z0-9-]{1,64}\z", RegexOptions.CultureInvariant)]
    private static partial Regex CaseIdRegex();

    /// <summary>Maps the eight routes. Every service is looked up per request, so a missing one answers 503.</summary>
    public static IEndpointRouteBuilder MapBazaarOwnerRecoveryRoutes(this IEndpointRouteBuilder routes)
    {
        ArgumentNullException.ThrowIfNull(routes);
        routes.MapPost(OwnerRecoveryRoutes.Challenge, Quorum(ChallengeAsync));
        routes.MapPost(OwnerRecoveryRoutes.Initiate, Quorum(InitiateAsync));
        routes.MapPost(OwnerRecoveryRoutes.Assert, Quorum(AssertAsync));
        routes.MapPost(OwnerRecoveryRoutes.Complete, Quorum(CompleteAsync));
        routes.MapPost(OwnerRecoveryRoutes.Cancel, Owner(CancelAsync));
        routes.MapGet(OwnerRecoveryRoutes.Case, Owner(CaseAsync));
        routes.MapPost(OwnerRecoveryRoutes.Members, Owner(MemberAsync));
        routes.MapPost(OwnerRecoveryRoutes.Setup, Owner(SetupAsync));
        return routes;
    }

    // RequestDelegates keep the routes free of reflection (the project is AOT compatible).
    private static RequestDelegate Quorum(Func<HttpContext, QuorumDeps, Task<IResult>> run) =>
        async http => await (await GuardQuorumAsync(http, run).ConfigureAwait(false)).ExecuteAsync(http).ConfigureAwait(false);

    private static RequestDelegate Owner(Func<HttpContext, OwnerDeps, Caller, Task<IResult>> run) =>
        async http => await (await GuardOwnerAsync(http, run).ConfigureAwait(false)).ExecuteAsync(http).ConfigureAwait(false);

    private sealed record Caller(Guid HumanId, Guid DeviceId);

    private sealed record OwnerDeps(IRecoveryCaseStore Cases, OwnerRecoveryCoordinator Coordinator, TimeProvider Time, ILogger Log);

    private sealed record QuorumDeps(
        IRecoveryCaseStore Cases,
        IRecoveryMemberStore Members,
        OwnerRecoveryCoordinator Coordinator,
        IEnrolOwnerDirectory Owners,
        Fido2Options Fido,
        OwnerRecoveryHttpOptions Options,
        RecoveryRateLimiter Limiter,
        PendingChallenges Pending,
        TimeProvider Time,
        ILogger Log);

    private static bool TransportRefused(HttpContext http)
    {
        var wire = http.RequestServices.GetRequiredService<IOptions<WireOptions>>().Value;
        var remote = http.Connection.RemoteIpAddress;
        return !http.Request.IsHttps && !wire.AllowPlaintextOverlay && remote is not null && !System.Net.IPAddress.IsLoopback(remote);
    }

    private static OwnerRecoveryCoordinator? TryCoordinator(IServiceProvider services)
    {
        try
        {
            return services.GetService<OwnerRecoveryCoordinator>();
        }
        catch (InvalidOperationException)
        {
            // A dependency (alert sink, device enrolment) is not composed: the routes are unavailable, not broken.
            return null;
        }
    }

    private static ILogger LogOf(IServiceProvider services) =>
        services.GetService<ILoggerFactory>()?.CreateLogger("Bazaar.Server.OwnerRecovery.Http") ?? NullLogger.Instance;

    private static async Task<IResult> GuardOwnerAsync(HttpContext http, Func<HttpContext, OwnerDeps, Caller, Task<IResult>> run)
    {
        var services = http.RequestServices;
        if (TransportRefused(http))
        {
            return Error(StatusCodes.Status403Forbidden, "forbidden");
        }

        var authenticator = services.GetService<IConnectionAuthenticator>();
        var cases = services.GetService<IRecoveryCaseStore>();
        var coordinator = TryCoordinator(services);
        if (authenticator is null || cases is null || coordinator is null)
        {
            return Error(StatusCodes.Status503ServiceUnavailable, "unavailable");
        }

        var header = http.Request.Headers.Authorization.ToString();
        var token = header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? header[7..].Trim() : null;
        if (string.IsNullOrEmpty(token))
        {
            return Unauthorized(http);
        }

        var time = services.GetService<TimeProvider>() ?? TimeProvider.System;
        var auth = await authenticator.AuthenticateAsync(new HelloCredential(token), new DeviceInfo("http", "http", string.Empty), http.RequestAborted).ConfigureAwait(false);
        var now = time.GetUtcNow();
        if (!auth.Ok || auth.Principal is null || (auth.ExpiresAt is { } expiry && expiry <= now))
        {
            return Unauthorized(http);
        }

        if (!string.Equals(auth.Principal.Kind, _ownerKind, StringComparison.Ordinal))
        {
            return Error(StatusCodes.Status403Forbidden, "forbidden");
        }

        if (!Guid.TryParseExact(auth.DeviceId, "D", out var deviceId))
        {
            return Error(StatusCodes.Status403Forbidden, "device_unknown");
        }

        return await run(http, new OwnerDeps(cases, coordinator, time, LogOf(services)), new Caller(auth.Principal.Id, deviceId)).ConfigureAwait(false);
    }

    private static async Task<IResult> GuardQuorumAsync(HttpContext http, Func<HttpContext, QuorumDeps, Task<IResult>> run)
    {
        var services = http.RequestServices;
        if (TransportRefused(http))
        {
            return Error(StatusCodes.Status403Forbidden, "forbidden");
        }

        var cases = services.GetService<IRecoveryCaseStore>();
        var members = services.GetService<IRecoveryMemberStore>();
        var coordinator = TryCoordinator(services);
        var owners = services.GetService<IEnrolOwnerDirectory>();
        var fido = services.GetService<Fido2Options>();
        var options = services.GetService<OwnerRecoveryHttpOptions>();
        var limiter = services.GetService<RecoveryRateLimiter>();
        var pending = services.GetService<PendingChallenges>();
        if (cases is null || members is null || coordinator is null || owners is null || fido is null || options is null || limiter is null || pending is null)
        {
            return Error(StatusCodes.Status503ServiceUnavailable, "unavailable");
        }

        var address = http.Connection.RemoteIpAddress;
        if (address is { IsIPv4MappedToIPv6: true })
        {
            address = address.MapToIPv4();
        }

        if (!limiter.TryAcquireIp(address?.ToString() ?? "unknown", out var wait))
        {
            return RateLimited(http, wait);
        }

        var time = services.GetService<TimeProvider>() ?? TimeProvider.System;
        return await run(http, new QuorumDeps(cases, members, coordinator, owners, fido, options, limiter, pending, time, LogOf(services))).ConfigureAwait(false);
    }

    // ---- quorum routes -------------------------------------------------------------------------------------------------------------

    private static async Task<IResult> ChallengeAsync(HttpContext http, QuorumDeps d)
    {
        var (body, failure) = await ReadAsync(http, OwnerRecoveryJsonContext.Default.OwnerRecoveryChallengeRequestDto).ConfigureAwait(false);
        if (body is null)
        {
            return failure!;
        }

        if (!ValidMember(body.MemberId))
        {
            return Error(StatusCodes.Status400BadRequest, "malformed");
        }

        if (!d.Limiter.TryAcquireMember(body.MemberId, out var wait))
        {
            return RateLimited(http, wait);
        }

        var ct = http.RequestAborted;
        var credentials = await d.Members.CredentialsAsync(body.MemberId, ct).ConfigureAwait(false);
        if (credentials.Count > 0)
        {
            var open = await d.Cases.GetOpenAsync(ct).ConfigureAwait(false);
            if (open is not null)
            {
                var nonce = await d.Cases.GetNonceAsync(open.Case.CaseId, ct).ConfigureAwait(false);
                if (nonce is not null)
                {
                    return ChallengeReply(open.Case.CaseId, nonce, d.Fido);
                }
            }
            else if (d.Pending.Issue(body.MemberId) is { } entry)
            {
                return ChallengeReply(entry.CaseId, entry.Nonce, d.Fido);
            }
        }

        // Unknown member (or nothing to sign): the same shape, from random bytes, so the answer does not say which.
        var decoyNonce = RandomNumberGenerator.GetBytes(32);
        return ChallengeReply(Guid.NewGuid().ToString("N"), decoyNonce, d.Fido);
    }

    private static IResult ChallengeReply(string caseId, byte[] nonce, Fido2Options fido) =>
        Json(
            new OwnerRecoveryChallengeReplyDto(caseId, Convert.ToBase64String(Fido2AssertionVerifier.ComputeChallenge(caseId, nonce)), fido.RelyingPartyId),
            StatusCodes.Status200OK,
            OwnerRecoveryJsonContext.Default.OwnerRecoveryChallengeReplyDto);

    private static async Task<IResult> InitiateAsync(HttpContext http, QuorumDeps d)
    {
        var parsed = await ReadAssertionAsync(http, d).ConfigureAwait(false);
        if (parsed.Failure is not null)
        {
            return parsed.Failure;
        }

        var (memberId, assertion) = (parsed.MemberId!, parsed.Assertion!);
        var ct = http.RequestAborted;
        var now = d.Time.GetUtcNow();

        // Which challenge did the member sign: the open case's, or the one issued before any case existed?
        var open = await d.Cases.GetOpenAsync(ct).ConfigureAwait(false);
        string caseId;
        byte[]? nonce;
        PendingChallenges.Entry? entry = null;
        if (open is not null)
        {
            caseId = open.Case.CaseId;
            nonce = await d.Cases.GetNonceAsync(caseId, ct).ConfigureAwait(false);
        }
        else
        {
            entry = d.Pending.Get(memberId);
            caseId = entry?.CaseId ?? string.Empty;
            nonce = entry?.Nonce;
        }

        if (nonce is null || !await VerifyAndAdvanceAsync(d, caseId, nonce, memberId, assertion, ct).ConfigureAwait(false))
        {
            return Error(StatusCodes.Status403Forbidden, _refused);
        }

        if (open is not null)
        {
            return Error(StatusCodes.Status409Conflict, "case_open");
        }

        d.Pending.Remove(memberId);
        var owner = await d.Owners.FindActiveOwnerAsync(ct).ConfigureAwait(false);
        if (owner is null)
        {
            return Error(StatusCodes.Status503ServiceUnavailable, "unavailable");
        }

        QuorumPolicy policy;
        try
        {
            policy = await ResolvePolicyAsync(http.RequestServices, d.Members, ct).ConfigureAwait(false);
        }
        catch (ArgumentOutOfRangeException)
        {
            return Error(StatusCodes.Status503ServiceUnavailable, "unavailable");
        }

        var backupOwners = await d.Members.ListMemberIdsAsync(ct).ConfigureAwait(false);
        var initiated = RecoveryCase.Initiate(caseId, policy, memberId, [owner.HumanId.ToString("D")], backupOwners.ToArray(), now);
        var locked = initiated.Case.StartTimeLock(now);
        IReadOnlyList<RecoveryAuditEvent> events = [.. initiated.Events, .. locked.Events];
        if (!await d.Cases.TryInsertAsync(locked.Case, events, nonce, ct).ConfigureAwait(false))
        {
            return Error(StatusCodes.Status409Conflict, "case_open");
        }

        // Fail closed: a recovery nobody was told about must not stay open. The case was written first, so a refused alert rolls it back.
        try
        {
            await d.Coordinator.ApplyAsync(initiated, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            OwnerRecoveryLog.AlertRefused(d.Log, caseId, ex.GetType().Name);
            if (!await RollBackAsync(d, caseId).ConfigureAwait(false))
            {
                OwnerRecoveryLog.RollbackFailed(d.Log, caseId);
            }

            return Error(StatusCodes.Status503ServiceUnavailable, "alert_failed");
        }

        OwnerRecoveryLog.Step(d.Log, caseId, "initiated");
        return Json(
            new OwnerRecoveryReplyDto(true, "initiated", caseId, locked.Case.State.ToString(), locked.Case.LockEndsAt, locked.Case.AcceptedMembers.Count),
            StatusCodes.Status200OK,
            OwnerRecoveryJsonContext.Default.OwnerRecoveryReplyDto);
    }

    private static async Task<bool> RollBackAsync(QuorumDeps d, string caseId)
    {
        for (var attempt = 0; attempt < _maxRetries; attempt++)
        {
            var stored = await d.Cases.GetAsync(caseId, CancellationToken.None).ConfigureAwait(false);
            if (stored is null || stored.Case.State is RecoveryState.Cancelled or RecoveryState.Completed)
            {
                return true;
            }

            var cancelled = stored.Case.Cancel("system:alert-failed", d.Time.GetUtcNow());
            if (cancelled.Succeeded && await d.Cases.TryUpdateAsync(cancelled.Case, stored.Revision, cancelled.Events, CancellationToken.None).ConfigureAwait(false))
            {
                return true;
            }
        }

        return false;
    }

    private static async Task<IResult> AssertAsync(HttpContext http, QuorumDeps d)
    {
        var parsed = await ReadAssertionAsync(http, d).ConfigureAwait(false);
        if (parsed.Failure is not null)
        {
            return parsed.Failure;
        }

        var (memberId, assertion) = (parsed.MemberId!, parsed.Assertion!);
        var ct = http.RequestAborted;
        var open = await d.Cases.GetOpenAsync(ct).ConfigureAwait(false);
        if (open is null)
        {
            return Error(StatusCodes.Status409Conflict, "no_open_case");
        }

        var caseId = open.Case.CaseId;
        var nonce = await d.Cases.GetNonceAsync(caseId, ct).ConfigureAwait(false);
        if (nonce is null || !await VerifyAndAdvanceAsync(d, caseId, nonce, memberId, assertion, ct).ConfigureAwait(false))
        {
            return Error(StatusCodes.Status403Forbidden, _refused);
        }

        var current = open;
        for (var attempt = 0; attempt < _maxRetries; attempt++)
        {
            // The assertion is already verified above; the state machine only applies it (a repeat by one member counts once).
            var transition = current.Case.AcceptAssertion(memberId, assertion, PreVerified.Instance, d.Time.GetUtcNow());
            if (!transition.Succeeded)
            {
                return Error(StatusCodes.Status409Conflict, "wrong_state");
            }

            if (await d.Cases.TryUpdateAsync(transition.Case, current.Revision, transition.Events, ct).ConfigureAwait(false))
            {
                OwnerRecoveryLog.Step(d.Log, caseId, "assertion accepted");
                return Json(
                    new OwnerRecoveryReplyDto(true, "accepted", caseId, transition.Case.State.ToString(), transition.Case.LockEndsAt, transition.Case.AcceptedMembers.Count),
                    StatusCodes.Status200OK,
                    OwnerRecoveryJsonContext.Default.OwnerRecoveryReplyDto);
            }

            current = await d.Cases.GetAsync(caseId, ct).ConfigureAwait(false);
            if (current is null)
            {
                return Error(StatusCodes.Status409Conflict, "no_open_case");
            }
        }

        return Error(StatusCodes.Status409Conflict, "busy");
    }

    private static async Task<IResult> CompleteAsync(HttpContext http, QuorumDeps d)
    {
        var (body, failure) = await ReadAsync(http, OwnerRecoveryJsonContext.Default.OwnerRecoveryCompleteRequestDto).ConfigureAwait(false);
        if (body is null)
        {
            return failure!;
        }

        if (!ValidMember(body.MemberId) || !ValidCase(body.CaseId) || !TryAssertion(body.Assertion, out var assertion))
        {
            return Error(StatusCodes.Status400BadRequest, "malformed");
        }

        if (!d.Limiter.TryAcquireMember(body.MemberId, out var wait))
        {
            return RateLimited(http, wait);
        }

        var ct = http.RequestAborted;
        var open = await d.Cases.GetOpenAsync(ct).ConfigureAwait(false);

        // The case id is unguessable, but it is still compared in constant time; only a member who already took part may complete.
        if (open is null || !SecretEquals(open.Case.CaseId, body.CaseId) || !open.Case.AcceptedMembers.Contains(body.MemberId))
        {
            return Error(StatusCodes.Status403Forbidden, _refused);
        }

        var caseId = open.Case.CaseId;
        var nonce = await d.Cases.GetNonceAsync(caseId, ct).ConfigureAwait(false);
        if (nonce is null || !await VerifyAndAdvanceAsync(d, caseId, nonce, body.MemberId, assertion, ct).ConfigureAwait(false))
        {
            return Error(StatusCodes.Status403Forbidden, _refused);
        }

        var owner = await d.Owners.FindActiveOwnerAsync(ct).ConfigureAwait(false);
        if (owner is null)
        {
            return Error(StatusCodes.Status503ServiceUnavailable, "unavailable");
        }

        var current = open;
        RecoveryTransition? done = null;
        for (var attempt = 0; attempt < _maxRetries && done is null; attempt++)
        {
            var transition = current.Case.Complete(d.Time.GetUtcNow());
            if (!transition.Succeeded)
            {
                // One try at auditing the refusal; losing a race here is harmless.
                _ = await d.Cases.TryUpdateAsync(transition.Case, current.Revision, transition.Events, ct).ConfigureAwait(false);
                return Error(StatusCodes.Status409Conflict, RefusalReason(transition));
            }

            if (await d.Cases.TryUpdateAsync(transition.Case, current.Revision, transition.Events, ct).ConfigureAwait(false))
            {
                done = transition;
                break;
            }

            current = await d.Cases.GetAsync(caseId, ct).ConfigureAwait(false);
            if (current is null)
            {
                return Error(StatusCodes.Status409Conflict, "no_open_case");
            }
        }

        if (done is null)
        {
            return Error(StatusCodes.Status409Conflict, "busy");
        }

        try
        {
            await d.Coordinator.ApplyAsync(done, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            OwnerRecoveryLog.CancelAlertFailed(d.Log, caseId, ex.GetType().Name);
        }

        var enrolment = await d.Coordinator.EnrolNewOwnerDeviceAsync(done.Case, owner.HumanId, d.Time.GetUtcNow(), ct).ConfigureAwait(false);
        if (enrolment.Status != RecoveryEnrolmentStatus.Issued || enrolment.Code is null)
        {
            OwnerRecoveryLog.EnrolmentNotIssued(d.Log, caseId, enrolment.Status.ToString());
            return Error(StatusCodes.Status503ServiceUnavailable, "enrolment_unavailable");
        }

        OwnerRecoveryLog.Step(d.Log, caseId, "completed");
        return Json(new OwnerRecoveryCompleteReplyDto(true, "completed", enrolment.Code), StatusCodes.Status200OK, OwnerRecoveryJsonContext.Default.OwnerRecoveryCompleteReplyDto);
    }

    // ---- owner routes --------------------------------------------------------------------------------------------------------------

    private static async Task<IResult> CaseAsync(HttpContext http, OwnerDeps d, Caller caller)
    {
        _ = caller;
        var open = await d.Cases.GetOpenAsync(http.RequestAborted).ConfigureAwait(false);
        if (open is null)
        {
            return Error(StatusCodes.Status404NotFound, "no_open_case");
        }

        var c = open.Case;
        return Json(
            new OwnerRecoveryCaseDto(c.CaseId, c.State.ToString(), c.InitiatedBy, c.InitiatedAt, c.LockEndsAt, c.AcceptedMembers.Count, c.Policy.Threshold),
            StatusCodes.Status200OK,
            OwnerRecoveryJsonContext.Default.OwnerRecoveryCaseDto);
    }

    private static async Task<IResult> CancelAsync(HttpContext http, OwnerDeps d, Caller caller)
    {
        var services = http.RequestServices;
        var ownerSignature = services.GetService<IOwnerSignatureVerifier>();
        var biometric = services.GetService<IBiometricAssertionVerifier>();
        if (ownerSignature is null || biometric is null)
        {
            return Error(StatusCodes.Status503ServiceUnavailable, "unavailable");
        }

        var (body, failure) = await ReadAsync(http, OwnerRecoveryJsonContext.Default.OwnerRecoveryCancelRequestDto).ConfigureAwait(false);
        if (body is null)
        {
            return failure!;
        }

        var ct = http.RequestAborted;
        var now = d.Time.GetUtcNow();
        if (!ValidCase(body.CaseId) || !TryB64(body.Nonce, out var nonce) || nonce.Length != OwnerSignedPayload.NonceLength
            || !TryB64(body.Signature, out var signature) || MapBiometric(body.Biometric) is not { } bio)
        {
            return Error(StatusCodes.Status400BadRequest, "malformed");
        }

        var open = await d.Cases.GetOpenAsync(ct).ConfigureAwait(false);
        if (open is null || !SecretEquals(open.Case.CaseId, body.CaseId))
        {
            return Error(StatusCodes.Status404NotFound, "no_open_case");
        }

        // The signed payload is rebuilt from the token (human, device) and the case, never from the body, so it cannot name another case or person.
        var payload = new OwnerPayload(
            OwnerRecoveryCancel.Action,
            body.ApprovalId,
            OwnerRecoveryCancel.ArgsHash(open.Case.CaseId),
            null,
            caller.HumanId,
            caller.DeviceId.ToString("D"),
            body.IssuedAt,
            body.ExpiresAt,
            nonce);
        try
        {
            _ = OwnerSignedPayload.Build(payload);
        }
        catch (ArgumentException)
        {
            return Error(StatusCodes.Status400BadRequest, "malformed");
        }

        if (await ownerSignature.VerifyAsync(payload, signature, now, ct).ConfigureAwait(false) != OwnerSignatureVerdict.Valid)
        {
            return Error(StatusCodes.Status403Forbidden, "approval_refused");
        }

        if (await biometric.VerifyAsync(bio, payload, highRisk: true, now, ct).ConfigureAwait(false) != BiometricVerdict.Valid)
        {
            return Error(StatusCodes.Status403Forbidden, "biometric_refused");
        }

        var current = open;
        for (var attempt = 0; attempt < _maxRetries; attempt++)
        {
            var transition = current.Case.Cancel(caller.DeviceId.ToString("D"), d.Time.GetUtcNow());
            if (!transition.Succeeded)
            {
                return Error(StatusCodes.Status409Conflict, "wrong_state");
            }

            if (await d.Cases.TryUpdateAsync(transition.Case, current.Revision, transition.Events, ct).ConfigureAwait(false))
            {
                try
                {
                    await d.Coordinator.ApplyAsync(transition, ct).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // The cancel stands; only the alert resolution failed.
                    OwnerRecoveryLog.CancelAlertFailed(d.Log, current.Case.CaseId, ex.GetType().Name);
                }

                OwnerRecoveryLog.Step(d.Log, current.Case.CaseId, "cancelled");
                return Json(new OwnerRecoveryReplyDto(true, "cancelled", current.Case.CaseId, transition.Case.State.ToString()), StatusCodes.Status200OK, OwnerRecoveryJsonContext.Default.OwnerRecoveryReplyDto);
            }

            current = await d.Cases.GetAsync(open.Case.CaseId, ct).ConfigureAwait(false);
            if (current is null)
            {
                return Error(StatusCodes.Status404NotFound, "no_open_case");
            }
        }

        return Error(StatusCodes.Status409Conflict, "busy");
    }

    // ---- shared pieces -------------------------------------------------------------------------------------------------------------

    private sealed class PreVerified : IHardwareKeyAssertionVerifier
    {
        public static PreVerified Instance { get; } = new();

        public bool Verify(string caseId, string memberId, ReadOnlyMemory<byte> assertion) => true;
    }

    private sealed record ParsedAssertion(string? MemberId, byte[]? Assertion, IResult? Failure);

    private static async Task<ParsedAssertion> ReadAssertionAsync(HttpContext http, QuorumDeps d)
    {
        var (body, failure) = await ReadAsync(http, OwnerRecoveryJsonContext.Default.OwnerRecoveryAssertionRequestDto).ConfigureAwait(false);
        if (body is null)
        {
            return new ParsedAssertion(null, null, failure);
        }

        if (!ValidMember(body.MemberId) || !TryAssertion(body.Assertion, out var assertion))
        {
            return new ParsedAssertion(null, null, Error(StatusCodes.Status400BadRequest, "malformed"));
        }

        return d.Limiter.TryAcquireMember(body.MemberId, out var wait)
            ? new ParsedAssertion(body.MemberId, assertion, null)
            : new ParsedAssertion(null, null, RateLimited(http, wait));
    }

    /// <summary>Builds the verifier per request from the member's stored credentials, verifies, and only then advances the stored sign count. False on any refusal, including a replayed counter.</summary>
    private static async Task<bool> VerifyAndAdvanceAsync(QuorumDeps d, string caseId, byte[] nonce, string memberId, byte[] assertion, CancellationToken ct)
    {
        var credentials = await d.Members.CredentialsAsync(memberId, ct).ConfigureAwait(false);
        var verifier = new Fido2AssertionVerifier(d.Fido, _ => credentials, id => string.Equals(id, caseId, StringComparison.Ordinal) ? nonce : null);
        var result = verifier.VerifyDetailed(caseId, memberId, assertion);
        if (!result.Accepted || result.CredentialId is null)
        {
            return false;
        }

        return await d.Members.AdvanceSignCountAsync(memberId, result.CredentialId, result.NewSignCount, ct).ConfigureAwait(false);
    }

    private static string RefusalReason(RecoveryTransition transition)
    {
        foreach (var e in transition.Events)
        {
            try
            {
                using var doc = JsonDocument.Parse(e.Payload);
                if (doc.RootElement.TryGetProperty("reason", out var reason) && reason.GetString() is { Length: > 0 and <= 64 } text)
                {
                    return text.Replace('-', '_');
                }
            }
            catch (JsonException)
            {
                // Fall through to the generic reason.
            }
        }

        return _refused;
    }

    private static bool ValidMember([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] string? id) => id is not null && MemberIdRegex().IsMatch(id);

    private static bool ValidCase([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] string? id) => id is not null && CaseIdRegex().IsMatch(id);

    private static bool SecretEquals(string a, string b) =>
        CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(a), Encoding.UTF8.GetBytes(b));

    private static bool TryAssertion(string? value, out byte[] bytes)
    {
        bytes = [];
        return value is { Length: > 0 and <= _maxAssertionChars } && TryB64(value, out bytes) && bytes.Length > 0;
    }

    private static BiometricAssertion? MapBiometric(OwnerRecoveryBiometricDto? b) =>
        b is not null
        && TryB64(b.CredentialId, out var credentialId)
        && TryB64(b.AuthenticatorData, out var authData)
        && TryB64(b.ClientDataJson, out var clientData)
        && TryB64(b.Signature, out var signature)
            ? new BiometricAssertion(b.Version, credentialId, authData, clientData, signature)
            : null;

    private static bool TryB64(string? value, out byte[] bytes)
    {
        bytes = [];
        if (value is null)
        {
            return false;
        }

        var buffer = new byte[(value.Length * 3 / 4) + 3];
        if (!Convert.TryFromBase64String(value, buffer, out var written))
        {
            return false;
        }

        bytes = buffer.AsSpan(0, written).ToArray();
        return true;
    }

    private static async Task<(T? Value, IResult? Failure)> ReadAsync<T>(HttpContext http, JsonTypeInfo<T> info)
        where T : class
    {
        if (http.Request.ContentLength is > _maxBodyBytes)
        {
            return (null, Error(StatusCodes.Status413PayloadTooLarge, "too_large"));
        }

        try
        {
            using var limited = new MemoryStream();
            var buffer = new byte[4096];
            int read;
            while ((read = await http.Request.Body.ReadAsync(buffer, http.RequestAborted).ConfigureAwait(false)) > 0)
            {
                if (limited.Length + read > _maxBodyBytes)
                {
                    return (null, Error(StatusCodes.Status413PayloadTooLarge, "too_large"));
                }

                limited.Write(buffer, 0, read);
            }

            limited.Position = 0;
            var value = await JsonSerializer.DeserializeAsync(limited, info, http.RequestAborted).ConfigureAwait(false);
            return value is null ? (null, Error(StatusCodes.Status400BadRequest, "malformed")) : (value, null);
        }
        catch (JsonException)
        {
            return (null, Error(StatusCodes.Status400BadRequest, "malformed"));
        }
    }

    private static IResult Unauthorized(HttpContext http)
    {
        http.Response.Headers.WWWAuthenticate = "Bearer";
        return Error(StatusCodes.Status401Unauthorized, "unauthorized");
    }

    private static IResult RateLimited(HttpContext http, int retryAfterSeconds)
    {
        http.Response.Headers.RetryAfter = Math.Max(1, retryAfterSeconds).ToString(System.Globalization.CultureInfo.InvariantCulture);
        return Error(StatusCodes.Status429TooManyRequests, "rate_limited");
    }

    private static IResult Json<T>(T value, int status, JsonTypeInfo<T> info) => Results.Json(value, info, statusCode: status);

    private static IResult Error(int status, string reason) =>
        Results.Json(new OwnerRecoveryReplyDto(false, reason), OwnerRecoveryJsonContext.Default.OwnerRecoveryReplyDto, statusCode: status);
}
