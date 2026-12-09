using System.Collections.Concurrent;
using System.Security.Cryptography;
using Bazaar.Secrets;
using Bazaar.Server.Identity.Kek;

namespace Bazaar.Server.CredentialBroker.Rotation;

/// <summary>
/// The <c>secret-scope-key</c> rotation class (doc 48 section 10, doc 14). It re-wraps the data key of every live secret-store scope under
/// a new KEK with the existing <see cref="KekRewriter"/>; rows are never re-encrypted. The new KEK stays inactive until
/// <see cref="RetireOldAsync"/>. The test call unwraps every scope's data key under the new KEK and opens one stored record per scope.
/// A failed or throwing re-wrap, and <see cref="DiscardAsync"/>, wrap every moved key back under the old KEK, so the old KEK stays the
/// one that opens everything. Every candidate is recorded in <see cref="IRotationCandidateLog"/> before the first wrap moves (state
/// <c>staged</c>, then <c>testing</c>, <c>activated</c> or <c>discarded</c>; the record holds the candidate KEK's provider kind, never key
/// material). After a restart <see cref="RecoverAsync"/> reopens the candidate, finishes the re-wrap and the test call and activates it, or
/// rolls every wrap back under the old KEK: a staged candidate is never forgotten. No key material reaches audit, exceptions or <c>ToString</c>.
/// </summary>
public sealed class SecretScopeKeyRotation(
    IScopeKekRotationTarget target,
    IKekKeyedRewrapStore store,
    IScopeSecretSampleSource samples,
    IKekAuditSink audit,
    IRotationCandidateLog log) : IRotatableSecretClass, IRecoverableRotationClass
{
    /// <summary>The class name and its setting key segment.</summary>
    public const string ClassName = "secret-scope-key";

    private const int _batchSize = 200;

    private readonly ConcurrentDictionary<string, Staged> _staged = new(StringComparer.Ordinal);

    /// <inheritdoc />
    public string Name => ClassName;

    /// <inheritdoc />
    public async Task<string> RewrapAsync(CancellationToken ct)
    {
        // A candidate left open by a crash is finished or rolled back before a new one is staged.
        await RecoverAsync(ct).ConfigureAwait(false);

        var old = target.Active;
        var candidate = await target.CreateCandidateAsync(ct).ConfigureAwait(false);
        if (string.Equals(old.KekId, candidate.KekId, StringComparison.Ordinal))
        {
            await target.AbandonAsync(candidate, CancellationToken.None).ConfigureAwait(false);
            throw new InvalidOperationException("The new KEK has the same id as the active KEK; nothing to rotate.");
        }

        // Recorded before the first wrap moves, so a crash from here on leaves a row that a restart can find.
        var id = Guid.NewGuid().ToString("N");
        try
        {
            await log.RecordAsync(ClassName, id, RotationCandidateState.Staged, target.DescribeCandidate(candidate), ct).ConfigureAwait(false);
        }
        catch
        {
            await target.AbandonAsync(candidate, CancellationToken.None).ConfigureAwait(false);
            throw;
        }

        KekRewrapReport report;
        try
        {
            report = await KekRewriter.RunAsync(old, candidate, [], [store], audit, _batchSize, ct).ConfigureAwait(false);
        }
        catch
        {
            await RollBackAndRecordAsync(id, old, candidate).ConfigureAwait(false);
            throw;
        }

        if (!report.Succeeded)
        {
            await RollBackAndRecordAsync(id, old, candidate).ConfigureAwait(false);
            throw new InvalidOperationException(
                $"The re-wrap did not complete ({report.FailedKeys.Count} scope(s) failed, {report.Conflicts} conflict(s)); the old KEK stays active.");
        }

        _staged[id] = new Staged(old, candidate);
        return id;
    }

    /// <inheritdoc />
    public async Task<bool> TestCallAsync(string candidate, CancellationToken ct)
    {
        if (!_staged.TryGetValue(candidate, out var staged))
        {
            return false;
        }

        await log.RecordAsync(ClassName, candidate, RotationCandidateState.Testing, target.DescribeCandidate(staged.Candidate), ct).ConfigureAwait(false);
        string? after = null;
        while (true)
        {
            var batch = await store.ListLiveWrapsAsync(after, _batchSize, ct).ConfigureAwait(false);
            if (batch.Count == 0)
            {
                return true;
            }

            foreach (var row in batch)
            {
                after = row.Key;
                if (!await OpensRecordAsync(staged.Candidate, row, ct).ConfigureAwait(false))
                {
                    return false;
                }
            }

            if (batch.Count < _batchSize)
            {
                return true;
            }
        }
    }

    /// <inheritdoc />
    public async Task RetireOldAsync(string candidate, CancellationToken ct)
    {
        if (!_staged.TryGetValue(candidate, out var staged))
        {
            throw new InvalidOperationException("No such rotation candidate.");
        }

        // The durable record comes first: every wrap is under the candidate, so after a crash from here on the restart reads the
        // activation and keeps the candidate as the active KEK. If the record cannot be written, nothing is activated.
        await log.RecordAsync(ClassName, candidate, RotationCandidateState.Activated, target.DescribeCandidate(staged.Candidate), ct).ConfigureAwait(false);
        await target.ActivateAsync(staged.Candidate, ct).ConfigureAwait(false);
        _staged.TryRemove(candidate, out _);
    }

    /// <inheritdoc />
    public async Task DiscardAsync(string candidate, CancellationToken ct)
    {
        if (!_staged.TryGetValue(candidate, out var staged))
        {
            return;
        }

        await RollBackAndRecordAsync(candidate, staged.Old, staged.Candidate).ConfigureAwait(false);
        _staged.TryRemove(candidate, out _);
    }

    /// <inheritdoc />
    public async Task<int> RecoverAsync(CancellationToken ct)
    {
        var open = await log.ListOpenAsync(ClassName, ct).ConfigureAwait(false);
        var handled = 0;
        foreach (var row in open)
        {
            if (_staged.ContainsKey(row.CandidateId))
            {
                continue; // A run in this process still owns it.
            }

            var old = target.Active;
            var candidate = row.Detail is null ? null : await target.OpenStagedCandidateAsync(row.Detail, ct).ConfigureAwait(false);
            if (candidate is null)
            {
                throw new InvalidOperationException(
                    "A staged scope-key rotation candidate cannot be reopened; it stays recorded and the old KEK stays active until an operator resolves it.");
            }

            if (string.Equals(old.KekId, candidate.KekId, StringComparison.Ordinal))
            {
                // The candidate is already the active KEK (activation was recorded after the restart read it): nothing is staged any more.
                await log.RecordAsync(ClassName, row.CandidateId, RotationCandidateState.Activated, row.Detail, ct).ConfigureAwait(false);
                handled++;
                continue;
            }

            _staged[row.CandidateId] = new Staged(old, candidate);
            if (await FinishAsync(row.CandidateId, old, candidate, ct).ConfigureAwait(false))
            {
                await RetireOldAsync(row.CandidateId, ct).ConfigureAwait(false);
            }
            else
            {
                await DiscardAsync(row.CandidateId, ct).ConfigureAwait(false);
            }

            handled++;
        }

        return handled;
    }

    /// <summary>Completes the re-wrap that a crash interrupted (the rewriter is resumable) and runs the test call. True when the candidate may be activated.</summary>
    private async Task<bool> FinishAsync(string id, IKekProvider old, IKekProvider candidate, CancellationToken ct)
    {
        try
        {
            var report = await KekRewriter.RunAsync(old, candidate, [], [store], audit, _batchSize, ct).ConfigureAwait(false);
            return report.Succeeded && await TestCallAsync(id, ct).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return false;
        }
    }

    private async Task RollBackAndRecordAsync(string id, IKekProvider old, IKekProvider candidate)
    {
        // Described first: abandoning the candidate lets the target forget it.
        var description = target.DescribeCandidate(candidate);
        await RollBackAsync(old, candidate).ConfigureAwait(false);
        await log.RecordAsync(ClassName, id, RotationCandidateState.Discarded, description, CancellationToken.None).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public override string ToString() => "SecretScopeKeyRotation(" + ClassName + ")";

    private async Task<bool> OpensRecordAsync(IKekProvider candidate, KekKeyedWrapRecord row, CancellationToken ct)
    {
        if (!string.Equals(row.KekId, candidate.KekId, StringComparison.Ordinal))
        {
            return false; // A live wrap still under another KEK is not proven under the new one.
        }

        byte[] dataKey;
        try
        {
            dataKey = await candidate.UnwrapAsync(candidate.KekId, row.Wrapped, row.AssociatedDataFor(candidate.KekId), ct).ConfigureAwait(false);
        }
        catch (KekUnwrapException)
        {
            return false;
        }

        try
        {
            var sample = await samples.GetSampleAsync(row.Key, ct).ConfigureAwait(false);
            return sample is null || SecretRecordVerifier.CanOpen(dataKey, sample);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(dataKey);
        }
    }

    /// <summary>
    /// Moves every wrap under the candidate back under the old KEK, and abandons the candidate only when none is left under it. If a wrap
    /// cannot be moved back the candidate is kept (it is the only KEK that opens that wrap) and the failure is thrown.
    /// </summary>
    private async Task RollBackAsync(IKekProvider old, IKekProvider candidate)
    {
        try
        {
            await KekRewriter.RunAsync(candidate, old, [], [store], audit, _batchSize, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // Fall through: the scan below decides whether the candidate is still needed.
        }

        if (await AnyUnderAsync(candidate).ConfigureAwait(false))
        {
            throw new InvalidOperationException("The roll-back is incomplete: some scope keys are still wrapped under the new KEK, which is kept.");
        }

        await target.AbandonAsync(candidate, CancellationToken.None).ConfigureAwait(false);
    }

    private async Task<bool> AnyUnderAsync(IKekProvider candidate)
    {
        string? after = null;
        while (true)
        {
            var batch = await store.ListLiveWrapsAsync(after, _batchSize, CancellationToken.None).ConfigureAwait(false);
            foreach (var row in batch)
            {
                if (string.Equals(row.KekId, candidate.KekId, StringComparison.Ordinal))
                {
                    return true;
                }

                after = row.Key;
            }

            if (batch.Count < _batchSize)
            {
                return false;
            }
        }
    }

    private sealed record Staged(IKekProvider Old, IKekProvider Candidate);
}
