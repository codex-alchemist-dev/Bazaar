using Bazaar.Server.Git;
using Bazaar.Server.GitHub.Events;
using Bazaar.Server.GitHub.Pr;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bazaar.Server.GitHub.Ingress;

/// <summary>
/// Reports merged PRs and merged reverts to the neutral <see cref="IForgePrFactObserver"/>s (doc 21, "Merged-PR and revert facts for the
/// outcome ledger", PROPOSED). It runs after the inner sink has stored the event and only for an applied delivery. A failure to notify is
/// logged and never fails the delivery, because a throw would deliver and store the event again.
/// </summary>
public sealed partial class GitHubPrFactEventSink(
    IGitHubEventSink inner, Func<IEnumerable<IForgePrFactObserver>> observers, IGitHubMergedPrLookup lookup, ILogger<GitHubPrFactEventSink>? logger = null) : IGitHubEventSink
{
    private const string _provider = "github";

    private readonly ILogger _logger = (ILogger?)logger ?? NullLogger.Instance;

    /// <inheritdoc />
    public async Task DeliverAsync(GitHubEventDelivery delivery, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(delivery);
        await inner.DeliverAsync(delivery, cancellationToken).ConfigureAwait(false);

        var e = delivery.Event;
        if (!delivery.Apply || e.EventName != "pull_request" || e.Action != "closed" || !e.Merged
            || e.Number is not { } number || string.IsNullOrWhiteSpace(e.RepoFullName))
        {
            return;
        }

        try
        {
            var facts = new List<ForgePrFact>
            {
                new PrMerged(_provider, e.RepoFullName, number, e.UpdatedAt, e.Title ?? string.Empty, e.PrAuthorLogin ?? string.Empty, e.UpdatedAt),
            };
            if (GitHubRevertReference.Parse(e.RepoFullName, e.Title, e.Body) is { } original && original != number
                && await lookup.FindMergedAsync(e.RepoFullName, original, cancellationToken).ConfigureAwait(false) is { } merged)
            {
                facts.Add(new PrReverted(_provider, e.RepoFullName, original, e.UpdatedAt, number, merged.MergedAt));
            }

            foreach (var observer in observers())
            {
                foreach (var fact in facts)
                {
                    try
                    {
                        await observer.OnPrFactAsync(fact, cancellationToken).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        LogFailed(_logger, ex, delivery.DedupeKey);
                    }
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogFailed(_logger, ex, delivery.DedupeKey);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Telling the PR fact observers about GitHub event {DedupeKey} failed; a follower may have missed it.")]
    private static partial void LogFailed(ILogger logger, Exception ex, string dedupeKey);
}
