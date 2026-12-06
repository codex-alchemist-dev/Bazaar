using Bazaar.Degradation;
using Bazaar.OfflineSync;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.OfflineSync;

// Fail-closed stand-ins for the durable offline sync parts when the host has no database (owner, 2026-12-06: no in-memory fallback in
// a default install). The device ack, the outcome record, the merge audit and the write scope commit together (doc 56 section 8,
// item 4), so with no durable store every batch is refused before any write merges; the device keeps its writes queued and retries.

/// <summary>Names an offline sync part that has no durable store and reports it to health. Resolution-time, never throws.</summary>
public static class OfflineSyncDegradation
{
    /// <summary>The module id used on health entries.</summary>
    public const string Module = OfflineSyncModule.ComponentId;

    /// <summary>What the durable parts need: a database, through the offline sync Postgres provider.</summary>
    public const string DurableStoreNeed = "a database (NpgsqlDataSource) and the offline sync Postgres provider";

    /// <summary>Builds the degraded part for <paramref name="part"/> and reports it when a health sink is registered.</summary>
    public static DegradedPart Report(IServiceProvider sp, string part)
    {
        ArgumentNullException.ThrowIfNull(sp);
        DegradedPart degraded = new(Module, part, [DurableStoreNeed]);
        sp.GetService<IDegradedParts>()?.Report(degraded.Module, degraded.Part, degraded.Missing);
        return degraded;
    }
}

/// <summary><see cref="IOfflineSyncStore"/> for a host with no database. Every call throws <see cref="PartUnavailableException"/>, so the batch is refused before anything merges.</summary>
public sealed class UnavailableOfflineSyncStore(DegradedPart part) : IOfflineSyncStore
{
    /// <summary>The degraded part, for health.</summary>
    public DegradedPart Part { get; } = part ?? throw new ArgumentNullException(nameof(part));

    /// <inheritdoc />
    public ValueTask<long> GetAckedSequenceAsync(Guid deviceId, CancellationToken cancellationToken) =>
        ValueTask.FromException<long>(new PartUnavailableException(Part));

    /// <inheritdoc />
    public ValueTask<OfflineWriteOutcome?> FindOutcomeAsync(Guid deviceId, Guid writeId, CancellationToken cancellationToken) =>
        ValueTask.FromException<OfflineWriteOutcome?>(new PartUnavailableException(Part));

    /// <inheritdoc />
    public ValueTask RecordAsync(Guid deviceId, long sequence, OfflineWriteOutcome outcome, CancellationToken cancellationToken) =>
        ValueTask.FromException(new PartUnavailableException(Part));
}

/// <summary><see cref="IOfflineMergeAudit"/> for a host with no database. A record throws <see cref="PartUnavailableException"/>: a merge is never applied unrecorded.</summary>
public sealed class UnavailableOfflineMergeAudit(DegradedPart part) : IOfflineMergeAudit
{
    /// <summary>The degraded part, for health.</summary>
    public DegradedPart Part { get; } = part ?? throw new ArgumentNullException(nameof(part));

    /// <inheritdoc />
    public ValueTask RecordAsync(OfflineWrite write, OfflineWriteOutcome outcome, CancellationToken cancellationToken) =>
        ValueTask.FromException(new PartUnavailableException(Part));
}

/// <summary><see cref="IOfflineWriteScopeFactory"/> for a host with no database. Beginning a scope throws <see cref="PartUnavailableException"/>: no merge runs outside a transaction.</summary>
public sealed class UnavailableOfflineWriteScopeFactory(DegradedPart part) : IOfflineWriteScopeFactory
{
    /// <summary>The degraded part, for health.</summary>
    public DegradedPart Part { get; } = part ?? throw new ArgumentNullException(nameof(part));

    /// <inheritdoc />
    public IOfflineWriteScope Begin(OfflineWrite write) => throw new PartUnavailableException(Part);
}
