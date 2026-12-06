using Bazaar.Degradation;
using Bazaar.Server.OutcomeLedger.Abstractions;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.OutcomeLedger;

/// <summary>Names the outcome ledger part that has no durable store and reports it to health. Resolution-time, never throws.</summary>
public static class OutcomeLedgerDegradation
{
    /// <summary>The module id used on health entries.</summary>
    public const string Module = "outcome-ledger";

    /// <summary>What the durable store needs: a database, through the outcome ledger Postgres provider.</summary>
    public const string DurableStoreNeed = "a database (NpgsqlDataSource) and the outcome ledger Postgres provider";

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
/// <see cref="IOutcomeLedgerStore"/> for a host with no database (owner, 2026-12-06: no in-memory fallback). An append throws
/// <see cref="PartUnavailableException"/>, so no outcome is claimed as recorded that was not.
/// </summary>
public sealed class UnavailableOutcomeLedgerStore(DegradedPart part) : IOutcomeLedgerStore
{
    /// <summary>The degraded part, for health.</summary>
    public DegradedPart Part { get; } = part ?? throw new ArgumentNullException(nameof(part));

    /// <inheritdoc />
    public Task<Guid?> AppendAsync(OutcomeRecord resolved, DateTimeOffset recordedAt, CancellationToken cancellationToken) =>
        Task.FromException<Guid?>(new PartUnavailableException(Part));
}
