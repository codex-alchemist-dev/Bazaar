using Bazaar.Degradation;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Mirror;

/// <summary>Names the Mirror part that has no durable store and reports it to health. Resolution-time, never throws.</summary>
public static class MirrorDegradation
{
    /// <summary>The module id used on health entries.</summary>
    public const string Module = "mirror";

    /// <summary>What the durable store needs: a database, through the Mirror Postgres provider.</summary>
    public const string DurableStoreNeed = "a database (NpgsqlDataSource) and the Mirror Postgres provider";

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
/// <see cref="IMirrorStore"/> for a host with no database (owner, 2026-12-06: no in-memory fallback). It holds nothing: reads are
/// empty, Mirror reads as paused, and every write throws <see cref="PartUnavailableException"/>, so no signal is kept in process memory.
/// </summary>
public sealed class UnavailableMirrorStore(DegradedPart part) : IMirrorStore
{
    /// <summary>The degraded part, for health.</summary>
    public DegradedPart Part { get; } = part ?? throw new ArgumentNullException(nameof(part));

    /// <inheritdoc />
    public Task<bool> AddSignalAsync(MirrorSignal signal, CancellationToken cancellationToken) =>
        Task.FromException<bool>(new PartUnavailableException(Part));

    /// <inheritdoc />
    public Task<IReadOnlyList<MirrorSignal>> ListSignalsAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<MirrorSignal>>([]);

    /// <inheritdoc />
    public Task AddProfileAsync(MirrorProfile profile, CancellationToken cancellationToken) =>
        Task.FromException(new PartUnavailableException(Part));

    /// <inheritdoc />
    public Task<MirrorProfile?> GetLatestProfileAsync(CancellationToken cancellationToken) => Task.FromResult<MirrorProfile?>(null);

    /// <inheritdoc />
    public Task<bool> GetPausedAsync(CancellationToken cancellationToken) => Task.FromResult(true);

    /// <inheritdoc />
    public Task SetPausedAsync(bool paused, CancellationToken cancellationToken) =>
        Task.FromException(new PartUnavailableException(Part));

    /// <inheritdoc />
    public Task<IReadOnlySet<string>> ListSuppressedAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlySet<string>>(new HashSet<string>(StringComparer.Ordinal));

    /// <inheritdoc />
    public Task AddSuppressedAsync(string key, CancellationToken cancellationToken) =>
        Task.FromException(new PartUnavailableException(Part));

    /// <inheritdoc />
    public Task WipeAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
