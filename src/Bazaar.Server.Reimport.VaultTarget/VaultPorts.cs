using Cdax.Core;

namespace Bazaar.Server.Reimport.VaultTarget;

/// <summary>
/// The git operations the Vault re-import needs besides the merge itself, which only <c>IVaultWriter</c> does (doc 76 section 6.5, doc 18).
/// An adapter over the git provider implements it (<c>Bazaar.Server.Reimport.VaultTarget.Git</c>). It never merges into the main checkout.
/// </summary>
public interface IVaultImportBranches
{
    /// <summary>The commit at the head of the Vault.</summary>
    ValueTask<string> HeadAsync(CancellationToken ct);

    /// <summary>The text of <paramref name="path"/> at <paramref name="commit"/>, or null when the file did not exist there.</summary>
    ValueTask<string?> ReadAtAsync(string commit, string path, CancellationToken ct);

    /// <summary>
    /// Creates <paramref name="branch"/> at <paramref name="baseCommit"/>, writes <paramref name="content"/> to <paramref name="path"/> there,
    /// commits it as <paramref name="author"/> and returns the commit. The branch is kept: a conflict keeps both versions (doc 18 point 5).
    /// </summary>
    ValueTask<string> CreateImportBranchAsync(string branch, string baseCommit, string path, string content, Principal author, string message, CancellationToken ct);
}

/// <summary>
/// Doc 18's merge-approval rule as the re-import sees it: <c>vault.merge_approval_paths</c> (default the Constitution) need the owner's
/// approval before a change lands, even when the merge is clean (doc 76 section 6.5).
/// </summary>
public interface IVaultMergePolicy
{
    /// <summary>True when a change to <paramref name="path"/> needs the owner's approval.</summary>
    bool RequiresOwnerApproval(string path);

    /// <summary>True when the owner approved this session's change to <paramref name="path"/>.</summary>
    ValueTask<bool> IsApprovedAsync(Guid sessionId, string path, CancellationToken ct);
}

/// <summary>
/// The default merge policy: every path needs approval and none is approved, so a re-import into the Vault writes nothing until the Vault
/// module's policy is bound (fail closed).
/// </summary>
public sealed class FailClosedVaultMergePolicy : IVaultMergePolicy
{
    /// <inheritdoc />
    public bool RequiresOwnerApproval(string path) => true;

    /// <inheritdoc />
    public ValueTask<bool> IsApprovedAsync(Guid sessionId, string path, CancellationToken ct) => ValueTask.FromResult(false);
}
