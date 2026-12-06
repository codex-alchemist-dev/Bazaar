using Bazaar.Degradation;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.ReaderSessions;

/// <summary>Names the reader sessions part that has no durable store and reports it to health. Resolution-time, never throws.</summary>
public static class ReaderSessionsDegradation
{
    /// <summary>The module id used on health entries.</summary>
    public const string Module = "reader-sessions";

    /// <summary>What the durable scratch store needs: a database, through the Reader Sessions Postgres provider.</summary>
    public const string DurableStoreNeed = "a database (NpgsqlDataSource) and the Reader Sessions Postgres provider";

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
/// <see cref="IReaderScratchStore"/> for a host with no database (owner, 2026-12-06: no in-memory fallback; doc 15 "Reader sessions
/// code layout": the Postgres provider replaces the in-memory scratch store). Nothing is held. A put throws
/// <see cref="PartUnavailableException"/>, so a reader session refuses to start; a read finds nothing; a purge has nothing to remove.
/// </summary>
public sealed class UnavailableReaderScratchStore(DegradedPart part) : IReaderScratchStore
{
    /// <summary>The degraded part, for health.</summary>
    public DegradedPart Part { get; } = part ?? throw new ArgumentNullException(nameof(part));

    /// <inheritdoc />
    public Task PutAsync(Guid sessionId, string key, string value, CancellationToken ct) =>
        Task.FromException(new PartUnavailableException(Part));

    /// <inheritdoc />
    public Task<string?> GetAsync(Guid sessionId, string key, CancellationToken ct) => Task.FromResult<string?>(null);

    /// <inheritdoc />
    public Task PurgeAsync(Guid sessionId, CancellationToken ct) => Task.CompletedTask;
}
