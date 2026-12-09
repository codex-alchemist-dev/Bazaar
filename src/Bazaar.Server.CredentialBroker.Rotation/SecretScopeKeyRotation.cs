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
/// one that opens everything. Staged candidates live in memory: after a crash a half-moved set is finished by running the rotation again
/// (the rewriter is resumable) or rolled back by the KEK subcommand. No key material reaches audit, exceptions or <c>ToString</c>.
/// </summary>
public sealed class SecretScopeKeyRotation(
    IScopeKekRotationTarget target,
    IKekKeyedRewrapStore store,
    IScopeSecretSampleSource samples,
    IKekAuditSink audit) : IRotatableSecretClass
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
        var old = target.Active;
        var candidate = await target.CreateCandidateAsync(ct).ConfigureAwait(false);
        if (string.Equals(old.KekId, candidate.KekId, StringComparison.Ordinal))
        {
            await target.AbandonAsync(candidate, CancellationToken.None).ConfigureAwait(false);
            throw new InvalidOperationException("The new KEK has the same id as the active KEK; nothing to rotate.");
        }

        KekRewrapReport report;
        try
        {
            report = await KekRewriter.RunAsync(old, candidate, [], [store], audit, _batchSize, ct).ConfigureAwait(false);
        }
        catch
        {
            await RollBackAsync(old, candidate).ConfigureAwait(false);
            throw;
        }

        if (!report.Succeeded)
        {
            await RollBackAsync(old, candidate).ConfigureAwait(false);
            throw new InvalidOperationException(
                $"The re-wrap did not complete ({report.FailedKeys.Count} scope(s) failed, {report.Conflicts} conflict(s)); the old KEK stays active.");
        }

        var id = Guid.NewGuid().ToString("N");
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

        await RollBackAsync(staged.Old, staged.Candidate).ConfigureAwait(false);
        _staged.TryRemove(candidate, out _);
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
