using Bazaar.Contracts.Git;

namespace Bazaar.Client.GitGui.ViewModels;

/// <summary>
/// What the merge button shows for one head (doc 52). It is bound to <see cref="HeadSha"/>: an approval request made from this
/// card names that sha, so a force-push after the card was built is refused by the server as <c>head_moved</c>. The card
/// only decides whether the button is on; it signs nothing and calls nothing.
/// </summary>
public sealed record MergeCard(string Provider, string Repo, long Number, string HeadSha, bool CanRequestMerge, string? BlockedReason)
{
    /// <summary>
    /// Builds the card. The button is on only when the PR is open, not a draft, and every check is <c>success</c> or
    /// <c>skipped</c> and reports on this head. A PR with no checks at all passes the check rule: nothing is failing.
    /// </summary>
    public static MergeCard Evaluate(GitPrSummaryDto pr, IReadOnlyList<GitCheckDto> checks)
    {
        ArgumentNullException.ThrowIfNull(pr);
        ArgumentNullException.ThrowIfNull(checks);

        var reason = BlockedReasonFor(pr, checks);
        return new MergeCard(pr.Provider, pr.Repo, pr.Number, pr.HeadSha, reason is null, reason);
    }

    private static string? BlockedReasonFor(GitPrSummaryDto pr, IReadOnlyList<GitCheckDto> checks)
    {
        if (!string.Equals(pr.State, "open", StringComparison.OrdinalIgnoreCase))
        {
            return $"The PR is {pr.State}.";
        }

        if (pr.Draft)
        {
            return "The PR is a draft.";
        }

        foreach (var check in checks)
        {
            if (!string.Equals(check.HeadSha, pr.HeadSha, StringComparison.OrdinalIgnoreCase))
            {
                return $"Check '{check.Name}' reports on an older head.";
            }

            if (!string.Equals(check.State, "success", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(check.State, "skipped", StringComparison.OrdinalIgnoreCase))
            {
                // Plain words for the wire state (doc 101 section 1.1), never the raw value.
                return check.State.ToLowerInvariant() switch
                {
                    "failure" => $"Check '{check.Name}' failed.",
                    "pending" => $"Check '{check.Name}' is still running.",
                    _ => $"Check '{check.Name}' has not passed.",
                };
            }
        }

        return null;
    }
}

/// <summary>
/// Raised when the owner presses merge on an enabled <see cref="MergeCard"/>. It carries what the approval will name. Signing
/// the approval and the wire route come in a later change; nothing here calls the server.
/// </summary>
public sealed class OwnerMergeRequestedEventArgs(string provider, string repo, long number, string headSha) : EventArgs
{
    public string Provider { get; } = provider;

    public string Repo { get; } = repo;

    public long Number { get; } = number;

    public string HeadSha { get; } = headSha;
}

/// <summary>Where a merge attempt stands, for the card under the merge button (doc 52 Client).</summary>
public enum MergeCardState
{
    /// <summary>No attempt yet, or the last attempt was reset.</summary>
    Idle,

    /// <summary>Waiting for the owner's presence check and the device signature.</summary>
    Signing,

    /// <summary>Signed; waiting for the server.</summary>
    Merging,

    /// <summary>The server merged the approved head.</summary>
    Merged,

    /// <summary>409: the head moved after approval. The model reloaded; review the new head and approve again.</summary>
    HeadMoved,

    /// <summary>403: the server refused the approval. No reason is given or shown.</summary>
    NotApproved,

    /// <summary>429: the forge is rate limiting.</summary>
    RateLimited,

    /// <summary>502, another 5xx or no connection: the merge is not known to have happened.</summary>
    Unavailable,

    /// <summary>The owner cancelled or did not pass the presence check. Nothing was signed or sent.</summary>
    Cancelled,

    /// <summary>This device or head cannot sign an approval (no approver injected, no key, no biometric).</summary>
    CannotApprove,

    /// <summary>Signing failed, or the server answered something unusable.</summary>
    Failed,
}
