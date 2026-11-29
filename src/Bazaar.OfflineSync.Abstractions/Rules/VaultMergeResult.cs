namespace Bazaar.Server.OfflineSync.Rules;

/// <summary>What the Vault module did with a push intent (doc 56 section 5, item 8).</summary>
public abstract record VaultMergeResult
{
    /// <summary>The commit landed on the main branch.</summary>
    /// <param name="NewHead">The Vault head after the merge.</param>
    public sealed record Merged(string NewHead) : VaultMergeResult;

    /// <summary>The merge conflicted; the pushed branch is kept and a review item was opened.</summary>
    /// <param name="BranchName">The conflict branch, for example "conflict/&lt;device&gt;/&lt;timestamp&gt;".</param>
    /// <param name="ReviewItemId">The review item that asks a person to decide.</param>
    public sealed record ConflictBranch(string BranchName, string ReviewItemId) : VaultMergeResult;

    /// <summary>The Vault refused the intent.</summary>
    /// <param name="Reason">Why it was refused.</param>
    public sealed record Rejected(string Reason) : VaultMergeResult;
}
