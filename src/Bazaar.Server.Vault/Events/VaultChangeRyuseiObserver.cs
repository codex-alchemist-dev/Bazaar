using Bazaar.RyuseiFuda.Orrery;
using Bazaar.Server.Git;
using Bazaar.Server.Projects;
using Bazaar.Server.Vault.Writes;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bazaar.Server.Vault.Events;

/// <summary>
/// Tells RyuseiFuda which Vault documents a landed commit changed, so a <c>vault.changed</c> trigger can fire (doc 38, closed
/// predicate set; doc 18). It runs the writer's existing observer (the index catch-up) first and unchanged, then lists the commit's
/// files. A document under <c>projects/&lt;slug&gt;/</c> belongs to that project (doc 93); every other path belongs to no project and
/// is not published, because triggers are scoped to a project. The notice is a hint: a failure here is logged and never fails the
/// commit, and nothing replays it.
/// </summary>
public sealed partial class VaultChangeRyuseiObserver(
    IVaultCommitObserver? inner,
    Func<string, string, CancellationToken, Task<IReadOnlyList<DiffEntry>>> diff,
    Func<IRyuseiExternalEventSink?> sinkFactory,
    Func<IProjectStore?> projectsFactory,
    int maxEventsPerCommit = VaultChangeRyuseiObserver.DefaultMaxEventsPerCommit,
    ILogger? logger = null) : IVaultCommitObserver
{
    /// <summary>Documents published for one commit at most, so a bulk import cannot flood the triggers.</summary>
    public const int DefaultMaxEventsPerCommit = 200;

    private const string _projectsPrefix = "projects/";

    private readonly ILogger _logger = logger ?? NullLogger.Instance;

    /// <inheritdoc />
    public async Task OnCommitAsync(string oldCommit, string newCommit, CancellationToken ct)
    {
        if (inner is not null)
        {
            await inner.OnCommitAsync(oldCommit, newCommit, ct).ConfigureAwait(false);
        }

        try
        {
            // Resolved now, not at start: the sink and the project store may sit on a database that is not up yet, and a failure to
            // resolve them is a failed notice (logged), never a failed commit.
            if (sinkFactory() is not { } sink || projectsFactory() is not { } projects)
            {
                return;
            }

            var changes = await diff(oldCommit, newCommit, ct).ConfigureAwait(false);
            var projectBySlug = new Dictionary<string, Guid?>(StringComparer.Ordinal);
            var published = 0;
            foreach (var path in changes.Select(entry => entry.Path).Distinct(StringComparer.Ordinal))
            {
                if (SlugOf(path) is not { } slug)
                {
                    continue;
                }

                if (!projectBySlug.TryGetValue(slug, out var projectId))
                {
                    projectId = (await projects.GetAsync(slug, ct).ConfigureAwait(false))?.Id;
                    projectBySlug[slug] = projectId;
                }

                if (projectId is not { } id)
                {
                    continue;
                }

                if (published >= maxEventsPerCommit)
                {
                    LogCapped(_logger, newCommit, maxEventsPerCommit);
                    break;
                }

                await sink.PublishAsync(new RyuseiExternalEvent(RyuseiExternalEventKinds.VaultChanged, id, VaultPath: path), ct).ConfigureAwait(false);
                published++;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogFailed(_logger, ex, newCommit);
        }
    }

    /// <summary>The project slug of a path under <c>projects/&lt;slug&gt;/</c>, or null for any other path.</summary>
    internal static string? SlugOf(string path)
    {
        if (!path.StartsWith(_projectsPrefix, StringComparison.Ordinal))
        {
            return null;
        }

        var rest = path[_projectsPrefix.Length..];
        var slash = rest.IndexOf('/', StringComparison.Ordinal);
        return slash > 0 ? rest[..slash] : null;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Vault change notice for commit {Commit} failed; RyuseiFuda triggers may have missed it.")]
    private static partial void LogFailed(ILogger logger, Exception ex, string commit);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Vault commit {Commit} changed more than {Max} documents; the rest were not published to RyuseiFuda.")]
    private static partial void LogCapped(ILogger logger, string commit, int max);
}
