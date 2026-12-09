using System.Security.Cryptography;
using Bazaar.Approvals;
using Bazaar.Server.Biometric;
using Bazaar.Server.Components.Backup.Recovery;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.OwnerRecovery.Http;

/// <summary>
/// The owner setup routes (doc 48 section 7a, PROPOSED): register a backup owner's hardware key and set up the quorum. Both take the owner's
/// bearer token and the same high-risk guard as cancel: the device's signed approval and its biometric assertion, over an owner payload built
/// from the token and the request (never from the body alone). Setup returns each sealed envelope once; passphrases, shares and the secret are
/// never logged, stored or echoed.
/// </summary>
public static partial class OwnerRecoveryEndpoints
{
    private const int _maxMembers = 9;
    private const int _minPassphraseChars = 12;
    private const int _maxPassphraseChars = 256;
    private const int _maxCredentialIdBytes = 1024;
    private const int _maxCoseKeyBytes = 512;
    private const int _secretBytes = 32;

    /// <summary>The policy in force: the saved quorum, else the settings source (registry or configuration), else the shipped default. Floors apply.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The values are below a floor or above a ceiling.</exception>
    private static async Task<QuorumPolicy> ResolvePolicyAsync(IServiceProvider services, IRecoveryMemberStore members, CancellationToken ct)
    {
        if (await members.GetQuorumAsync(ct).ConfigureAwait(false) is { } saved)
        {
            return saved;
        }

        if (services.GetService<IQuorumSettingsSource>() is { } source)
        {
            return (await source.GetAsync(ct).ConfigureAwait(false)).ToPolicy();
        }

        return services.GetService<QuorumSettings>()?.ToPolicy() ?? QuorumPolicy.Default;
    }

    /// <summary>Runs the owner-signature and biometric checks over a payload built from the token. Null means both passed.</summary>
    private static async Task<IResult?> VerifyHighRiskAsync(
        HttpContext http,
        Caller caller,
        DateTimeOffset now,
        string action,
        byte[] argsHash,
        Guid approvalId,
        string? nonceB64,
        DateTimeOffset issuedAt,
        DateTimeOffset expiresAt,
        string? signatureB64,
        OwnerRecoveryBiometricDto? biometricDto)
    {
        var ownerSignature = http.RequestServices.GetService<IOwnerSignatureVerifier>();
        var biometric = http.RequestServices.GetService<IBiometricAssertionVerifier>();
        if (ownerSignature is null || biometric is null)
        {
            return Error(StatusCodes.Status503ServiceUnavailable, "unavailable");
        }

        if (!TryB64(nonceB64, out var nonce) || nonce.Length != OwnerSignedPayload.NonceLength
            || !TryB64(signatureB64, out var signature) || MapBiometric(biometricDto) is not { } bio)
        {
            return Error(StatusCodes.Status400BadRequest, "malformed");
        }

        var payload = new OwnerPayload(action, approvalId, argsHash, null, caller.HumanId, caller.DeviceId.ToString("D"), issuedAt, expiresAt, nonce);
        try
        {
            _ = OwnerSignedPayload.Build(payload);
        }
        catch (ArgumentException)
        {
            return Error(StatusCodes.Status400BadRequest, "malformed");
        }

        var ct = http.RequestAborted;
        if (await ownerSignature.VerifyAsync(payload, signature, now, ct).ConfigureAwait(false) != OwnerSignatureVerdict.Valid)
        {
            return Error(StatusCodes.Status403Forbidden, "approval_refused");
        }

        return await biometric.VerifyAsync(bio, payload, highRisk: true, now, ct).ConfigureAwait(false) != BiometricVerdict.Valid
            ? Error(StatusCodes.Status403Forbidden, "biometric_refused")
            : null;
    }

    private static bool SameBytes(byte[] a, byte[] b) => CryptographicOperations.FixedTimeEquals(a, b);

    private static async Task<IResult> MemberAsync(HttpContext http, OwnerDeps d, Caller caller)
    {
        if (http.RequestServices.GetService<IRecoveryMemberStore>() is not { } members)
        {
            return Error(StatusCodes.Status503ServiceUnavailable, "unavailable");
        }

        var (body, failure) = await ReadAsync(http, OwnerRecoveryJsonContext.Default.OwnerRecoveryMemberRequestDto).ConfigureAwait(false);
        if (body is null)
        {
            return failure!;
        }

        if (!ValidMember(body.MemberId)
            || body.CredentialId is not { Length: > 0 and <= 2 * _maxCredentialIdBytes } || !TryB64(body.CredentialId, out var credentialId) || credentialId.Length is 0 or > _maxCredentialIdBytes
            || body.CoseKey is not { Length: > 0 and <= 2 * _maxCoseKeyBytes } || !TryB64(body.CoseKey, out var coseKey) || coseKey.Length is 0 or > _maxCoseKeyBytes)
        {
            return Error(StatusCodes.Status400BadRequest, "malformed");
        }

        var ct = http.RequestAborted;
        var now = d.Time.GetUtcNow();
        if (await VerifyHighRiskAsync(http, caller, now, OwnerRecoveryMember.Action, OwnerRecoveryMember.ArgsHash(body.MemberId, credentialId, coseKey), body.ApprovalId, body.Nonce, body.IssuedAt, body.ExpiresAt, body.Signature, body.Biometric).ConfigureAwait(false) is { } refused)
        {
            return refused;
        }

        // The set of backup owners is part of the quorum a live case was opened with, so it does not change under one.
        if (await d.Cases.GetOpenAsync(ct).ConfigureAwait(false) is not null)
        {
            return Error(StatusCodes.Status409Conflict, "case_open");
        }

        var existing = await members.ListMemberIdsAsync(ct).ConfigureAwait(false);
        var isNew = true;
        foreach (var other in existing)
        {
            foreach (var credential in await members.CredentialsAsync(other, ct).ConfigureAwait(false))
            {
                if (!SameBytes(credential.CredentialId, credentialId))
                {
                    continue;
                }

                if (!string.Equals(other, body.MemberId, StringComparison.Ordinal))
                {
                    return Error(StatusCodes.Status409Conflict, "credential_in_use");
                }

                // The same member registering the same key again is a no-op; a different public key under that id is not.
                return SameBytes(credential.CoseKey, coseKey)
                    ? Json(new OwnerRecoveryReplyDto(true, "already_registered"), StatusCodes.Status200OK, OwnerRecoveryJsonContext.Default.OwnerRecoveryReplyDto)
                    : Error(StatusCodes.Status409Conflict, "credential_mismatch");
            }

            isNew &= !string.Equals(other, body.MemberId, StringComparison.Ordinal);
        }

        if (isNew && existing.Count >= _maxMembers)
        {
            return Error(StatusCodes.Status409Conflict, "too_many_members");
        }

        await members.AddCredentialAsync(body.MemberId, new Fido2Credential(credentialId, coseKey, 0), ct).ConfigureAwait(false);
        OwnerRecoveryLog.MemberRegistered(d.Log);
        return Json(new OwnerRecoveryReplyDto(true, "registered"), StatusCodes.Status200OK, OwnerRecoveryJsonContext.Default.OwnerRecoveryReplyDto);
    }

    private static async Task<IResult> SetupAsync(HttpContext http, OwnerDeps d, Caller caller)
    {
        if (http.RequestServices.GetService<IRecoveryMemberStore>() is not { } members)
        {
            return Error(StatusCodes.Status503ServiceUnavailable, "unavailable");
        }

        var (body, failure) = await ReadAsync(http, OwnerRecoveryJsonContext.Default.OwnerRecoverySetupRequestDto).ConfigureAwait(false);
        if (body is null)
        {
            return failure!;
        }

        if (body.Members is not { Length: > 0 and <= _maxMembers } requested
            || requested.Any(m => m is null || !ValidMember(m.MemberId) || m.Passphrase is not { Length: >= _minPassphraseChars and <= _maxPassphraseChars })
            || requested.Select(m => m.MemberId).Distinct(StringComparer.Ordinal).Count() != requested.Length)
        {
            return Error(StatusCodes.Status400BadRequest, "malformed");
        }

        var ct = http.RequestAborted;
        var now = d.Time.GetUtcNow();
        var memberIds = requested.Select(m => m.MemberId!).ToArray();
        if (await VerifyHighRiskAsync(http, caller, now, OwnerRecoverySetup.Action, OwnerRecoverySetup.ArgsHash(memberIds), body.ApprovalId, body.Nonce, body.IssuedAt, body.ExpiresAt, body.Signature, body.Biometric).ConfigureAwait(false) is { } refused)
        {
            return refused;
        }

        if (await d.Cases.GetOpenAsync(ct).ConfigureAwait(false) is not null)
        {
            return Error(StatusCodes.Status409Conflict, "case_open");
        }

        QuorumPolicy policy;
        try
        {
            // The saved quorum is not consulted: setup is what replaces it, from the settings in force now.
            policy = http.RequestServices.GetService<IQuorumSettingsSource>() is { } source
                ? (await source.GetAsync(ct).ConfigureAwait(false)).ToPolicy()
                : http.RequestServices.GetService<QuorumSettings>()?.ToPolicy() ?? QuorumPolicy.Default;
        }
        catch (ArgumentOutOfRangeException)
        {
            return Error(StatusCodes.Status409Conflict, "policy_invalid");
        }

        if (requested.Length != policy.BackupOwnerCount)
        {
            return Error(StatusCodes.Status400BadRequest, "member_count");
        }

        var registered = (await members.ListMemberIdsAsync(ct).ConfigureAwait(false)).ToHashSet(StringComparer.Ordinal);
        foreach (var id in memberIds)
        {
            if (!registered.Contains(id) || (await members.CredentialsAsync(id, ct).ConfigureAwait(false)).Count == 0)
            {
                return Error(StatusCodes.Status409Conflict, "member_not_registered");
            }
        }

        var secret = RandomNumberGenerator.GetBytes(_secretBytes);
        var sink = new CollectingShareSink();
        byte[] keyCheck;
        try
        {
            keyCheck = await ShareDistributor.DistributeAsync(
                sink, secret, policy, requested.ToDictionary(m => m.MemberId!, m => m.Passphrase!, StringComparer.Ordinal), KdfOptions.Default, ct).ConfigureAwait(false);
            await members.SaveQuorumAsync(policy, memberIds.Order(StringComparer.Ordinal).ToArray(), ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            OwnerRecoveryLog.SetupFailed(d.Log, ex.GetType().Name);
            return Error(StatusCodes.Status503ServiceUnavailable, "setup_failed");
        }
        finally
        {
            CryptographicOperations.ZeroMemory(secret);
        }

        OwnerRecoveryLog.SetupDone(d.Log, policy.BackupOwnerCount, policy.Threshold);
        http.Response.Headers.CacheControl = "no-store";
        return Json(
            new OwnerRecoverySetupReplyDto(
                true,
                "set_up",
                policy.BackupOwnerCount,
                policy.Threshold,
                (int)policy.RecoveryTimeLock.TotalHours,
                Convert.ToHexStringLower(keyCheck),
                [.. sink.Envelopes.Select(e => new OwnerRecoveryEnvelopeDto(e.MemberId, Convert.ToBase64String(e.Envelope)))]),
            StatusCodes.Status200OK,
            OwnerRecoveryJsonContext.Default.OwnerRecoverySetupReplyDto);
    }

    /// <summary>Request-scoped delivery: keeps each sealed envelope in memory for the one reply and nowhere else.</summary>
    private sealed class CollectingShareSink : IShareDeliverySink
    {
        public List<(string MemberId, byte[] Envelope)> Envelopes { get; } = [];

        public Task DeliverAsync(string backupOwnerId, ReadOnlyMemory<byte> envelope, CancellationToken ct = default)
        {
            Envelopes.Add((backupOwnerId, envelope.ToArray()));
            return Task.CompletedTask;
        }
    }
}
