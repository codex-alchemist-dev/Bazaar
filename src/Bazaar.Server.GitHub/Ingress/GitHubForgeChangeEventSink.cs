using Bazaar.Server.Git;
using Bazaar.Server.GitHub.Events;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bazaar.Server.GitHub.Ingress;

/// <summary>
/// Reports merged pull requests and finished CI runs to the neutral <see cref="IForgeChangeObserver"/>s (doc 25 Digital Twin sources).
/// It runs after the inner sink has stored the event and only for an event that was applied. A failure to notify is logged and never
/// fails the delivery, because a throw would deliver and store the event again.
/// </summary>
public sealed partial class GitHubForgeChangeEventSink(
    IGitHubEventSink inner, Func<IEnumerable<IForgeChangeObserver>> observers, ILogger<GitHubForgeChangeEventSink>? logger = null) : IGitHubEventSink
{
    private const string _provider = "github";

    private readonly ILogger _logger = (ILogger?)logger ?? NullLogger.Instance;

    /// <inheritdoc />
    public async Task DeliverAsync(GitHubEventDelivery delivery, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(delivery);
        await inner.DeliverAsync(delivery, cancellationToken).ConfigureAwait(false);

        if (!delivery.Apply || KindOf(delivery.Event) is not { } kind || string.IsNullOrWhiteSpace(delivery.Event.RepoFullName))
        {
            return;
        }

        var change = new ForgeChange(_provider, delivery.Event.RepoFullName, kind, delivery.Event.UpdatedAt);
        try
        {
            foreach (var observer in observers())
            {
                try
                {
                    await observer.OnForgeChangeAsync(change, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    LogFailed(_logger, ex, delivery.DedupeKey);
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogFailed(_logger, ex, delivery.DedupeKey);
        }
    }

    /// <summary>The forge change an event stands for, or null when the Twin has no use for it.</summary>
    internal static ForgeChangeKind? KindOf(GitHubEvent e) => e.EventName switch
    {
        "pull_request" when e.Action == "closed" && e.Merged => ForgeChangeKind.PullRequestMerged,
        "check_run" or "check_suite" when e.Action == "completed" => ForgeChangeKind.CiCompleted,
        _ => null,
    };

    [LoggerMessage(Level = LogLevel.Warning, Message = "Telling the forge change observers about GitHub event {DedupeKey} failed; a follower may have missed it.")]
    private static partial void LogFailed(ILogger logger, Exception ex, string dedupeKey);
}
