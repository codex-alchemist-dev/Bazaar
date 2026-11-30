using System.Globalization;
using Bazaar.RyuseiFuda.Orrery;
using Bazaar.Server.GitHub.Events;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bazaar.Server.GitHub.Ingress;

/// <summary>
/// Operator options that tell RyuseiFuda which project a repository belongs to (<c>Bazaar:GitHub:Ryusei</c>, doc 38 and doc 21).
/// Nothing is mapped by default, so no pull request event reaches a trigger until the operator names the project.
/// </summary>
public sealed class GitHubRyuseiOptions
{
    /// <summary>Maps a repository's <c>owner/name</c> (compared without regard to case) to a project id.</summary>
    public Dictionary<string, Guid> RepositoryProjects { get; init; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The project of a repository, or null when none is mapped.</summary>
    public Guid? ProjectOf(string? repoFullName) =>
        !string.IsNullOrWhiteSpace(repoFullName)
        && RepositoryProjects.FirstOrDefault(pair => string.Equals(pair.Key, repoFullName, StringComparison.OrdinalIgnoreCase)) is { Key: not null } hit
        && hit.Value != Guid.Empty
            ? hit.Value
            : null;
}

/// <summary>
/// Feeds merged, closed and review-requested pull requests to RyuseiFuda triggers (doc 38, closed predicate set; doc 21). It runs
/// after the inner sink has stored the event, publishes only for an event that was applied (an older event is not), and only for a
/// repository mapped to a project. The notice is a hint: a failure to publish is logged and never fails the delivery, because a
/// throw would deliver and store the event again.
/// </summary>
public sealed partial class GitHubRyuseiEventSink(
    IGitHubEventSink inner, Func<IRyuseiExternalEventSink?> ryusei, GitHubRyuseiOptions options, ILogger<GitHubRyuseiEventSink>? logger = null) : IGitHubEventSink
{
    private readonly ILogger _logger = (ILogger?)logger ?? NullLogger.Instance;

    /// <inheritdoc />
    public async Task DeliverAsync(GitHubEventDelivery delivery, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(delivery);
        await inner.DeliverAsync(delivery, cancellationToken).ConfigureAwait(false);

        if (!delivery.Apply || KindOf(delivery.Event) is not { } kind || options.ProjectOf(delivery.Event.RepoFullName) is not { } projectId)
        {
            return;
        }

        var number = delivery.Event.Number is { } n ? n.ToString(CultureInfo.InvariantCulture) : "null";
        try
        {
            // Resolved now, not at start: RyuseiFuda sits on a database that may not be up when the sink is built.
            if (ryusei() is not { } sink)
            {
                return;
            }

            await sink.PublishAsync(
                new RyuseiExternalEvent(kind, projectId, PayloadJson: $"{{\"pr\":{number}}}"), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogFailed(_logger, ex, delivery.DedupeKey);
        }
    }

    /// <summary>The RyuseiFuda event kind of a pull request event, or null when it is not one the predicates read.</summary>
    internal static string? KindOf(GitHubEvent e) =>
        e.EventName == "pull_request"
            ? e.Action switch
            {
                "closed" => e.Merged ? RyuseiExternalEventKinds.PrMerged : RyuseiExternalEventKinds.PrClosed,
                "review_requested" => RyuseiExternalEventKinds.PrReviewRequested,
                _ => null,
            }
            : null;

    [LoggerMessage(Level = LogLevel.Warning, Message = "Publishing GitHub event {DedupeKey} to RyuseiFuda failed; triggers may have missed it.")]
    private static partial void LogFailed(ILogger logger, Exception ex, string dedupeKey);
}
