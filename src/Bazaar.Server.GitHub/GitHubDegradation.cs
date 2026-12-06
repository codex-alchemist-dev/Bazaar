using Bazaar.Degradation;
using Bazaar.Server.GitHub.Adapter;
using Bazaar.Server.GitHub.Ingress;

namespace Bazaar.Server.GitHub;

/// <summary>Names a GitHub part that has no durable store and reports it to health. Resolution-time, never throws.</summary>
public static class GitHubDegradation
{
    /// <summary>What the durable stores need: a database, through the GitHub Postgres provider.</summary>
    public const string DurableStoreNeed = "a database (NpgsqlDataSource) and the GitHub Postgres provider";

    /// <summary>Builds the degraded part for <paramref name="part"/> and reports it when a health sink is registered.</summary>
    public static DegradedPart Report(IServiceProvider sp, string part)
    {
        ArgumentNullException.ThrowIfNull(sp);
        DegradedPart degraded = new("github", part, [DurableStoreNeed]);
        (sp.GetService(typeof(IDegradedParts)) as IDegradedParts)?.Report(degraded.Module, degraded.Part, degraded.Missing);
        return degraded;
    }
}

/// <summary>
/// <see cref="IGitHubRateState"/> for a host with no database (owner, 2026-12-06: no in-memory fallback in a default install, and the
/// rate state fails closed). No window is known and none can be kept: a read throws <see cref="PartUnavailableException"/>, which the
/// adapter turns into a refusal before the request is sent (an unknown window is not "free"); a write throws too, and the adapter
/// treats a failed write-back as "not kept" so a call that already succeeded is never failed by it.
/// </summary>
public sealed class UnavailableGitHubRateState(DegradedPart part) : IGitHubRateState
{
    /// <summary>The degraded part, for health.</summary>
    public DegradedPart Part { get; } = part ?? throw new ArgumentNullException(nameof(part));

    /// <inheritdoc />
    public Task<GitHubRateSnapshot?> GetAsync(long installationId, CancellationToken cancellationToken) =>
        Task.FromException<GitHubRateSnapshot?>(new PartUnavailableException(Part));

    /// <inheritdoc />
    public Task SetAsync(long installationId, GitHubRateSnapshot snapshot, CancellationToken cancellationToken) =>
        Task.FromException(new PartUnavailableException(Part));
}

/// <summary>
/// <see cref="IGitHubDeliveryStore"/> for a host with no database. Nothing is known as processed and marking throws
/// <see cref="PartUnavailableException"/>, so no event is consumed that could not be remembered. The events poller is off without
/// the durable sink the Postgres provider registers.
/// </summary>
public sealed class UnavailableGitHubDeliveryStore(DegradedPart part) : IGitHubDeliveryStore
{
    /// <summary>The degraded part, for health.</summary>
    public DegradedPart Part { get; } = part ?? throw new ArgumentNullException(nameof(part));

    /// <inheritdoc />
    public Task<bool> IsProcessedAsync(string source, string deliveryId, CancellationToken cancellationToken) => Task.FromResult(false);

    /// <inheritdoc />
    public Task MarkProcessedAsync(string source, string deliveryId, string eventName, DateTimeOffset now, CancellationToken cancellationToken) =>
        Task.FromException(new PartUnavailableException(Part));
}
