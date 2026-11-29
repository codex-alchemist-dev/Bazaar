using System.Net;
using Bazaar.Server.Git.GitHub.Tests.Support;

namespace Bazaar.Server.Git.GitHub.Tests;

public class GitHubEventsSourceTests
{
    private const string _events = "/repos/octo/hello/events";

    private static (GitHubEventsSource Source, FakeGitHub Http, FakeCredentialSource Credentials) Create()
    {
        var http = new FakeGitHub();
        var credentials = new FakeCredentialSource();
        return (new GitHubEventsSource(new HttpClient(http), credentials, null, new InstantTimeProvider()), http, credentials);
    }

    [Fact]
    public async Task An_unconditional_read_returns_the_body_etag_and_poll_interval()
    {
        var (source, http, credentials) = Create();
        http.Json(HttpMethod.Get, _events, "[]", HttpStatusCode.OK, ("ETag", "\"abc\""), ("X-Poll-Interval", "60"));

        var page = await source.ListRepositoryEventsAsync(new RepositoryEventsRequest("octo", "hello", null), CancellationToken.None);

        Assert.False(page.NotModified);
        Assert.Equal("[]", page.Body);
        Assert.Equal("\"abc\"", page.ETag);
        Assert.Equal(TimeSpan.FromSeconds(60), page.PollInterval);
        var request = Assert.Single(http.Requests);
        Assert.Null(request.IfNoneMatch);
        Assert.Contains("per_page=100", request.Uri.Query, StringComparison.Ordinal);
        var lease = Assert.Single(credentials.Leases);
        Assert.Equal(new RepoRef("github", "octo/hello"), lease.Repo);
        Assert.Equal(GitOperation.Read, lease.Operation);
    }

    [Fact]
    public async Task A_conditional_read_sends_the_etag_and_a_304_is_not_modified()
    {
        var (source, http, _) = Create();
        http.Json(HttpMethod.Get, _events, string.Empty, HttpStatusCode.NotModified, ("X-Poll-Interval", "120"));

        var page = await source.ListRepositoryEventsAsync(new RepositoryEventsRequest("octo", "hello", "\"abc\""), CancellationToken.None);

        Assert.True(page.NotModified);
        Assert.Equal(string.Empty, page.Body);
        Assert.Equal("\"abc\"", page.ETag);
        Assert.Equal(TimeSpan.FromSeconds(120), page.PollInterval);
        Assert.Equal("\"abc\"", Assert.Single(http.Requests).IfNoneMatch);
    }

    [Fact]
    public async Task A_rate_limit_that_cannot_be_waited_out_carries_the_retry_after()
    {
        var (source, http, _) = Create();
        http.Json(HttpMethod.Get, _events, "{}", HttpStatusCode.TooManyRequests, ("Retry-After", "86400"));

        var error = await Assert.ThrowsAsync<GitHubApiException>(
            () => source.ListRepositoryEventsAsync(new RepositoryEventsRequest("octo", "hello", null), CancellationToken.None));

        Assert.NotNull(error.RetryAfter);
    }

    [Fact]
    public async Task The_node_id_is_read_from_the_repository()
    {
        var (source, http, _) = Create();
        http.Json(HttpMethod.Get, "/repos/octo/hello", """{ "id": 1, "node_id": "R_kgDOabc" }""");

        Assert.Equal("R_kgDOabc", await source.GetRepositoryNodeIdAsync("octo", "hello", CancellationToken.None));
    }

    [Fact]
    public async Task A_repository_without_a_node_id_is_an_error()
    {
        var (source, http, _) = Create();
        http.Json(HttpMethod.Get, "/repos/octo/hello", """{ "id": 1 }""");

        await Assert.ThrowsAsync<GitHubApiException>(() => source.GetRepositoryNodeIdAsync("octo", "hello", CancellationToken.None));
    }

    [Fact]
    public void The_installation_scope_nests_and_restores()
    {
        Assert.Null(GitHubInstallationScope.Current);
        using (GitHubInstallationScope.Use(7))
        {
            Assert.Equal(7, GitHubInstallationScope.Current);
            using (GitHubInstallationScope.Use(9))
            {
                Assert.Equal(9, GitHubInstallationScope.Current);
            }

            using (GitHubInstallationScope.Use(0))
            {
                Assert.Equal(7, GitHubInstallationScope.Current);
            }

            Assert.Equal(7, GitHubInstallationScope.Current);
        }

        Assert.Null(GitHubInstallationScope.Current);
    }
}
