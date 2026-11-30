using System.Net;
using System.Security.Cryptography;
using System.Text;
using Bazaar.Server.StatusIncidents.Abstractions;
using Cdax.Core;
using Cdax.Settings;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Server.StatusIncidents.Sink.S3.Tests;

public sealed class S3SinkTests
{
    private static readonly CancellationToken _ct = CancellationToken.None;
    private static readonly S3Options _target = new("https://objects.example.test", "status", "us-east-1", "site");
    private const string _lease = "AKIATESTKEY:test-secret-value";

    private static SnapshotFile File(string path, string text) =>
        new(path, Encoding.UTF8.GetBytes(text), "text/plain", Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text))));

    private static SnapshotBundle Bundle(params SnapshotFile[] files) => new("b", DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, files);

    private sealed class FakeLease(Action onDispose, string secret) : ISinkCredentialLease
    {
        public string Secret => secret;

        public ValueTask DisposeAsync()
        {
            onDispose();
            return ValueTask.CompletedTask;
        }
    }

    private sealed class FakeLeaser(string secret = _lease) : ISinkCredentialLeaser
    {
        public int Disposed { get; private set; }

        public ValueTask<ISinkCredentialLease> LeaseAsync(string sinkId, CancellationToken ct) =>
            ValueTask.FromResult<ISinkCredentialLease>(new FakeLease(() => Disposed++, secret));
    }

    private sealed class FakeClient : IS3ObjectClient
    {
        public Dictionary<string, string> Stored { get; } = [];

        public List<(string Key, string CacheControl, S3Credentials Credentials)> Puts { get; } = [];

        public string? FailWith { get; set; }

        public ValueTask<string?> GetStoredSha256Async(S3Options target, string key, S3Credentials credentials, CancellationToken ct) =>
            ValueTask.FromResult(Stored.TryGetValue(key, out var sha) ? sha : null);

        public ValueTask PutObjectAsync(
            S3Options target, string key, ReadOnlyMemory<byte> bytes, string contentType, string cacheControl, string sha256, S3Credentials credentials, CancellationToken ct)
        {
            if (FailWith is not null)
            {
                throw new S3SinkException(FailWith);
            }

            Puts.Add((key, cacheControl, credentials));
            Stored[key] = sha256;
            return ValueTask.CompletedTask;
        }

        public ValueTask<bool> BucketReachableAsync(S3Options target, S3Credentials credentials, CancellationToken ct) => ValueTask.FromResult(true);
    }

    [Fact]
    public void Manifest_is_an_optional_provider_and_the_enabled_row_needs_owner_approval()
    {
        var m = S3SinkComponent.ManifestDefinition;
        using var doc = System.Text.Json.JsonDocument.Parse("true");

        Assert.Equal("status-sink-s3", m.Id);
        Assert.Equal(ComponentKind.Provider, m.Kind);
        Assert.False(m.EnabledByDefault);
        Assert.Equal(["status-incidents"], m.DependsOn);
        Assert.Equal(SettingWriteOutcome.PendingApproval, S3SinkComponent.Enabled.Evaluate(new SettingActor(Cdax.Core.Principal.System("setup.plan"), SettingRole.Operator), doc.RootElement).Outcome);
    }

    [Fact]
    public void The_signature_matches_the_AWS_documented_get_object_example()
    {
        // https://docs.aws.amazon.com/AmazonS3/latest/API/sig-v4-header-based-auth.html, "Example: GET Object".
        var headers = new Dictionary<string, string>
        {
            ["host"] = "examplebucket.s3.amazonaws.com",
            ["range"] = "bytes=0-9",
            ["x-amz-content-sha256"] = AwsSigV4.EmptyPayloadHash,
            ["x-amz-date"] = "20130524T000000Z",
        };

        var authorization = AwsSigV4.Authorization(
            "GET", "/test.txt", string.Empty, headers, AwsSigV4.EmptyPayloadHash, new DateTimeOffset(2013, 5, 24, 0, 0, 0, TimeSpan.Zero), "us-east-1", "s3",
            new S3Credentials("AKIAIOSFODNN7EXAMPLE", "wJalrXUtnFEMI/K7MDENG/bPxRfiCYEXAMPLEKEY"));

        Assert.Equal(
            "AWS4-HMAC-SHA256 Credential=AKIAIOSFODNN7EXAMPLE/20130524/us-east-1/s3/aws4_request,SignedHeaders=host;range;x-amz-content-sha256;x-amz-date,"
            + "Signature=f0e8bdb87c964420e857bd35b5d6ed310bd44f0170aba48dd91039c6036bdb41",
            authorization);
    }

    [Fact]
    public void The_lease_parses_into_a_key_pair_and_rejects_malformed_text()
    {
        Assert.Equal(new S3Credentials("AK", "se:cret"), S3Credentials.Parse("AK:se:cret"));
        Assert.Null(S3Credentials.Parse("nocolon"));
        Assert.Null(S3Credentials.Parse(":x"));
        Assert.Null(S3Credentials.Parse("x:"));
    }

    [Fact]
    public async Task It_puts_every_object_with_a_one_minute_cache_the_index_last_and_skips_unchanged_ones()
    {
        var client = new FakeClient();
        var leaser = new FakeLeaser();
        var sink = new S3StatusSink(_target, client, leaser);
        var bundle = Bundle(File("index.html", "<html>"), File("status.json", "{}"));

        var first = await sink.PublishAsync(bundle, _ct);

        Assert.True(first.Succeeded);
        Assert.Equal(["site/status.json", "site/index.html"], client.Puts.Select(p => p.Key));
        Assert.All(client.Puts, p => Assert.Equal("max-age=60", p.CacheControl));
        Assert.All(client.Puts, p => Assert.Equal("AKIATESTKEY", p.Credentials.AccessKeyId));
        client.Puts.Clear();

        var second = await sink.PublishAsync(bundle, _ct);

        Assert.Equal(2, second.FilesSkipped);
        Assert.Empty(client.Puts);
        Assert.Equal(2, leaser.Disposed);
    }

    [Fact]
    public async Task Failures_are_codes_and_the_lease_is_still_disposed()
    {
        var leaser = new FakeLeaser();
        var sink = new S3StatusSink(_target, new FakeClient { FailWith = "auth" }, leaser);

        var result = await sink.PublishAsync(Bundle(File("index.html", "x")), _ct);

        Assert.False(result.Succeeded);
        Assert.Equal("auth", result.ErrorCode);
        Assert.Equal(1, leaser.Disposed);
    }

    [Fact]
    public async Task With_no_credential_source_or_a_malformed_lease_nothing_is_sent()
    {
        var client = new FakeClient();

        var none = await new S3StatusSink(_target, client, null).PublishAsync(Bundle(File("index.html", "x")), _ct);
        var bad = await new S3StatusSink(_target, client, new FakeLeaser("garbage")).PublishAsync(Bundle(File("index.html", "x")), _ct);

        Assert.Equal("no-credential", none.ErrorCode);
        Assert.Equal("bad-credential", bad.ErrorCode);
        Assert.Empty(client.Puts);
    }

    [Fact]
    public async Task A_key_that_climbs_out_of_the_prefix_is_refused()
    {
        var client = new FakeClient();

        var result = await new S3StatusSink(_target, client, new FakeLeaser()).PublishAsync(Bundle(File("../x", "x")), _ct);

        Assert.Equal("bad-bundle", result.ErrorCode);
        Assert.Empty(client.Puts);
    }

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<HttpRequestMessage> Seen { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Seen.Add(request);
            return Task.FromResult(respond(request));
        }
    }

    [Fact]
    public async Task The_http_client_signs_requests_never_sends_the_secret_and_reads_the_stored_hash()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.Zero));
        var handler = new Handler(r =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK);
            response.Headers.TryAddWithoutValidation("x-amz-meta-sha256", "abc");
            return response;
        });
        using var http = new HttpClient(handler);
        var client = new S3HttpClient(http, clock);
        var credentials = new S3Credentials("AKIATESTKEY", "test-secret-value");

        var stored = await client.GetStoredSha256Async(_target, "site/a b.json", credentials, _ct);
        await client.PutObjectAsync(_target, "site/index.html", "hi"u8.ToArray(), "text/html", "max-age=60", "def", credentials, _ct);

        Assert.Equal("abc", stored);
        Assert.Equal(2, handler.Seen.Count);
        var head = handler.Seen[0];
        Assert.Equal(HttpMethod.Head, head.Method);
        Assert.Equal("https://objects.example.test/status/site/a%20b.json", head.RequestUri!.AbsoluteUri);
        var put = handler.Seen[1];
        var authorization = put.Headers.GetValues("Authorization").Single();
        Assert.Contains("Credential=AKIATESTKEY/20261201/us-east-1/s3/aws4_request", authorization, StringComparison.Ordinal);
        Assert.Contains("SignedHeaders=host;x-amz-content-sha256;x-amz-date;x-amz-meta-sha256", authorization, StringComparison.Ordinal);
        Assert.DoesNotContain("test-secret-value", authorization, StringComparison.Ordinal);
        Assert.Equal("max-age=60", put.Headers.GetValues("Cache-Control").Single());
        Assert.Equal("def", put.Headers.GetValues("x-amz-meta-sha256").Single());
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData("hi"u8)), put.Headers.GetValues("x-amz-content-sha256").Single());
    }

    [Fact]
    public async Task The_http_client_maps_a_missing_object_to_null_and_denial_to_a_code()
    {
        var clock = new FakeTimeProvider();
        using var missing = new HttpClient(new Handler(_ => new HttpResponseMessage(HttpStatusCode.NotFound)));
        using var denied = new HttpClient(new Handler(_ => new HttpResponseMessage(HttpStatusCode.Forbidden) { Content = new StringContent("private detail") }));
        var credentials = new S3Credentials("a", "b");

        Assert.Null(await new S3HttpClient(missing, clock).GetStoredSha256Async(_target, "k", credentials, _ct));
        var e = await Assert.ThrowsAsync<S3SinkException>(async () => await new S3HttpClient(denied, clock).GetStoredSha256Async(_target, "k", credentials, _ct));
        Assert.Equal("auth", e.Code);
        Assert.DoesNotContain("private detail", e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_sink_is_registered_only_with_an_https_endpoint_and_a_bucket()
    {
        static IServiceProvider Build(Dictionary<string, string?> values)
        {
            var config = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
            var services = new ServiceCollection();
            services.AddSingleton<IConfiguration>(config);
            new S3SinkComponent().AddServices(services, config);
            return services.BuildServiceProvider();
        }

        using var none = (ServiceProvider)Build([]);
        using var plain = (ServiceProvider)Build(new() { [S3SinkComponent.SectionName + ":Endpoint"] = "http://objects.example.test", [S3SinkComponent.SectionName + ":Bucket"] = "b" });
        using var ok = (ServiceProvider)Build(new() { [S3SinkComponent.SectionName + ":Endpoint"] = "https://objects.example.test", [S3SinkComponent.SectionName + ":Bucket"] = "b" });

        Assert.Empty(none.GetServices<IStatusSink>());
        Assert.Empty(plain.GetServices<IStatusSink>());
        Assert.Equal("s3", Assert.Single(ok.GetServices<IStatusSink>()).Id);
    }
}
