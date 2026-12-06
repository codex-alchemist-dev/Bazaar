using Bazaar.Degradation;
using Bazaar.Server.Hive.Abstractions;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Hive;

// Fail-closed stand-ins for the durable Hive stores when the host has no database (owner, 2026-12-06: no in-memory fallback in a
// default install). Nothing transfers and nothing is kept in memory; every write throws PartUnavailableException, which the wire and
// copy paths turn into an "unavailable" answer.

/// <summary>Names a Hive part that has no durable store and reports it to health. Resolution-time, never throws.</summary>
public static class HiveDegradation
{
    /// <summary>The module id used on health entries.</summary>
    public const string Module = "hive";

    /// <summary>What the durable stores need: a database, through the Hive Postgres provider.</summary>
    public const string DurableStoreNeed = "a database (NpgsqlDataSource) and the Hive Postgres provider";

    /// <summary>Builds the degraded part for <paramref name="part"/> and reports it when a health sink is registered.</summary>
    public static DegradedPart Report(IServiceProvider sp, string part)
    {
        ArgumentNullException.ThrowIfNull(sp);
        DegradedPart degraded = new(Module, part, [DurableStoreNeed]);
        sp.GetService<IDegradedParts>()?.Report(degraded.Module, degraded.Part, degraded.Missing);
        return degraded;
    }
}

/// <summary>
/// <see cref="IHiveGrantStore"/> for a host with no database and no settings store. No grant exists, so nothing transfers; adding
/// or removing one throws <see cref="PartUnavailableException"/>.
/// </summary>
public sealed class UnavailableHiveGrantStore(DegradedPart part) : IHiveGrantStore
{
    /// <summary>The degraded part, for health.</summary>
    public DegradedPart Part { get; } = part ?? throw new ArgumentNullException(nameof(part));

    /// <inheritdoc />
    public Task<bool> IsGrantedAsync(string fromProject, string toProject, HiveKind kind, CancellationToken ct) => Task.FromResult(false);

    /// <inheritdoc />
    public Task<IReadOnlyList<HiveGrant>> ListAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<HiveGrant>>([]);

    /// <inheritdoc />
    public Task AddAsync(HiveGrant grant, CancellationToken ct) => Task.FromException(new PartUnavailableException(Part));

    /// <inheritdoc />
    public Task<bool> RemoveAsync(string fromProject, string toProject, HiveKind kind, CancellationToken ct) =>
        Task.FromException<bool>(new PartUnavailableException(Part));
}

/// <summary>
/// <see cref="IHiveCopyLedger"/> for a host with no database. It holds nothing: reads are empty, a held or written copy throws
/// <see cref="PartUnavailableException"/>, so no copy is made that could not be recorded.
/// </summary>
public sealed class UnavailableHiveCopyLedger(DegradedPart part) : IHiveCopyLedger
{
    /// <summary>The degraded part, for health.</summary>
    public DegradedPart Part { get; } = part ?? throw new ArgumentNullException(nameof(part));

    /// <inheritdoc />
    public Task AddPendingAsync(HivePendingCopy pending, CancellationToken ct) => Task.FromException(new PartUnavailableException(Part));

    /// <inheritdoc />
    public Task<IReadOnlyList<HivePendingCopy>> ListPendingAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<HivePendingCopy>>([]);

    /// <inheritdoc />
    public Task<bool> RemovePendingAsync(Guid id, CancellationToken ct) => Task.FromResult(false);

    /// <inheritdoc />
    public Task RecordCopyAsync(HiveCopyRecord record, CancellationToken ct) => Task.FromException(new PartUnavailableException(Part));

    /// <inheritdoc />
    public Task<IReadOnlyList<HiveCopyRecord>> ListCopiesAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<HiveCopyRecord>>([]);

    /// <inheritdoc />
    public Task<IReadOnlyList<HiveCopyRecord>> MarkRevokedAsync(string fromProject, string toProject, HiveKind kind, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<HiveCopyRecord>>([]);
}
