using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Bazaar.Approvals;
using Bazaar.Server.GitHub.Adapter;
using Bazaar.Server.GitHub.Auth;
using Microsoft.Extensions.Logging;

namespace Bazaar.Server.GitHub.Tests;

public sealed class GitHubAdapterTests
{
    private const long _installation = 77;
    private const string _owner = "codex-alchemist-dev";
    private const string _repo = "bazaar";
    private const string _token = "ghs_TESTONLY_do_not_leak_0123456789";
    private const string _headSha = "a1b2c3d4e5f60718293a4b5c6d7e8f9012345678";
    private const string _oldSha = "0000000000000000000000000000000000000001";

    private const string _pullsPath = "/repos/codex-alchemist-dev/bazaar/pulls";
    private const string _searchPath = "/repos/codex-alchemist-dev/bazaar/pulls?head=codex-alchemist-dev%3Aagent%2Fx&state=open";
    private static readonly string _commitPath = "/repos/codex-alchemist-dev/bazaar/commits/" + _headSha;
    private const string _filesPath = "/repos/codex-alchemist-dev/bazaar/pulls/42/files?per_page=100";

    private static readonly OpenPrRequest _openRequest = new(_installation, _owner, _repo, "agent/x", "main", "Add x", "Body text");
    private static readonly PrRef _pr = new(_installation, _owner, _repo, 42);

    private const string _filesJson =
        """[{"filename": "src/a.cs", "status": "modified", "additions": 3, "deletions": 1, "patch": "@@ -1 +1 @@"}]""";

    private static string PullJson(int number, string sha) =>
        "{\"number\": " + number + ", \"node_id\": \"PR_kwDO" + number + "\", \"draft\": true, \"state\": \"open\", " +
        "\"head\": {\"sha\": \"" + sha + "\", \"ref\": \"agent/x\"}}";

    private sealed record Harness(
        GitHubAdapter Adapter,
        ScriptedHttpHandler Http,
        RecordingTimeProvider Time,
        StubTokenProvider Tokens,
        InMemoryGitHubRateState Rates,
        CapturingLogger<GitHubAdapter> Logs);

    [Theory]
    [InlineData("completed", "failure", PrChecksState.Failing)]
    [InlineData("completed", "cancelled", PrChecksState.Failing)]
    [InlineData("completed", "timed_out", PrChecksState.Failing)]
    [InlineData("completed", "action_required", PrChecksState.Failing)]
    [InlineData("completed", "a_conclusion_added_later", PrChecksState.Failing)]
    [InlineData("in_progress", null, PrChecksState.Pending)]
    [InlineData("queued", null, PrChecksState.Pending)]
    [InlineData("completed", "success", PrChecksState.Passing)]
    [InlineData("completed", "neutral", PrChecksState.Passing)]
    [InlineData("completed", "skipped", PrChecksState.Passing)]
    public async Task Check_runs_map_to_one_state(string status, string? conclusion, PrChecksState expected)
    {
        var h = Build();
        RouteChecks(h, [RunJson("completed", "success"), RunJson(status, conclusion)]);

        Assert.Equal(expected, await h.Adapter.GetChecksStateAsync(_pr, _headSha, CancellationToken.None));
    }

    [Fact]
    public async Task A_commit_with_no_checks_and_no_statuses_has_no_checks()
    {
        var h = Build();
        RouteChecks(h, []);

        Assert.Equal(PrChecksState.NoChecks, await h.Adapter.GetChecksStateAsync(_pr, _headSha, CancellationToken.None));
    }

    [Theory]
    [InlineData("success", PrChecksState.Passing)]
    [InlineData("pending", PrChecksState.Pending)]
    [InlineData("failure", PrChecksState.Failing)]
    [InlineData("error", PrChecksState.Failing)]
    public async Task A_legacy_commit_status_counts_with_the_check_runs(string state, PrChecksState expected)
    {
        var h = Build();
        RouteChecks(h, [RunJson("completed", "success")], state);

        Assert.Equal(expected, await h.Adapter.GetChecksStateAsync(_pr, _headSha, CancellationToken.None));
    }

    [Fact]
    public async Task A_legacy_status_alone_is_enough_to_pass()
    {
        var h = Build();
        RouteChecks(h, [], "success");

        Assert.Equal(PrChecksState.Passing, await h.Adapter.GetChecksStateAsync(_pr, _headSha, CancellationToken.None));
    }

    private static string RunJson(string status, string? conclusion) =>
        "{\"status\": \"" + status + "\", \"conclusion\": " + (conclusion is null ? "null" : "\"" + conclusion + "\"") + "}";

    private static void RouteChecks(Harness h, string[] runs, string? statusState = null)
    {
        h.Http.Route(
            HttpMethod.Get,
            _commitPath + "/check-runs?per_page=100",
            Reply.Json(HttpStatusCode.OK, "{\"total_count\": " + runs.Length + ", \"check_runs\": [" + string.Join(",", runs) + "]}"));
        h.Http.Route(
            HttpMethod.Get,
            _commitPath + "/status",
            Reply.Json(HttpStatusCode.OK, statusState is null
                ? "{\"state\": \"pending\", \"total_count\": 0, \"statuses\": []}"
                : "{\"state\": \"" + statusState + "\", \"total_count\": 1, \"statuses\": [{}]}"));
    }

    private const string _ownerDeviceId = "device-1";
    private static Harness Build(RecordingTimeProvider? time = null)
    {
        var http = new ScriptedHttpHandler();
        var clock = time ?? new RecordingTimeProvider();
        var tokens = new StubTokenProvider(_token);
        var rates = new InMemoryGitHubRateState();
        var logs = new CapturingLogger<GitHubAdapter>();
        var options = new GitHubAdapterOptions { BaseAddress = new Uri("https://api.test/") };
        var adapter = new GitHubAdapter(new HttpClient(http), tokens, rates, options, logs, clock);
        return new Harness(adapter, http, clock, tokens, rates, logs);
    }

    [Fact]
    public async Task An_unavailable_rate_state_refuses_every_call_before_it_is_sent()
    {
        var http = new ScriptedHttpHandler();
        var part = new Bazaar.Degradation.DegradedPart("github", "rate-state", ["a database"]);
        var adapter = new GitHubAdapter(
            new HttpClient(http), new StubTokenProvider(_token), new UnavailableGitHubRateState(part),
            new GitHubAdapterOptions { BaseAddress = new Uri("https://api.test/") }, new CapturingLogger<GitHubAdapter>(), new RecordingTimeProvider());
        http.Route(HttpMethod.Get, _searchPath, Reply.Json(HttpStatusCode.OK, "[]"));
        http.Route(HttpMethod.Post, _pullsPath, Reply.Json(HttpStatusCode.Created, PullJson(42, _headSha)));

        var refused = await Assert.ThrowsAsync<GitHubRateStateUnavailableException>(() => adapter.OpenDraftPrAsync(_openRequest, CancellationToken.None));

        Assert.IsType<Bazaar.Degradation.PartUnavailableException>(refused.InnerException);
        Assert.Empty(http.Requests);
        await Assert.ThrowsAsync<Bazaar.Degradation.PartUnavailableException>(() => new UnavailableGitHubRateState(part).GetAsync(_installation, CancellationToken.None));
        await Assert.ThrowsAsync<Bazaar.Degradation.PartUnavailableException>(
            () => new UnavailableGitHubRateState(part).SetAsync(_installation, new GitHubRateSnapshot(5000, 1, DateTimeOffset.UnixEpoch), CancellationToken.None));
    }

    [Fact]
    public async Task A_readable_state_with_no_snapshot_yet_allows_the_call_and_a_failed_write_back_does_not_fail_it()
    {
        var http = new ScriptedHttpHandler();
        var part = new Bazaar.Degradation.DegradedPart("github", "rate-state", ["a database"]);
        var adapter = new GitHubAdapter(
            new HttpClient(http), new StubTokenProvider(_token), new WriteFailingRateState(part),
            new GitHubAdapterOptions { BaseAddress = new Uri("https://api.test/") }, new CapturingLogger<GitHubAdapter>(), new RecordingTimeProvider());
        http.Route(HttpMethod.Get, _searchPath, Reply.Json(HttpStatusCode.OK, "[]"));
        http.Route(HttpMethod.Post, _pullsPath, Reply.Json(HttpStatusCode.Created, PullJson(42, _headSha)));

        var pr = await adapter.OpenDraftPrAsync(_openRequest, CancellationToken.None);

        Assert.Equal(42, pr.Pr.Number);
    }

    private sealed class WriteFailingRateState(Bazaar.Degradation.DegradedPart part) : IGitHubRateState
    {
        public Task<GitHubRateSnapshot?> GetAsync(long installationId, CancellationToken cancellationToken) => Task.FromResult<GitHubRateSnapshot?>(null);

        public Task SetAsync(long installationId, GitHubRateSnapshot snapshot, CancellationToken cancellationToken) =>
            Task.FromException(new Bazaar.Degradation.PartUnavailableException(part));
    }

    [Fact]
    public async Task Open_creates_a_draft_pr_when_no_open_pr_has_the_head()
    {
        var h = Build();
        h.Http.Route(HttpMethod.Get, _searchPath, Reply.Json(HttpStatusCode.OK, "[]"));
        h.Http.Route(HttpMethod.Post, _pullsPath, Reply.Json(HttpStatusCode.Created, PullJson(42, _headSha)));

        var pr = await h.Adapter.OpenDraftPrAsync(_openRequest, CancellationToken.None);

        Assert.Equal(42, pr.Pr.Number);
        Assert.Equal(_installation, pr.Pr.InstallationId);
        Assert.Equal("PR_kwDO42", pr.NodeId);
        Assert.Equal(_headSha, pr.HeadSha);
        Assert.True(pr.Draft);

        var post = Assert.Single(h.Http.Requests, r => r.Method == "POST");
        Assert.Equal($"Bearer {_token}", post.Authorization);
        using var body = JsonDocument.Parse(post.Body!);
        Assert.True(body.RootElement.GetProperty("draft").GetBoolean());
        Assert.Equal("agent/x", body.RootElement.GetProperty("head").GetString());
        Assert.Equal("main", body.RootElement.GetProperty("base").GetString());
        Assert.Equal("Add x", body.RootElement.GetProperty("title").GetString());

        Assert.Equal(_installation, Assert.Single(h.Tokens.Scopes).InstallationId);
    }

    [Fact]
    public async Task Open_returns_the_existing_pr_without_posting()
    {
        var h = Build();
        h.Http.Route(HttpMethod.Get, _searchPath, Reply.Json(HttpStatusCode.OK, $"[{PullJson(9, _headSha)}]"));

        var pr = await h.Adapter.OpenDraftPrAsync(_openRequest, CancellationToken.None);

        Assert.Equal(9, pr.Pr.Number);
        Assert.Single(h.Http.Requests);
        Assert.DoesNotContain(h.Http.Requests, r => r.Method == "POST");
    }

    [Fact]
    public async Task Conditional_read_sends_etag_and_returns_cached_body_on_304()
    {
        var h = Build();
        h.Http.Route(HttpMethod.Get, _pullsPath + "/42", Reply.Json(HttpStatusCode.OK, PullJson(42, _headSha), ("ETag", "\"pr-1\"")));
        h.Http.Route(HttpMethod.Get, _filesPath, Reply.Json(HttpStatusCode.OK, _filesJson, ("ETag", "\"files-1\"")));
        h.Http.Route(HttpMethod.Get, _pullsPath + "/42", Reply.NotModified("\"pr-1\""));
        h.Http.Route(HttpMethod.Get, _filesPath, Reply.NotModified("\"files-1\""));

        var first = await h.Adapter.GetPrFilesAsync(_pr, _headSha, CancellationToken.None);
        var second = await h.Adapter.GetPrFilesAsync(_pr, _headSha, CancellationToken.None);

        Assert.Equal("src/a.cs", Assert.Single(first).Path);
        var cachedFile = Assert.Single(second);
        Assert.Equal("src/a.cs", cachedFile.Path);
        Assert.Equal("@@ -1 +1 @@", cachedFile.Patch);

        var conditional = h.Http.Requests.Where(r => r.IfNoneMatch is not null).ToList();
        Assert.Equal(2, conditional.Count);
        Assert.Equal("\"pr-1\"", conditional[0].IfNoneMatch);
        Assert.Equal("\"files-1\"", conditional[1].IfNoneMatch);
    }

    [Fact]
    public async Task Forbidden_with_retry_after_waits_then_succeeds()
    {
        var h = Build();
        h.Http.Route(
            HttpMethod.Get,
            _searchPath,
            Reply.Json(HttpStatusCode.Forbidden, """{"message": "You have exceeded a secondary rate limit."}""", ("Retry-After", "2")),
            Reply.Json(HttpStatusCode.OK, "[]"));
        h.Http.Route(HttpMethod.Post, _pullsPath, Reply.Json(HttpStatusCode.Created, PullJson(7, _headSha)));

        var pr = await h.Adapter.OpenDraftPrAsync(_openRequest, CancellationToken.None);

        Assert.Equal(7, pr.Pr.Number);
        Assert.Equal(TimeSpan.FromSeconds(2), Assert.Single(h.Time.Delays));
        Assert.Equal(3, h.Http.Requests.Count);
    }

    [Fact]
    public async Task Rate_limited_429_past_the_inline_wait_raises_with_reset_then_defers_reads_locally()
    {
        var h = Build();
        var reset = h.Time.Now.AddHours(1);
        var resetUnix = reset.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture);
        h.Http.Route(
            HttpMethod.Get,
            _searchPath,
            Reply.Json(
                HttpStatusCode.TooManyRequests,
                """{"message": "API rate limit exceeded"}""",
                ("x-ratelimit-limit", "5000"),
                ("x-ratelimit-remaining", "0"),
                ("x-ratelimit-reset", resetUnix)));

        var first = await Assert.ThrowsAsync<GitHubRateLimitedException>(() => h.Adapter.OpenDraftPrAsync(_openRequest, CancellationToken.None));
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(reset.ToUnixTimeSeconds()), first.ResetAt);
        Assert.Equal(_installation, first.InstallationId);
        Assert.Equal(HttpStatusCode.TooManyRequests, first.StatusCode);
        Assert.Empty(h.Time.Delays);
        Assert.Single(h.Http.Requests);

        // The window is now at 100%, so the next read is deferred without touching GitHub.
        var second = await Assert.ThrowsAsync<GitHubRateLimitedException>(() => h.Adapter.OpenDraftPrAsync(_openRequest, CancellationToken.None));
        Assert.Equal(first.ResetAt, second.ResetAt);
        Assert.Single(h.Http.Requests);
    }

    [Fact]
    public async Task Server_errors_back_off_exponentially_then_succeed()
    {
        var h = Build();
        h.Http.Route(
            HttpMethod.Get,
            _searchPath,
            Reply.Json(HttpStatusCode.ServiceUnavailable, "{}"),
            Reply.Json(HttpStatusCode.BadGateway, "{}"),
            Reply.Json(HttpStatusCode.OK, "[]"));
        h.Http.Route(HttpMethod.Post, _pullsPath, Reply.Json(HttpStatusCode.Created, PullJson(5, _headSha)));

        var pr = await h.Adapter.OpenDraftPrAsync(_openRequest, CancellationToken.None);

        Assert.Equal(5, pr.Pr.Number);
        Assert.Equal([TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2)], h.Time.Delays);
    }

    [Fact]
    public async Task Server_errors_give_up_after_three_retries_with_the_status()
    {
        var h = Build();
        h.Http.Route(
            HttpMethod.Get,
            _searchPath,
            Reply.Json(HttpStatusCode.InternalServerError, """{"message": "boom"}"""),
            Reply.Json(HttpStatusCode.InternalServerError, """{"message": "boom"}"""),
            Reply.Json(HttpStatusCode.InternalServerError, """{"message": "boom"}"""),
            Reply.Json(HttpStatusCode.InternalServerError, """{"message": "boom"}"""));

        var ex = await Assert.ThrowsAsync<GitHubApiException>(() => h.Adapter.OpenDraftPrAsync(_openRequest, CancellationToken.None));

        Assert.Equal(HttpStatusCode.InternalServerError, ex.StatusCode);
        Assert.Equal("boom", ex.GitHubMessage);
        Assert.Equal(4, h.Http.Requests.Count);
        Assert.Equal([TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(4)], h.Time.Delays);
    }

    [Fact]
    public async Task Stale_head_sha_is_rejected_before_the_files_are_read()
    {
        var h = Build();
        h.Http.Route(HttpMethod.Get, _pullsPath + "/42", Reply.Json(HttpStatusCode.OK, PullJson(42, _oldSha)));

        var ex = await Assert.ThrowsAsync<GitHubStaleHeadException>(() => h.Adapter.GetPrFilesAsync(_pr, _headSha, CancellationToken.None));

        Assert.Equal(42, ex.PullNumber);
        Assert.Equal(_headSha, ex.ExpectedHeadSha);
        Assert.Equal(_oldSha, ex.ActualHeadSha);
        Assert.Single(h.Http.Requests);
    }

    [Fact]
    public async Task Token_never_appears_in_exception_text_even_when_github_echoes_it()
    {
        var h = Build();
        h.Http.Route(
            HttpMethod.Get,
            _searchPath,
            Reply.Json(HttpStatusCode.UnprocessableEntity, $$"""{"message": "Validation Failed: bad credential {{_token}}"}"""));

        var ex = await Assert.ThrowsAsync<GitHubApiException>(() => h.Adapter.OpenDraftPrAsync(_openRequest, CancellationToken.None));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, ex.StatusCode);
        Assert.DoesNotContain(_token, ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(_token, ex.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(_token, ex.GitHubMessage ?? string.Empty, StringComparison.Ordinal);
        Assert.Contains("[redacted]", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Review_pins_the_head_sha_and_rejects_unknown_events()
    {
        var h = Build();
        h.Http.Route(HttpMethod.Post, _pullsPath + "/42/reviews", Reply.Json(HttpStatusCode.OK, """{"id": 1}"""));

        await h.Adapter.PostReviewAsync(_pr, new ReviewRequest(_headSha, "COMMENT", "Looks fine"), CancellationToken.None);

        var post = Assert.Single(h.Http.Requests);
        using var body = JsonDocument.Parse(post.Body!);
        Assert.Equal(_headSha, body.RootElement.GetProperty("commit_id").GetString());
        Assert.Equal("COMMENT", body.RootElement.GetProperty("event").GetString());
        Assert.Equal("Looks fine", body.RootElement.GetProperty("body").GetString());

        await Assert.ThrowsAsync<ArgumentException>(() =>
            h.Adapter.PostReviewAsync(_pr, new ReviewRequest(_headSha, "PENDING", "x"), CancellationToken.None));
        Assert.Single(h.Http.Requests);
    }

    [Fact]
    public async Task Files_follow_pagination_links_on_the_configured_host()
    {
        var h = Build();
        h.Http.Route(HttpMethod.Get, _pullsPath + "/42", Reply.Json(HttpStatusCode.OK, PullJson(42, _headSha)));
        h.Http.Route(
            HttpMethod.Get,
            _filesPath,
            Reply.Json(HttpStatusCode.OK, _filesJson, ("Link", "<https://api.test/repos/codex-alchemist-dev/bazaar/pulls/42/files?per_page=100&page=2>; rel=\"next\"")));
        h.Http.Route(
            HttpMethod.Get,
            "/repos/codex-alchemist-dev/bazaar/pulls/42/files?per_page=100&page=2",
            Reply.Json(HttpStatusCode.OK, _filesJson));

        var files = await h.Adapter.GetPrFilesAsync(_pr, _headSha, CancellationToken.None);

        Assert.Equal(2, files.Count);
        Assert.Equal(3, h.Http.Requests.Count);
    }

    [Fact]
    public async Task Pagination_link_off_the_configured_host_is_refused_and_never_fetched()
    {
        var h = Build();
        h.Http.Route(HttpMethod.Get, _pullsPath + "/42", Reply.Json(HttpStatusCode.OK, PullJson(42, _headSha)));
        h.Http.Route(
            HttpMethod.Get,
            _filesPath,
            Reply.Json(HttpStatusCode.OK, _filesJson, ("Link", "<https://evil.example/files>; rel=\"next\"")));

        await Assert.ThrowsAsync<GitHubApiException>(() => h.Adapter.GetPrFilesAsync(_pr, _headSha, CancellationToken.None));

        Assert.All(h.Http.Requests, r => Assert.StartsWith("https://api.test/", r.Url, StringComparison.Ordinal));
        Assert.Equal(2, h.Http.Requests.Count);
    }

    [Fact]
    public async Task Usage_at_70_percent_logs_a_warning_and_the_call_still_succeeds()
    {
        var h = Build();
        var reset = h.Time.Now.AddHours(1).ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture);
        h.Http.Route(
            HttpMethod.Get,
            _searchPath,
            Reply.Json(
                HttpStatusCode.OK,
                "[]",
                ("x-ratelimit-limit", "5000"),
                ("x-ratelimit-remaining", "1400"),
                ("x-ratelimit-reset", reset)));
        h.Http.Route(HttpMethod.Post, _pullsPath, Reply.Json(HttpStatusCode.Created, PullJson(3, _headSha)));

        var pr = await h.Adapter.OpenDraftPrAsync(_openRequest, CancellationToken.None);

        Assert.Equal(3, pr.Pr.Number);
        Assert.Contains(h.Logs.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains("72%", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Reads_defer_locally_at_90_percent_without_calling_github()
    {
        var h = Build();
        await h.Rates.SetAsync(_installation, new GitHubRateSnapshot(5000, 400, h.Time.Now.AddMinutes(30)), CancellationToken.None);

        var ex = await Assert.ThrowsAsync<GitHubRateLimitedException>(() => h.Adapter.OpenDraftPrAsync(_openRequest, CancellationToken.None));

        Assert.Equal(h.Time.Now.AddMinutes(30), ex.ResetAt);
        Assert.Empty(h.Http.Requests);
    }

    [Fact]
    public void Non_https_base_address_is_rejected_because_the_token_travels_in_it()
    {
        var options = new GitHubAdapterOptions { BaseAddress = new Uri("http://api.test/") };

        Assert.Throws<ArgumentException>(() => new GitHubAdapter(
            new HttpClient(new ScriptedHttpHandler()),
            new StubTokenProvider(_token),
            new InMemoryGitHubRateState(),
            options,
            new CapturingLogger<GitHubAdapter>()));
    }
}
