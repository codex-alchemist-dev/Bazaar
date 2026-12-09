using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Bazaar.Server.StatusIncidents.Abstractions;
using Cdax.Core;
using Cdax.Settings;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.StatusIncidents.Sink.GitHubPages.Tests;

public sealed class GitHubPagesSinkTests
{
    private static readonly CancellationToken _ct = CancellationToken.None;
    private static readonly GitHubPagesOptions _target = new("acme/status", "main", "docs");

    private const string _secret = "ghs_installation_token_for_one_publish";

    private static SnapshotFile File(string path, string text) =>
        new(path, Encoding.UTF8.GetBytes(text), "text/plain", Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text))));

    private static SnapshotBundle Bundle(params SnapshotFile[] files) =>
        new("11111111-1111-1111-1111-111111111111", DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, files);

    private sealed class FakeLease(Action onDispose) : ISinkCredentialLease
    {
        public string Secret => GitHubPagesSinkTests._secret;

        public ValueTask DisposeAsync()
        {
            onDispose();
            return ValueTask.CompletedTask;
        }
    }

    private sealed class FakeLeaser : ISinkCredentialLeaser
    {
        public int Leased { get; private set; }

        public int Disposed { get; private set; }

        public ValueTask<ISinkCredentialLease> LeaseAsync(string sinkId, CancellationToken ct)
        {
            Leased++;
            return ValueTask.FromResult<ISinkCredentialLease>(new FakeLease(() => Disposed++));
        }
    }

    private sealed class FakeClient : IGitHubContentsClient
    {
        public Dictionary<string, string> Remote { get; } = [];

        public List<(string Path, string Message, string Token)> Puts { get; } = [];

        public string? FailWith { get; set; }

        public ValueTask<string?> GetBlobIdAsync(GitHubPagesOptions target, string path, string token, CancellationToken ct) =>
            ValueTask.FromResult(Remote.TryGetValue(path, out var id) ? id : null);

        public ValueTask PutFileAsync(GitHubPagesOptions target, string path, ReadOnlyMemory<byte> bytes, string? existingBlobId, string message, string token, CancellationToken ct)
        {
            if (FailWith is not null)
            {
                throw new SinkHttpException(FailWith);
            }

            Puts.Add((path, message, token));
            Remote[path] = GitHubPagesStatusSink.GitBlobId(bytes.Span);
            return ValueTask.CompletedTask;
        }

        public ValueTask<bool> RepositoryReachableAsync(GitHubPagesOptions target, string token, CancellationToken ct) => ValueTask.FromResult(true);
    }

    [Fact]
    public void Manifest_is_an_optional_provider_with_a_soft_edge_to_github()
    {
        var m = GitHubPagesSinkComponent.ManifestDefinition;

        Assert.Equal("status-sink-github-pages", m.Id);
        Assert.Equal(ComponentKind.Provider, m.Kind);
        Assert.False(m.EnabledByDefault);
        Assert.Equal(["status-incidents"], m.DependsOn);
        Assert.Equal(["github"], m.SoftDependsOn);
    }

    [Fact]
    public void The_enabled_row_needs_owner_approval_and_defaults_off()
    {
        using var doc = System.Text.Json.JsonDocument.Parse("true");

        var result = GitHubPagesSinkComponent.Enabled.Evaluate(new SettingActor(Principal.User("setup-plan"), SettingRole.Operator), doc.RootElement);

        Assert.Equal(SettingWriteOutcome.PendingApproval, result.Outcome);
        Assert.False(GitHubPagesSinkComponent.Enabled.Default);
        Assert.Equal("statusincidents.sink.github-pages.enabled", GitHubPagesSinkComponent.Enabled.Name);
    }

    [Fact]
    public void The_git_blob_id_matches_the_value_git_computes()
    {
        Assert.Equal("ce013625030ba8dba906f756967f9e9ca394464a", GitHubPagesStatusSink.GitBlobId("hello\n"u8));
    }

    [Fact]
    public async Task It_commits_every_file_under_the_prefix_with_the_index_last_and_only_the_bundle_id_in_the_message()
    {
        var client = new FakeClient();
        var sink = new GitHubPagesStatusSink(_target, client, new FakeLeaser());

        var result = await sink.PublishAsync(Bundle(File("index.html", "<html>"), File("status.json", "{}")), _ct);

        Assert.True(result.Succeeded);
        Assert.Equal(["docs/status.json", "docs/index.html"], client.Puts.Select(p => p.Path));
        Assert.All(client.Puts, p => Assert.Equal("Update status snapshot 11111111-1111-1111-1111-111111111111", p.Message));
        Assert.True(sink.Capabilities.RetainsHistory);
    }

    [Fact]
    public async Task Unchanged_files_are_skipped_by_blob_id()
    {
        var client = new FakeClient();
        var sink = new GitHubPagesStatusSink(_target, client, new FakeLeaser());
        var bundle = Bundle(File("index.html", "<html>"), File("status.json", "{}"));
        _ = await sink.PublishAsync(bundle, _ct);
        client.Puts.Clear();

        var again = await sink.PublishAsync(bundle, _ct);

        Assert.True(again.Succeeded);
        Assert.Equal(2, again.FilesSkipped);
        Assert.Empty(client.Puts);
    }

    [Fact]
    public async Task The_credential_is_leased_per_publish_used_and_disposed_and_never_kept()
    {
        var client = new FakeClient();
        var leaser = new FakeLeaser();
        var sink = new GitHubPagesStatusSink(_target, client, leaser);

        _ = await sink.PublishAsync(Bundle(File("index.html", "x")), _ct);

        Assert.Equal(1, leaser.Leased);
        Assert.Equal(1, leaser.Disposed);
        Assert.All(client.Puts, p => Assert.Equal(_secret, p.Token));
        foreach (var field in typeof(GitHubPagesStatusSink).GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public))
        {
            if (field.GetValue(sink) is string text)
            {
                Assert.DoesNotContain(_secret, text, StringComparison.Ordinal);
            }
        }
    }

    [Fact]
    public async Task The_lease_is_disposed_when_the_publish_fails()
    {
        var leaser = new FakeLeaser();
        var sink = new GitHubPagesStatusSink(_target, new FakeClient { FailWith = "auth" }, leaser);

        var result = await sink.PublishAsync(Bundle(File("index.html", "x")), _ct);

        Assert.False(result.Succeeded);
        Assert.Equal("auth", result.ErrorCode);
        Assert.Equal(1, leaser.Disposed);
    }

    [Fact]
    public async Task With_no_credential_source_the_sink_fails_closed()
    {
        var client = new FakeClient();
        var sink = new GitHubPagesStatusSink(_target, client, null);

        var publish = await sink.PublishAsync(Bundle(File("index.html", "x")), _ct);
        var probe = await sink.ProbeAsync(_ct);

        Assert.Equal("no-credential", publish.ErrorCode);
        Assert.False(probe.Ok);
        Assert.Empty(client.Puts);
    }

    [Fact]
    public async Task A_path_that_climbs_out_of_the_repository_is_refused()
    {
        var client = new FakeClient();
        var sink = new GitHubPagesStatusSink(_target, client, new FakeLeaser());

        var result = await sink.PublishAsync(Bundle(File("../x", "x")), _ct);

        Assert.Equal("bad-bundle", result.ErrorCode);
        Assert.Empty(client.Puts);
    }

    [Fact]
    public void The_sink_is_registered_only_when_a_repository_is_configured()
    {
        var none = new ServiceCollection();
        new GitHubPagesSinkComponent().AddServices(none, new ConfigurationBuilder().Build());
        var some = new ServiceCollection();
        var config = new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?> { [GitHubPagesSinkComponent.SectionName + ":Repository"] = "acme/status" }).Build();
        some.AddSingleton<IConfiguration>(config);
        new GitHubPagesSinkComponent().AddServices(some, config);

        using var p1 = none.BuildServiceProvider();
        using var p2 = some.BuildServiceProvider();

        Assert.Empty(p1.GetServices<IStatusSink>());
        Assert.Equal("github-pages", Assert.Single(p2.GetServices<IStatusSink>()).Id);
    }

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<(HttpRequestMessage Request, string Body)> Seen { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Seen.Add((request, request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken)));
            return respond(request);
        }
    }

    [Fact]
    public async Task A_configured_api_root_receives_the_request()
    {
        var handler = new Handler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}") });
        using var http = new HttpClient(handler);
        var target = new GitHubPagesOptions("acme/status", "main", "docs", "https://ghe.example.org/api/v3/");

        await new GitHubContentsHttpClient(http).PutFileAsync(target, "docs/a.json", new byte[] { 1 }, null, "msg", _secret, _ct);

        Assert.Equal("https://ghe.example.org/api/v3/repos/acme/status/contents/docs/a.json", Assert.Single(handler.Seen).Item1.RequestUri!.AbsoluteUri);
    }

    [Fact]
    public async Task The_http_client_sends_a_bearer_put_with_base64_content_and_the_existing_blob_id()
    {
        var handler = new Handler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}") });
        using var http = new HttpClient(handler);
        var client = new GitHubContentsHttpClient(http);

        await client.PutFileAsync(_target, "docs/a b.json", new byte[] { 1, 2, 3 }, "abc123", "msg", _secret, _ct);

        var (request, body) = Assert.Single(handler.Seen);
        Assert.Equal(HttpMethod.Put, request.Method);
        Assert.Equal("https://api.github.com/repos/acme/status/contents/docs/a%20b.json", request.RequestUri!.AbsoluteUri);
        Assert.Equal("Bearer", request.Headers.Authorization!.Scheme);
        Assert.Equal(_secret, request.Headers.Authorization.Parameter);
        Assert.Contains("\"content\":\"AQID\"", body, StringComparison.Ordinal);
        Assert.Contains("\"sha\":\"abc123\"", body, StringComparison.Ordinal);
        Assert.Contains("\"branch\":\"main\"", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_http_client_maps_not_found_to_null_and_failures_to_codes_without_body_text()
    {
        using var missing = new HttpClient(new Handler(_ => new HttpResponseMessage(HttpStatusCode.NotFound)));
        using var denied = new HttpClient(new Handler(_ => new HttpResponseMessage(HttpStatusCode.Forbidden) { Content = new StringContent("secret detail") }));

        Assert.Null(await new GitHubContentsHttpClient(missing).GetBlobIdAsync(_target, "docs/x", _secret, _ct));
        var e = await Assert.ThrowsAsync<SinkHttpException>(async () => await new GitHubContentsHttpClient(denied).GetBlobIdAsync(_target, "docs/x", _secret, _ct));
        Assert.Equal("auth", e.Code);
        Assert.DoesNotContain("secret detail", e.Message, StringComparison.Ordinal);
    }
}
