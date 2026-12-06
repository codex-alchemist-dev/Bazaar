using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Degradation;

/// <summary>
/// Names a part whose durable store needs a database and reports it to health (owner, 2026-12-06: with no database a feature
/// degrades; it never keeps its data in process memory). Used by the "Unavailable" stand-ins that a module registers until its
/// Postgres provider replaces them.
/// </summary>
public static class DatabaseDegradation
{
    /// <summary>The need named for a part that stores data in Postgres.</summary>
    public const string Need = "a database (NpgsqlDataSource)";

    /// <summary>
    /// Builds the degraded part for <paramref name="part"/> and reports it when a health sink is registered. Resolution-time; never throws.
    /// </summary>
    /// <param name="sp">The service provider.</param>
    /// <param name="module">The id of the owning module.</param>
    /// <param name="part">The part's name.</param>
    /// <param name="provider">The Postgres provider that supplies the durable store, named in the health reason.</param>
    /// <returns>The degraded part.</returns>
    public static DegradedPart Report(IServiceProvider sp, string module, string part, string provider)
    {
        ArgumentNullException.ThrowIfNull(sp);
        ArgumentException.ThrowIfNullOrWhiteSpace(module);
        ArgumentException.ThrowIfNullOrWhiteSpace(part);
        ArgumentException.ThrowIfNullOrWhiteSpace(provider);
        DegradedPart degraded = new(module, part, [Need + " and the " + provider + " provider"]);
        sp.GetService<IDegradedParts>()?.Report(degraded.Module, degraded.Part, degraded.Missing);
        return degraded;
    }
}
