namespace Bazaar.Skills;

/// <summary>
/// Where the skill digests, states and grants live (doc 99 section 3.5). The Vault holds the text; this holds no skill text.
/// A state change and its audit row are written together, so an approval can never exist without its audit entry.
/// </summary>
public interface ISkillStore
{
    /// <summary>
    /// Adds a version in <see cref="SkillState.Quarantined"/>. Returns false when that digest already exists for the name. A new digest
    /// revokes every other approved or reviewed version of the name (reason <see cref="SkillAuditActions.Supersede"/>), so an approval never carries over.
    /// </summary>
    Task<bool> AddVersionAsync(SkillVersion version, string actor, CancellationToken cancellationToken);

    /// <summary>One version, or null.</summary>
    Task<SkillVersion?> FindAsync(string name, string digest, CancellationToken cancellationToken);

    /// <summary>The approved version of the name, or null when none is approved.</summary>
    Task<SkillVersion?> FindApprovedAsync(string name, CancellationToken cancellationToken);

    /// <summary>Every version of every skill (or of one name), newest first.</summary>
    Task<IReadOnlyList<SkillVersion>> ListAsync(string? name, CancellationToken cancellationToken);

    /// <summary>
    /// Moves a version to <paramref name="target"/> when it is in one of <paramref name="allowedFrom"/>, and writes the audit row in the same transaction.
    /// Approval fields are stored for <see cref="SkillState.Approved"/>. Returns false when the version is missing or not in an <paramref name="allowedFrom"/> state.
    /// </summary>
    Task<bool> TransitionAsync(
        string name, string digest, IReadOnlyCollection<SkillState> allowedFrom, SkillState target, string actor, string? approvedSignatureRef, CancellationToken cancellationToken);

    /// <summary>Appends one audit row (loads, refused loads, grants).</summary>
    Task AppendAuditAsync(SkillAuditEntry entry, CancellationToken cancellationToken);

    /// <summary>Audit rows for a name, oldest first.</summary>
    Task<IReadOnlyList<SkillAuditEntry>> ListAuditAsync(string name, CancellationToken cancellationToken);

    /// <summary>Grants a skill to an agent. Idempotent. Writes an audit row.</summary>
    Task GrantAsync(Guid agentId, string name, string actor, CancellationToken cancellationToken);

    /// <summary>Removes a grant. Writes an audit row when a grant existed.</summary>
    Task UngrantAsync(Guid agentId, string name, string actor, CancellationToken cancellationToken);

    /// <summary>The skill names granted to the agent. Empty when nothing was granted: grants are off by default.</summary>
    Task<IReadOnlyList<string>> ListGrantsAsync(Guid agentId, CancellationToken cancellationToken);
}

/// <summary>Reads skill folders from the Vault working tree (<c>skills/&lt;name&gt;/</c>). Files are never executed.</summary>
public interface ISkillFileSource
{
    /// <summary>The skill folder names that exist.</summary>
    Task<IReadOnlyList<string>> ListNamesAsync(CancellationToken cancellationToken);

    /// <summary>
    /// The files of one skill, or null when the folder does not exist. A file longer than <paramref name="maxFileBytes"/> is returned
    /// cut to one byte more than the limit, and the folder stops at <paramref name="maxFiles"/> + 1 files, so the ceiling check fails
    /// without the whole file being read.
    /// </summary>
    Task<IReadOnlyList<SkillFile>?> ReadAsync(string name, long maxFileBytes, int maxFiles, CancellationToken cancellationToken);
}
