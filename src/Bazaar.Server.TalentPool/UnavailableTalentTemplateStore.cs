using Bazaar.Degradation;

namespace Bazaar.Server.TalentPool;

/// <summary>Names the Talent Pool module id used on health entries.</summary>
public static class TalentPoolDegradation
{
    /// <summary>The module id (matches the component manifest).</summary>
    public const string Module = "talent-pool";
}

/// <summary>
/// <see cref="ITalentTemplateStore"/> for a host with no database (owner, 2026-12-06: no in-memory fallback). The library is empty
/// and adding a version throws <see cref="PartUnavailableException"/>, so no template is accepted that could not be kept.
/// </summary>
public sealed class UnavailableTalentTemplateStore(DegradedPart part) : ITalentTemplateStore
{
    /// <summary>The degraded part, for health.</summary>
    public DegradedPart Part { get; } = part ?? throw new ArgumentNullException(nameof(part));

    /// <inheritdoc />
    public Task AddAsync(TalentTemplate version, CancellationToken ct) => Task.FromException(new PartUnavailableException(Part));

    /// <inheritdoc />
    public Task<TalentTemplate?> FindAsync(string templateId, int? version, CancellationToken ct) => Task.FromResult<TalentTemplate?>(null);

    /// <inheritdoc />
    public Task<IReadOnlyList<TalentTemplate>> ListLatestAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<TalentTemplate>>([]);

    /// <inheritdoc />
    public Task<IReadOnlyList<TalentTemplate>> ListVersionsAsync(string templateId, CancellationToken ct) => Task.FromResult<IReadOnlyList<TalentTemplate>>([]);
}
