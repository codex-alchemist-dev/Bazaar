using Bazaar.Contracts.Wire;
using Bazaar.Contracts.Wire.Codec;
using Bazaar.Server.GitHub.Adapter;
using Bazaar.Server.Wire.Connection;

namespace Bazaar.Server.GitHub.Wire;

/// <summary>Shared rules of the PR wire handlers: owner only, schema errors, and GitHub failures.</summary>
internal static class PrWireSupport
{
    /// <summary>Only the owner principal reaches a PR message. Anyone else gets <c>not_found</c>, as the board does. Agents never do.</summary>
    public static bool IsOwner(WireRequestContext context) => context.Connection.Principal.Kind == "owner";

    public static bool TryDecode<T>(WireRequestContext context, out T request, out WireReply? failure)
        where T : class
    {
        try
        {
            request = context.Payload<T>();
            failure = null;
            return true;
        }
        catch (WireFormatException)
        {
            request = null!;
            failure = WireReply.Fail(WireErrorCodes.BadRequest, "The request does not fit its schema.");
            return false;
        }
    }

    /// <summary>
    /// Whether <paramref name="error"/> is a forge or GitHub call failure the wire answers with a fixed error: the legacy adapter's
    /// <see cref="GitHubApiException"/> (still used by the merge path), the provider's, or a neutral forge refusal.
    /// </summary>
    public static bool IsGitHubFailure(Exception error) =>
        error is GitHubApiException or Git.GitHub.GitHubApiException or Git.ForgeNotFoundException or Git.ForgeRateLimitedException;

    /// <summary>Maps a GitHub failure to a wire error: rate limits keep their retry time, anything else is internal.</summary>
    public static WireReply MapGitHubFailure(Exception error, TimeProvider time) => error switch
    {
        GitHubRateLimitedException limited => RateLimited((limited.ResetAt - time.GetUtcNow()).TotalMilliseconds),
        Git.GitHub.GitHubApiException { RetryAfter: { } wait } => RateLimited(wait.TotalMilliseconds),
        Git.ForgeRateLimitedException { RetryAfter: { } wait } => RateLimited(wait.TotalMilliseconds),
        Git.ForgeRateLimitedException => RateLimited(0),
        _ => WireReply.Fail(WireErrorCodes.Internal, "GitHub could not be reached."),
    };

    private static WireReply RateLimited(double retryAfterMilliseconds) => WireReply.Fail(
        WireErrorCodes.RateLimited,
        "GitHub is rate limiting this installation.",
        (int)Math.Clamp(retryAfterMilliseconds, 1000, int.MaxValue));
}
