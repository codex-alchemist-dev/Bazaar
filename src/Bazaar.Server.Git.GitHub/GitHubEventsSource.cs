using System.Collections.Concurrent;
using System.Globalization;
using System.Net;

namespace Bazaar.Server.Git.GitHub;

/// <summary>
/// The GitHub Events API and node-id reads (<see cref="IGitHubEventsSource"/>) over the provider's REST transport. Both are reads, so
/// they lease a <see cref="GitOperation.Read"/> credential for the one repository.
/// </summary>
public sealed class GitHubEventsSource : IGitHubEventsSource
{
    private const int _eventsPageSize = 100;

    private readonly GitHubApiClient _api;
    private readonly TimeProvider _time;

    // Per installation scope (0 when none): the moment an exhausted core window resets. A read before it is deferred locally.
    private readonly ConcurrentDictionary<long, DateTimeOffset> _exhaustedUntil = new();

    public GitHubEventsSource(HttpClient http, IGitCredentialSource credentials, GitHubOptions? options = null, TimeProvider? time = null)
    {
        _time = time ?? TimeProvider.System;
        _api = new GitHubApiClient(http, credentials, options ?? new GitHubOptions(), _time);
    }

    /// <inheritdoc />
    public async Task<RepositoryEventsPage> ListRepositoryEventsAsync(RepositoryEventsRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var fullName = request.Owner + "/" + request.Repo;
        EnsureNotExhausted();
        var response = await _api.SendAsync(
            GitOperation.Read,
            fullName,
            HttpMethod.Get,
            GitHubApiClient.RepoPath(fullName, "events"),
            [("per_page", _eventsPageSize.ToString(CultureInfo.InvariantCulture))],
            null,
            cancellationToken,
            request.ETag);
        NoteRateLimit(response);
        return new RepositoryEventsPage(response.NotModified, response.ETag ?? request.ETag, response.PollInterval, response.Body);
    }

    /// <inheritdoc />
    public async Task<string> GetRepositoryNodeIdAsync(string owner, string repo, CancellationToken cancellationToken)
    {
        var fullName = owner + "/" + repo;
        EnsureNotExhausted();
        var response = await _api.SendAsync(
            GitOperation.Read,
            fullName,
            HttpMethod.Get,
            GitHubApiClient.RepoPath(fullName, string.Empty).TrimEnd('/'),
            null,
            null,
            cancellationToken);
        NoteRateLimit(response);
        using var doc = GitHubApiClient.Parse(response.Body, "repository");
        return GitHubMapping.OptionalString(doc.RootElement, "node_id") is { Length: > 0 } nodeId
            ? nodeId
            : throw new GitHubApiException(null, "GitHub repository response had no node id.");
    }

    /// <summary>
    /// Once a response says the core window is spent, reads for that installation wait for the reset instead of spending a request
    /// that would be refused. The deferral surfaces as a rate-limited <see cref="GitHubApiException"/> with the time to wait.
    /// </summary>
    private void EnsureNotExhausted()
    {
        if (_exhaustedUntil.TryGetValue(GitHubInstallationScope.Current ?? 0, out var until) && _time.GetUtcNow() < until)
        {
            throw new GitHubApiException(HttpStatusCode.TooManyRequests, "GitHub reads are deferred until the rate limit resets.", null, until - _time.GetUtcNow());
        }
    }

    private void NoteRateLimit(GitHubResponse response)
    {
        if (response is { RateLimitRemaining: 0, RateLimitReset: { } reset } && reset > _time.GetUtcNow())
        {
            _exhaustedUntil[GitHubInstallationScope.Current ?? 0] = reset;
        }
    }
}
