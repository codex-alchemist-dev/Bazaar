namespace Bazaar.Skills;

/// <summary>Where a skill version stands (docs/design/99-skills-module.md section 3.2). Only <see cref="Approved"/> text can be loaded.</summary>
public enum SkillState
{
    /// <summary>Imported or newly written. No effect.</summary>
    Quarantined,

    /// <summary>The owner has seen the text and the diff against the previous digest. Still no effect.</summary>
    Reviewed,

    /// <summary>Owner-signed, bound to the digest.</summary>
    Approved,

    /// <summary>Withdrawn by the owner, or superseded by a newer digest. No effect.</summary>
    Revoked,
}

/// <summary>Who wrote a skill version (doc 99 section 3.7). Decides the taint label on the loaded text.</summary>
public enum SkillSourceTrust
{
    /// <summary>The owner wrote it.</summary>
    Owner,

    /// <summary>Imported or fetched from outside. Hard taint (doc 15, C06).</summary>
    External,

    /// <summary>An agent wrote it. Soft taint, and it needs <c>skills.allow_agent_authored</c> before it can be reviewed.</summary>
    Agent,
}

/// <summary>One file of a skill folder, as a path relative to <c>skills/&lt;name&gt;/</c> and its bytes.</summary>
public sealed record SkillFile(string Path, byte[] Content);

/// <summary>One immutable version of a skill, identified by its digest. Only the state and the approval fields change.</summary>
public sealed record SkillVersion(
    string Name,
    string Digest,
    long SizeBytes,
    SkillSourceTrust SourceTrust,
    SkillState State,
    string? Description,
    string? ApprovedBy,
    string? ApprovedSignatureRef,
    DateTimeOffset CreatedAt);

/// <summary>One audit row (doc 99 section 3.5). The hash chain lives only in Tabula, so this row carries none.</summary>
public sealed record SkillAuditEntry(string Name, string Digest, string Action, string Actor, DateTimeOffset At);

/// <summary>The audit action names the module writes.</summary>
public static class SkillAuditActions
{
    public const string Register = "register";
    public const string Review = "review";
    public const string Approve = "approve";
    public const string Revoke = "revoke";
    public const string Supersede = "supersede";
    public const string Load = "load";
    public const string LoadRefused = "load_refused";
    public const string Grant = "grant";
    public const string Ungrant = "ungrant";
}
