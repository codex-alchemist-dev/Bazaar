using System.Data.Common;
using Bazaar.Erasure.Abstractions;
using Bazaar.Server.Security.Audit;

namespace Bazaar.Erasure;

/// <summary>
/// Runs one person's erasure: key destruction first, then each participant in registration order. A failing step is recorded
/// in the <see cref="ErasureReport"/> and does not stop the others or hide the key result. A repeat run for the same person
/// reports <see cref="PersonKeyOutcome.AlreadyDestroyed"/> and does not throw. A person under an active legal hold is not
/// touched: no key is destroyed and no participant runs; the report is <see cref="PersonKeyOutcome.HeldQueued"/>. The hold
/// check runs first, and if it throws the exception propagates, so nothing is destroyed (fail closed).
/// </summary>
/// <remarks>
/// The steps are mechanical. Whether key destruction plus tombstones is legally sufficient erasure is OPEN and needs counsel
/// (docs/design/32, section 9); this class does not decide it.
/// </remarks>
public sealed class ErasureCoordinator
{
    private readonly IPersonKeyEraser _keys;
    private readonly ILegalHoldReader _holds;
    private readonly List<IErasureParticipant> _participants;
    private readonly IErasureTombstoneWriter? _tombstones;
    private readonly IErasureProofSigner? _signer;
    private readonly IErasureProofSaltSource? _salt;
    private readonly IBackupExpirySource? _backups;
    private readonly ITransactionalAuditLog? _audit;
    private readonly TimeProvider _clock;

    /// <param name="keys">The built-in key eraser. Always runs first.</param>
    /// <param name="holds">Legal hold reader, consulted before anything is destroyed.</param>
    /// <param name="participants">Participants in the order they run. Names must be unique.</param>
    /// <param name="tombstones">
    /// Appends the <c>system</c> tombstone events once the key is destroyed (doc 01 C01). The GC module provides it. When none is
    /// registered, no tombstone is appended and the report's <see cref="ErasureReport.Tombstones"/> stays null.
    /// </param>
    /// <param name="signer">
    /// Signs erasure proofs (doc 48 section 9). The proof is issued only when the signer, the salt source, the backup expiry source and a
    /// transactional audit log are all present; otherwise the erasure runs as before and the report says the proof was not issued.
    /// Once all four are present the proof is required: it is appended to the audit chain in the key destruction's transaction, so a
    /// failure to sign or append rolls the destruction back and the erasure reports <see cref="PersonKeyOutcome.Failed"/>.
    /// </param>
    /// <param name="salt">The subject reference salt. Null, or a source that returns null, means no proof.</param>
    /// <param name="backups">The backup expiry for the proof. Null, or a source that returns null, means no proof.</param>
    /// <param name="audit">The audit log the proof row goes to. It must be transactional: a plain <see cref="IAuditLog"/> cannot share the key destruction's transaction, so it is not used for the proof.</param>
    /// <param name="clock">The clock for the erasure time.</param>
    public ErasureCoordinator(
        IPersonKeyEraser keys, ILegalHoldReader holds, IEnumerable<IErasureParticipant> participants, IErasureTombstoneWriter? tombstones = null,
        IErasureProofSigner? signer = null, IErasureProofSaltSource? salt = null, IBackupExpirySource? backups = null,
        ITransactionalAuditLog? audit = null, TimeProvider? clock = null)
    {
        ArgumentNullException.ThrowIfNull(keys);
        ArgumentNullException.ThrowIfNull(holds);
        ArgumentNullException.ThrowIfNull(participants);

        _keys = keys;
        _holds = holds;
        _participants = participants.ToList();
        _tombstones = tombstones;
        _signer = signer;
        _salt = salt;
        _backups = backups;
        _audit = audit;
        _clock = clock ?? TimeProvider.System;

        var duplicate = _participants.GroupBy(p => p.Name, StringComparer.Ordinal).FirstOrDefault(g => g.Count() > 1);
        if (duplicate is not null)
            throw new ArgumentException($"Erasure participant name '{duplicate.Key}' is registered more than once.", nameof(participants));
    }

    public async Task<ErasureReport> EraseAsync(Guid personId, CancellationToken ct = default)
    {
        if (personId == Guid.Empty)
            throw new ArgumentException("A person id is required.", nameof(personId));

        // Legal hold blocks removal (doc 48 section 9). Checked before any destruction; the request is queued, not refused.
        if (await _holds.IsPersonHeldAsync(personId, ct).ConfigureAwait(false))
            return new ErasureReport(personId, PersonKeyOutcome.HeldQueued, null, []) { ProofNotIssuedReason = "held" };

        var proof = await PrepareProofAsync(personId, ct).ConfigureAwait(false);
        // A setup failure with the proof required destroys nothing (fail closed); otherwise the key eraser runs, with the proof hook when there is one.
        async Task<(PersonKeyOutcome Outcome, string? Error)> RunAsync(ProofSetup setup) =>
            setup.Failure is null ? await DestroyKeyAsync(personId, setup.Hook, ct).ConfigureAwait(false) : (PersonKeyOutcome.Failed, setup.Failure);

        var (keyOutcome, keyError) = await RunAsync(proof).ConfigureAwait(false);

        // A rotation between the key lookup and the signing rolled the destruction back (fail closed). Look the live key up again and
        // try once more; a second rotation is reported, never retried in a loop.
        if (proof.Hook?.KeyNotLive == true && keyOutcome == PersonKeyOutcome.Failed)
        {
            proof = await PrepareProofAsync(personId, ct).ConfigureAwait(false);
            (keyOutcome, keyError) = await RunAsync(proof).ConfigureAwait(false);
        }

        var proofReason = proof.Hook is null ? proof.NotIssuedReason
            : proof.Hook.Issued ? null
            : proof.Hook.KeyNotLive ? "signing-key-rotated"
            : proof.Hook.SigningFailed ? "signing-failed"
            : keyOutcome == PersonKeyOutcome.Failed ? "key-destruction-failed"
            : keyOutcome == PersonKeyOutcome.Destroyed ? "key-eraser-without-shared-transaction"
            : "no-key-destroyed-by-this-run";

        // The tombstone follows key destruction (doc 01 C01). A repeat run after AlreadyDestroyed runs it again: the writer is idempotent,
        // so this completes a run that destroyed the key but failed to append. No key, no tombstone.
        ErasureTombstoneResult? tombstoneResult = null;
        string? tombstoneError = null;
        if (_tombstones is not null && keyOutcome is PersonKeyOutcome.Destroyed or PersonKeyOutcome.AlreadyDestroyed)
        {
            try
            {
                tombstoneResult = await _tombstones.AppendAsync(personId, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                tombstoneError = ex.GetType().Name;
            }
        }

        // Participants run even when key destruction failed: their data is separate, and the report records both results.
        var outcomes = new List<ParticipantOutcome>(_participants.Count);
        foreach (var participant in _participants)
        {
            ErasureParticipantResult result;
            try
            {
                result = await participant.EraseAsync(personId, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                result = ErasureParticipantResult.Failed(ex.GetType().Name);
            }

            outcomes.Add(new ParticipantOutcome(participant.Name, result));
        }

        // TODO(component): record erasure.completed through PrivacyAuditRecorder once the component model (PR #125) merges.
        return new ErasureReport(personId, keyOutcome, keyError, outcomes)
        {
            Tombstones = tombstoneResult,
            TombstoneError = tombstoneError,
            ProofIssued = proof.Hook?.Issued == true,
            ProofNotIssuedReason = proofReason,
        };
    }

    // Gathers everything the proof needs before any key is destroyed, so a missing piece is known up front and never half-applied.
    // The live signing key is looked up here, before the key eraser opens its transaction, so a slow key service is not waited on with a
    // transaction open. The key id (version included) goes into the proof's signed bytes and the hook signs pinned to that exact version.
    // Signing itself must stay in the hook: the proof lists the destroyed key ids, which exist only after the destruction inside the
    // transaction. That call is one key-service round trip (an in-process signature plus an audit write) and it is bounded by the
    // caller's cancellation token; if it fails the destruction rolls back. A signer that is composed but refuses here is fail closed:
    // no key is destroyed and the report says why. Only a missing signer (no key service) lets the erasure run without a proof.
    private async Task<ProofSetup> PrepareProofAsync(Guid personId, CancellationToken ct)
    {
        if (_signer is null)
            return new(null, "no-signer");
        if (_audit is null)
            return new(null, "no-transactional-audit-log");
        if (_salt is null)
            return new(null, "no-salt");
        if (_backups is null)
            return new(null, "no-backup-expiry");

        try
        {
            var salt = await _salt.GetSaltAsync(ct).ConfigureAwait(false);
            if (salt is null || salt.Length < SubjectRefHasher.MinSaltLength)
                return new(null, "no-salt");

            var erasedAt = _clock.GetUtcNow();
            var expiry = await _backups.GetBackupExpiryAsync(erasedAt, ct).ConfigureAwait(false);
            if (expiry is null || expiry.Value.Offset != TimeSpan.Zero || expiry.Value < erasedAt)
                return new(null, "no-backup-expiry");

            string keyId;
            try
            {
                keyId = await _signer.GetLiveKeyIdAsync(ct).ConfigureAwait(false);
            }
            catch (ErasureProofSignerUnavailableException)
            {
                return new(null, "no-signer");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // The signer is composed but cannot name a key: the proof is required, so nothing is destroyed.
                return new(null, "signing-key-unavailable") { Failure = ex.GetType().Name };
            }

            return new(new ProofHook(_signer, _audit, SubjectRefHasher.Hash(personId.ToString("D"), salt), expiry.Value, erasedAt, keyId), null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new(null, "proof-setup-failed");
        }
    }

    private async Task<(PersonKeyOutcome Outcome, string? Error)> DestroyKeyAsync(Guid personId, ProofHook? hook, CancellationToken ct)
    {
        try
        {
            var result = await _keys.EraseAsync(personId, hook, ct).ConfigureAwait(false);
            if (result.Destroyed > 0)
                return (PersonKeyOutcome.Destroyed, null);
            if (result.AlreadyDestroyed > 0)
                return (PersonKeyOutcome.AlreadyDestroyed, null);
            return (PersonKeyOutcome.NoKeyOnFile, null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return (PersonKeyOutcome.Failed, ex.GetType().Name);
        }
    }

    private sealed record ProofSetup(ProofHook? Hook, string? NotIssuedReason)
    {
        /// <summary>Set when the erasure must not run at all (fail closed); holds the exception type name.</summary>
        public string? Failure { get; init; }
    }

    /// <summary>Builds, signs and appends the proof inside the key eraser's transaction. Carries no person id into the payload.</summary>
    private sealed class ProofHook(
        IErasureProofSigner signer, ITransactionalAuditLog audit, byte[] subjectRef, DateTimeOffset backupExpiry, DateTimeOffset erasedAt, string signingKeyId)
        : IPersonKeyEraseCommitHook
    {
        public bool Issued { get; private set; }

        /// <summary>True when the pinned key version was no longer live at signing time (rotated between lookup and sign).</summary>
        public bool KeyNotLive { get; private set; }

        /// <summary>True when signing failed for a reason other than rotation.</summary>
        public bool SigningFailed { get; private set; }

        public async Task OnKeysDestroyedAsync(PersonKeyEraseResult result, DbConnection connection, DbTransaction transaction, CancellationToken ct)
        {
            var proof = ErasureProof.Create(
                subjectRef,
                result.DestroyedKeys.Select(k => k.KeyId.ToString("D")),
                result.DestroyedKeys.Select(k => k.Scope).Distinct(StringComparer.Ordinal),
                backupExpiry,
                erasedAt,
                signingKeyId);
            byte[] signature;
            try
            {
                signature = await signer.SignAsync(signingKeyId, proof.SignedBytes(), ct).ConfigureAwait(false);
            }
            catch (ErasureProofKeyNotLiveException)
            {
                KeyNotLive = true;
                throw;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                SigningFailed = true;
                throw;
            }

            var entry = new AuditEntry(erasedAt, "system:erasure", ErasureProofDocument.Kind, ErasureProofDocument.Write(proof, signature));
            await audit.AppendInTransactionAsync(connection, transaction, entry, ct).ConfigureAwait(false);
            Issued = true;
        }
    }
}
