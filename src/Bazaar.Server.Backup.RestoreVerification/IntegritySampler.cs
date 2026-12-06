using System.Security.Cryptography;

namespace Bazaar.Server.Backup.RestoreVerification;

/// <summary>What a sampled integrity check recommends. There is deliberately no restore action: a finding notifies, it never starts a restore.</summary>
public enum IntegrityAction
{
    /// <summary>Nothing was wrong.</summary>
    None,

    /// <summary>Tell the operator (attention level). A person decides what happens next.</summary>
    Notify,
}

/// <summary>The result of a sampled integrity check.</summary>
/// <param name="Listed">How many objects there are.</param>
/// <param name="Sampled">How many were hashed.</param>
/// <param name="MissingObjects">Sampled addresses whose file is missing or unreadable.</param>
/// <param name="HashMismatches">Sampled objects whose recomputed hash differs from their address.</param>
/// <param name="Action">What to do about it.</param>
/// <param name="At">When it ran.</param>
public sealed record IntegritySampleReport(
    int Listed, int Sampled, IReadOnlyList<string> MissingObjects, IReadOnlyList<HashMismatch> HashMismatches, IntegrityAction Action, DateTimeOffset At)
{
    /// <summary>How many findings there are.</summary>
    public int FindingCount => MissingObjects.Count + HashMismatches.Count;
}

/// <summary>
/// The standalone integrity check of doc 76 section 10.1: callable without a restore, run on a random sample (weekly, <c>backup.verify_sample_pct</c>,
/// default 5). It only reads. A finding is a notification at attention level; this type holds no restore dependency, so it cannot start one
/// (proportional response).
/// </summary>
public sealed class IntegritySampler(IRestoredObjectStore objects, TimeProvider clock, Func<int, int>? nextBelow = null)
{
    private readonly Func<int, int> _nextBelow = nextBelow ?? RandomNumberGenerator.GetInt32;

    /// <summary>Hashes about <paramref name="percent"/> percent of the objects (0 to 100), with at most <paramref name="concurrency"/> reads at once.</summary>
    public async ValueTask<IntegritySampleReport> SampleAsync(int percent, int concurrency, CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(percent);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(percent, 100);
        ArgumentOutOfRangeException.ThrowIfLessThan(concurrency, 1);

        var listed = 0;
        var chosen = new List<StoredObject>();
        await foreach (var item in objects.ListAsync(ct).ConfigureAwait(false))
        {
            listed++;
            if (_nextBelow(100) < percent)
            {
                chosen.Add(item);
            }
        }

        var missing = new List<string>();
        var mismatches = new List<HashMismatch>();
        using var gate = new SemaphoreSlim(concurrency);
        var checks = chosen.Select(async item =>
        {
            await gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                return (Item: item, Hash: await objects.HashStoredAsync(item, ct).ConfigureAwait(false));
            }
            finally
            {
                gate.Release();
            }
        }).ToList();
        foreach (var (item, hash) in await Task.WhenAll(checks).ConfigureAwait(false))
        {
            if (hash is null)
            {
                missing.Add(item.Address);
            }
            else if (!string.Equals(hash, item.Address, StringComparison.OrdinalIgnoreCase))
            {
                mismatches.Add(new HashMismatch(item.Address, hash));
            }
        }

        var action = missing.Count + mismatches.Count > 0 ? IntegrityAction.Notify : IntegrityAction.None;
        return new IntegritySampleReport(
            listed, chosen.Count,
            [.. missing.Order(StringComparer.Ordinal)],
            [.. mismatches.OrderBy(m => m.Address, StringComparer.Ordinal)],
            action, clock.GetUtcNow());
    }
}
