using Bazaar.Degradation;

namespace Bazaar.Skills;

/// <summary>Names the Skills module id used on health entries.</summary>
public static class SkillsDegradation
{
    /// <summary>The module id (matches the component manifest).</summary>
    public const string Module = "skills";
}

/// <summary>
/// <see cref="ISkillStore"/> for a host with no database (owner, 2026-12-06: no in-memory fallback). Nothing is granted or approved, so no agent
/// sees or loads a skill; any write throws <see cref="PartUnavailableException"/>, so nothing is accepted that could not be kept.
/// </summary>
public sealed class UnavailableSkillStore(DegradedPart part) : ISkillStore
{
    /// <summary>The degraded part, for health.</summary>
    public DegradedPart Part { get; } = part ?? throw new ArgumentNullException(nameof(part));

    /// <inheritdoc />
    public Task<bool> AddVersionAsync(SkillVersion version, string actor, CancellationToken cancellationToken) => Task.FromException<bool>(new PartUnavailableException(Part));

    /// <inheritdoc />
    public Task<SkillVersion?> FindAsync(string name, string digest, CancellationToken cancellationToken) => Task.FromResult<SkillVersion?>(null);

    /// <inheritdoc />
    public Task<SkillVersion?> FindApprovedAsync(string name, CancellationToken cancellationToken) => Task.FromResult<SkillVersion?>(null);

    /// <inheritdoc />
    public Task<IReadOnlyList<SkillVersion>> ListAsync(string? name, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<SkillVersion>>([]);

    /// <inheritdoc />
    public Task<bool> TransitionAsync(
        string name, string digest, IReadOnlyCollection<SkillState> allowedFrom, SkillState target, string actor, string? approvedSignatureRef, CancellationToken cancellationToken) =>
        Task.FromException<bool>(new PartUnavailableException(Part));

    /// <inheritdoc />
    public Task AppendAuditAsync(SkillAuditEntry entry, CancellationToken cancellationToken) => Task.FromException(new PartUnavailableException(Part));

    /// <inheritdoc />
    public Task<IReadOnlyList<SkillAuditEntry>> ListAuditAsync(string name, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<SkillAuditEntry>>([]);

    /// <inheritdoc />
    public Task GrantAsync(Guid agentId, string name, string actor, CancellationToken cancellationToken) => Task.FromException(new PartUnavailableException(Part));

    /// <inheritdoc />
    public Task UngrantAsync(Guid agentId, string name, string actor, CancellationToken cancellationToken) => Task.FromException(new PartUnavailableException(Part));

    /// <inheritdoc />
    public Task<IReadOnlyList<string>> ListGrantsAsync(Guid agentId, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<string>>([]);
}
