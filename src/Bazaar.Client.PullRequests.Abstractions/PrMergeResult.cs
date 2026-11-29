using Bazaar.Contracts.Git;

namespace Bazaar.Client.PullRequests;

/// <summary>How the neutral merge route (doc 52) answered a merge.</summary>
public enum PrMergeOutcome
{
    /// <summary>200: the squash merge happened.</summary>
    Merged,

    /// <summary>409 <c>head_moved</c>: the head moved. The owner must re-approve against the current sha.</summary>
    HeadMoved,

    /// <summary>403 <c>merge_not_approved</c>: signature, nonce, expiry, args, head or checks were refused. The route says nothing more.</summary>
    NotApproved,

    /// <summary>404: unknown provider, repository or PR.</summary>
    NotFound,

    /// <summary>429: the forge rate-limited the call.</summary>
    RateLimited,

    /// <summary>Any other refusal or an outage.</summary>
    Unavailable,
}

/// <summary>The outcome of a merge, with the current head for <see cref="PrMergeOutcome.HeadMoved"/>.</summary>
/// <param name="Outcome">What happened.</param>
/// <param name="HeadSha">The PR's current head sha for a moved head, else null.</param>
/// <param name="Message">Short text for the owner, or null.</param>
public sealed record PrMergeResult(PrMergeOutcome Outcome, string? HeadSha = null, string? Message = null);

/// <summary>
/// Sends the owner-signed merge to the neutral route <c>POST /git/{provider}/repos/{owner}/{repo}/prs/{n}/merge</c> (doc 52) and
/// maps its answer. The host binds it over its authenticated HTTP surface; the phone never calls a forge.
/// </summary>
public interface IPrMergeTransport
{
    /// <summary>Posts the request. Transport failures are returned as <see cref="PrMergeOutcome.Unavailable"/>, never thrown.</summary>
    Task<PrMergeResult> SendAsync(string provider, string repoFullName, long number, GitMergeRequestDto request, CancellationToken cancellationToken);
}
