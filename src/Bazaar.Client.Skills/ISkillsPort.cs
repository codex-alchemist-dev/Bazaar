using Bazaar.Approvals;

namespace Bazaar.Client.Skills;

/// <summary>Where a skill version stands (doc 99 section 3.2). Only an approved version can be loaded by an agent with a grant.</summary>
public enum SkillVersionState
{
    /// <summary>Registered, no effect.</summary>
    Quarantined,

    /// <summary>The owner has read it. Still no effect.</summary>
    Reviewed,

    /// <summary>Owner-signed, bound to the digest.</summary>
    Approved,

    /// <summary>Withdrawn or superseded. No effect.</summary>
    Revoked,
}

/// <summary>One skill version as <c>GET /skills</c> lists it. No skill text.</summary>
/// <param name="Name">The skill name (a Vault folder under <c>skills/</c>).</param>
/// <param name="Digest">64 hex characters over the folder's files.</param>
/// <param name="State">Where it stands.</param>
/// <param name="Source">Who wrote it: <c>owner</c>, <c>external</c> (hard taint) or <c>agent</c> (soft taint).</param>
/// <param name="Description">The one-line description from <c>SKILL.md</c>.</param>
/// <param name="SizeBytes">Total size of the files.</param>
/// <param name="ApprovedBy">The approver, for an approved version.</param>
public sealed record SkillVersionInfo(string Name, string Digest, SkillVersionState State, string Source, string? Description, long SizeBytes, string? ApprovedBy)
{
    /// <summary>The first 12 characters of the digest, for display.</summary>
    public string ShortDigest => Digest.Length > 12 ? Digest[..12] : Digest;
}

/// <summary>One file of a version as the review view shows it. <paramref name="Text"/> is null for a file that is not UTF-8 text.</summary>
public sealed record SkillFileView(string Path, long SizeBytes, string Sha256, string? Text);

/// <summary>The files of one version, as served by <c>GET /skills/{name}/versions/{digest}/files</c>.</summary>
public sealed record SkillFilesView(string Name, string Digest, string Source, IReadOnlyList<SkillFileView> Files);

/// <summary>How the server answered a Skills call.</summary>
public enum SkillsCallStatus
{
    /// <summary>2xx.</summary>
    Ok,

    /// <summary>404 <c>not_found</c>: no such skill, version or folder.</summary>
    NotFound,

    /// <summary>409 <c>wrong_state</c>: the version is not in a state this action starts from.</summary>
    WrongState,

    /// <summary>409 <c>text_changed</c>: the Vault files no longer hash to the digest, so no text is served.</summary>
    TextChanged,

    /// <summary>409 <c>too_large</c> or 400 from register: a size ceiling is broken.</summary>
    TooLarge,

    /// <summary>403 <c>agent_authored_not_allowed</c>: agent-authored skills are off on this server.</summary>
    AgentAuthoredNotAllowed,

    /// <summary>403 <c>not_approved</c>: the signature, key, expiry or nonce was refused.</summary>
    SignatureRefused,

    /// <summary>401, or 403 <c>forbidden</c>: the session is not the owner's.</summary>
    NotOwner,

    /// <summary>400: the request was refused as malformed.</summary>
    BadRequest,

    /// <summary>404 with no Skills error body: the server maps no Skills routes (the optional <c>skills-http</c> component is off).</summary>
    NotServed,

    /// <summary>503 or a transport failure: nothing was changed.</summary>
    Unavailable,
}

/// <summary>A call's status and, for a read, its value.</summary>
public sealed record SkillsResult<T>(SkillsCallStatus Status, T? Value = default)
{
    /// <summary>True for <see cref="SkillsCallStatus.Ok"/>.</summary>
    public bool IsOk => Status == SkillsCallStatus.Ok;
}

/// <summary>
/// The owner-only Skills routes (doc 99 sections 3.7 and 3.8, PROPOSED). Every call is one request; nothing is retried, since a retried approval
/// would replay a signed payload.
/// </summary>
public interface ISkillsPort
{
    /// <summary><c>GET /skills</c>: every version with state and digest.</summary>
    Task<SkillsResult<IReadOnlyList<SkillVersionInfo>>> ListAsync(CancellationToken cancellationToken);

    /// <summary><c>GET /skills/folders</c>: skill folder names in the Vault.</summary>
    Task<SkillsResult<IReadOnlyList<string>>> ListFoldersAsync(CancellationToken cancellationToken);

    /// <summary><c>GET /skills/{name}/versions/{digest}/files</c>: the files, only while they hash to the digest.</summary>
    Task<SkillsResult<SkillFilesView>> GetFilesAsync(string name, string digest, CancellationToken cancellationToken);

    /// <summary><c>POST /skills/{name}/register</c> with the source trust. The value is the digest.</summary>
    Task<SkillsResult<string>> RegisterAsync(string name, string source, CancellationToken cancellationToken);

    /// <summary><c>POST .../review</c>: quarantined to reviewed.</summary>
    Task<SkillsCallStatus> ReviewAsync(string name, string digest, CancellationToken cancellationToken);

    /// <summary><c>POST .../approve</c> with the owner-signed payload.</summary>
    Task<SkillsCallStatus> ApproveAsync(string name, string digest, OwnerPayload payload, byte[] signature, CancellationToken cancellationToken);

    /// <summary><c>POST .../revoke</c>.</summary>
    Task<SkillsCallStatus> RevokeAsync(string name, string digest, CancellationToken cancellationToken);

    /// <summary><c>GET /skills/agents/{agentId}/grants</c>: the skill names granted to one agent.</summary>
    Task<SkillsResult<IReadOnlyList<string>>> ListAgentGrantsAsync(string agentId, CancellationToken cancellationToken);

    /// <summary><c>PUT</c> (grant) or <c>DELETE</c> (remove) <c>/skills/{name}/grants/{agentId}</c>.</summary>
    Task<SkillsCallStatus> SetGrantAsync(string name, string agentId, bool granted, CancellationToken cancellationToken);
}
