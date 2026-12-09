using Bazaar.Server.Identity.GitHubApp;
using Bazaar.Server.Verification;

namespace Bazaar.Server.GitHub.Ingress;

/// <summary>
/// Hands opened and updated pull requests to server-side verification (doc 17, Verification). It runs after the inner sink has stored the event,
/// so a verification failure to queue leaves the event unprocessed and delivered again; queuing is idempotent per head commit. Nothing about
/// the build lives here: it only translates a GitHub event into the forge-neutral <see cref="PullRequestEvent"/>.
/// </summary>
public sealed class PullRequestVerificationEventSink(IGitHubEventSink inner, IPullRequestVerificationTrigger trigger, Uri? webBase = null) : IGitHubEventSink
{
    private static readonly HashSet<string> _actions = new(StringComparer.Ordinal) { "opened", "synchronize", "reopened", "ready_for_review" };

    /// <inheritdoc />
    public async Task DeliverAsync(GitHubEventDelivery delivery, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(delivery);
        await inner.DeliverAsync(delivery, cancellationToken).ConfigureAwait(false);

        var e = delivery.Event;
        if (delivery.Apply
            && e.EventName == "pull_request"
            && e.Action is { } action && _actions.Contains(action)
            && !e.Merged
            && e.PrState is not "closed"
            && e is { Number: { } number, HeadSha.Length: > 0, BaseRef.Length: > 0, RepoFullName.Length: > 0 })
        {
            await trigger.TriggerAsync(
                new PullRequestEvent(e.RepoFullName, new Uri(webBase ?? GitHubEndpointSettings.DefaultWebBaseAddress, $"{e.RepoFullName}.git").AbsoluteUri, number, e.BaseRef, e.HeadSha, [$"refs/pull/{number}/head"]),
                cancellationToken).ConfigureAwait(false);
        }
    }
}
