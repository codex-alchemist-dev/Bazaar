using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using Bazaar.Http.RateLimiting;
using Bazaar.Server.Http.Auth;
using Bazaar.Server.Wire.Connection;
using Cdax.Blob;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Bazaar.Server.Blobs.Http.Tests;

public sealed class BlobRouteTests : IAsyncLifetime
{
    private static readonly Guid _alice = Guid.Parse("00000000-0000-7000-8000-0000000000a1");
    private static readonly Guid _bob = Guid.Parse("00000000-0000-7000-8000-0000000000b2");

    private readonly string _root = Path.Combine(Path.GetTempPath(), "bazaar-blob-http-" + Guid.NewGuid().ToString("N"));

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public ValueTask DisposeAsync()
    {
        if (File.Exists(_root)) File.Delete(_root);
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
        return ValueTask.CompletedTask;
    }

    private async Task<(WebApplication App, HttpClient Client)> StartAsync(
        Action<Dictionary<string, string?>>? settings = null,
        Action<WireOptions>? wire = null,
        Func<HttpContext, Func<HttpContext, PrincipalRef, Task<IResult>>, Task<IResult>>? guard = null,
        Action<IServiceCollection>? services = null)
    {
        var values = new Dictionary<string, string?> { ["Bazaar:Http:BlobRoot"] = _root, ["Bazaar:Http:MaxBlobBytes"] = "1000", ["Bazaar:Http:MaxChunkBytes"] = "100" };
        settings?.Invoke(values);
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Configuration.AddInMemoryCollection(values);
        builder.Services.AddBazaarWire(builder.Configuration);
        if (wire is not null) builder.Services.Configure(wire);
        builder.Services.AddSingleton<IConnectionAuthenticator>(new FakeAuthenticator()
            .Allow("alice", new PrincipalRef(_alice, "human")).Allow("bob", new PrincipalRef(_bob, "human")));
        builder.Services.AddBazaarBlobs();
        builder.Services.AddBazaarBlobFileSystem(builder.Configuration);
        builder.Services.AddBazaarBlobHttp(builder.Configuration);
        builder.Services.AddBazaarHttpRateLimiting(builder.Configuration);
        builder.Services.AddSingleton<Bazaar.Server.Http.Auth.IHttpCallerAuthenticator, Bazaar.Server.Http.Auth.HttpCallerAuthenticator>();
        services?.Invoke(builder.Services);
        var app = builder.Build();
        app.MapBazaarBlobRoutes(guard ?? HttpCallerGuard.Guarded);
        await app.StartAsync(TestContext.Current.CancellationToken);
        var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        return (app, new HttpClient { BaseAddress = new Uri(address) });
    }

    private static HttpRequestMessage Req(HttpMethod method, string url, string? token = "alice", byte[]? body = null, params (string, string)[] headers)
    {
        var request = new HttpRequestMessage(method, url);
        if (token is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        foreach (var (k, v) in headers) request.Headers.TryAddWithoutValidation(k, v);
        if (body is not null) request.Content = new ByteArrayContent(body);
        return request;
    }

    private static string Sha(byte[] data) => Convert.ToHexStringLower(SHA256.HashData(data));

    private static async Task<string> OpenAsync(HttpClient client, long length, string? sha = null, string token = "alice")
    {
        var headers = sha is null ? new[] { ("Upload-Length", length.ToString(CultureInfo.InvariantCulture)) } : [("Upload-Length", length.ToString(CultureInfo.InvariantCulture)), ("Upload-Sha256", sha)];
        var response = await client.SendAsync(Req(HttpMethod.Post, "/blobs", token, null, headers), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        return doc.RootElement.GetProperty("upload_id").GetString()!;
    }

    private static Task<HttpResponseMessage> ChunkAsync(HttpClient client, string id, long offset, byte[] data, string token = "alice") =>
        client.SendAsync(Req(HttpMethod.Patch, $"/blobs/uploads/{id}", token, data, ("Upload-Offset", offset.ToString(CultureInfo.InvariantCulture))), TestContext.Current.CancellationToken);

    [Theory]
    [InlineData("POST", "/blobs")]
    [InlineData("PATCH", "/blobs/uploads/00000000000000000000000000000000")]
    [InlineData("HEAD", "/blobs/uploads/00000000000000000000000000000000")]
    [InlineData("GET", "/blobs/0000000000000000000000000000000000000000000000000000000000000000")]
    public async Task Unauthenticated_requests_are_rejected(string method, string url)
    {
        var (app, client) = await StartAsync();
        await using (app)
        {
            var none = await client.SendAsync(Req(new HttpMethod(method), url, null), TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.Unauthorized, none.StatusCode);
            var bad = await client.SendAsync(Req(new HttpMethod(method), url, "wrong"), TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.Unauthorized, bad.StatusCode);
        }
    }

    [Fact]
    public async Task A_registered_size_limit_replaces_the_option_and_a_failing_one_leaves_it()
    {
        var (app, client) = await StartAsync(services: s => s.AddSingleton<IBlobSizeLimit>(new FixedLimit(200)));
        await using (app)
        {
            var over = await client.SendAsync(Req(HttpMethod.Post, "/blobs", "alice", null, ("Upload-Length", "201")), TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.RequestEntityTooLarge, over.StatusCode);
            var ok = await client.SendAsync(Req(HttpMethod.Post, "/blobs", "alice", null, ("Upload-Length", "200")), TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.Created, ok.StatusCode);
        }

        var (app2, client2) = await StartAsync(services: s => s.AddSingleton<IBlobSizeLimit>(new FixedLimit(null, fail: true)));
        await using (app2)
        {
            var within = await client2.SendAsync(Req(HttpMethod.Post, "/blobs", "alice", null, ("Upload-Length", "1000")), TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.Created, within.StatusCode);
        }
    }

    private sealed class FixedLimit(long? bytes, bool fail = false) : IBlobSizeLimit
    {
        public ValueTask<long?> GetMaxBytesAsync(CancellationToken ct) => fail ? throw new InvalidOperationException("no answer") : ValueTask.FromResult(bytes);
    }

    [Fact]
    public async Task The_guard_decides_whether_a_blob_route_runs()
    {
        // A guard that refuses everything: the route body never runs, so the refusal is the guard's own.
        var (app, client) = await StartAsync(guard: (_, _) => Task.FromResult(Results.StatusCode(StatusCodes.Status403Forbidden)));
        await using (app)
        {
            var response = await client.SendAsync(Req(HttpMethod.Post, "/blobs", "alice", null, ("Upload-Length", "10")), TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }
    }

    [Fact]
    public async Task Oversized_upload_is_rejected_before_any_body()
    {
        var (app, client) = await StartAsync();
        await using (app)
        {
            var tooBig = await client.SendAsync(Req(HttpMethod.Post, "/blobs", "alice", null, ("Upload-Length", "1001")), TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.RequestEntityTooLarge, tooBig.StatusCode);

            var id = await OpenAsync(client, 500);
            var chunk = await ChunkAsync(client, id, 0, new byte[101]);
            Assert.Equal(HttpStatusCode.RequestEntityTooLarge, chunk.StatusCode);
        }
    }

    [Fact]
    public async Task Hash_mismatch_is_rejected_and_nothing_is_committed()
    {
        var (app, client) = await StartAsync();
        await using (app)
        {
            var data = "hello blob"u8.ToArray();
            var id = await OpenAsync(client, data.Length, Sha("other"u8.ToArray()));
            var response = await ChunkAsync(client, id, 0, data);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
            var download = await client.SendAsync(Req(HttpMethod.Get, "/blobs/" + Sha(data)), TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.NotFound, download.StatusCode);
        }
    }

    [Theory]
    [InlineData("..%2F..%2Fetc%2Fpasswd")]
    [InlineData("..%5C..%5Cwindows")]
    [InlineData("%2e%2e")]
    [InlineData("zz00000000000000000000000000000000000000000000000000000000000000")]
    [InlineData("abc")]
    public async Task Path_traversal_looking_ids_are_rejected(string id)
    {
        var (app, client) = await StartAsync();
        await using (app)
        {
            var blob = await client.SendAsync(Req(HttpMethod.Get, "/blobs/" + id), TestContext.Current.CancellationToken);
            Assert.True(blob.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.BadRequest);
            var upload = await client.SendAsync(Req(HttpMethod.Head, "/blobs/uploads/" + id), TestContext.Current.CancellationToken);
            Assert.True(upload.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed);
            var body = await blob.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
            Assert.DoesNotContain(_root, body, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Upload_resumes_from_the_reported_offset_and_download_supports_ranges()
    {
        var (app, client) = await StartAsync();
        await using (app)
        {
            var data = Enumerable.Range(0, 250).Select(i => (byte)i).ToArray();
            var id = await OpenAsync(client, data.Length, Sha(data));
            Assert.Equal(HttpStatusCode.NoContent, (await ChunkAsync(client, id, 0, data[..100])).StatusCode);

            // A wrong offset is refused and reports where to resume.
            var wrong = await ChunkAsync(client, id, 0, data[..100]);
            Assert.Equal(HttpStatusCode.Conflict, wrong.StatusCode);

            var head = await client.SendAsync(Req(HttpMethod.Head, $"/blobs/uploads/{id}"), TestContext.Current.CancellationToken);
            Assert.Equal("100", head.Headers.GetValues("Upload-Offset").Single());

            Assert.Equal(HttpStatusCode.NoContent, (await ChunkAsync(client, id, 100, data[100..200])).StatusCode);
            var done = await ChunkAsync(client, id, 200, data[200..]);
            Assert.Equal(HttpStatusCode.OK, done.StatusCode);
            using var doc = JsonDocument.Parse(await done.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
            Assert.Equal(Sha(data), doc.RootElement.GetProperty("hash").GetString());

            var full = await client.SendAsync(Req(HttpMethod.Get, "/blobs/" + Sha(data)), TestContext.Current.CancellationToken);
            Assert.Equal(data, await full.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken));

            var range = Req(HttpMethod.Get, "/blobs/" + Sha(data));
            range.Headers.Range = new RangeHeaderValue(10, 19);
            var partial = await client.SendAsync(range, TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.PartialContent, partial.StatusCode);
            Assert.Equal(data[10..20], await partial.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken));
        }
    }

    [Fact]
    public async Task A_volume_that_refuses_storage_answers_507_with_a_retry_hint_not_a_500()
    {
        var (app, client) = await StartAsync();
        await using (app)
        {
            // The volume vanishes and a plain file takes its place, so no directory can be made there.
            Directory.Delete(_root, true);
            await File.WriteAllTextAsync(_root, "not a directory", TestContext.Current.CancellationToken);

            var response = await client.SendAsync(Req(HttpMethod.Post, "/blobs", "alice", null, ("Upload-Length", "10")), TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.InsufficientStorage, response.StatusCode);
            Assert.Equal("30", response.Headers.RetryAfter?.Delta?.TotalSeconds.ToString(CultureInfo.InvariantCulture));
        }
    }

    [Fact]
    public async Task A_non_viewer_gets_not_found_and_cannot_continue_another_principals_upload()
    {
        var (app, client) = await StartAsync();
        await using (app)
        {
            var data = "private bytes"u8.ToArray();
            var id = await OpenAsync(client, data.Length);
            Assert.Equal(HttpStatusCode.NotFound, (await ChunkAsync(client, id, 0, data, "bob")).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await ChunkAsync(client, id, 0, data)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await client.SendAsync(Req(HttpMethod.Get, "/blobs/" + Sha(data), "bob"), TestContext.Current.CancellationToken)).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(Req(HttpMethod.Get, "/blobs/" + Sha(data)), TestContext.Current.CancellationToken)).StatusCode);
        }
    }

    [Fact]
    public async Task The_http_bucket_is_separate_from_the_wire_bucket()
    {
        // The wire allows a burst of 1; the HTTP surface a burst of 3. Three HTTP requests pass, the fourth is limited.
        var (app, client) = await StartAsync(s => { s["Bazaar:Http:RequestBurst"] = "3"; s["Bazaar:Http:RequestsPerSecond"] = "1"; }, w => { w.RequestBurst = 1; w.RequestsPerSecond = 1; });
        await using (app)
        {
            for (var i = 0; i < 3; i++)
            {
                Assert.Equal(HttpStatusCode.NotFound, (await client.SendAsync(Req(HttpMethod.Head, "/blobs/uploads/" + new string('a', 32)), TestContext.Current.CancellationToken)).StatusCode);
            }

            var limited = await client.SendAsync(Req(HttpMethod.Head, "/blobs/uploads/" + new string('a', 32)), TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
            Assert.True(limited.Headers.Contains("Retry-After"));

            // Another principal has its own tokens, and the limiter is not the wire's.
            Assert.Equal(HttpStatusCode.NotFound, (await client.SendAsync(Req(HttpMethod.Head, "/blobs/uploads/" + new string('a', 32), "bob"), TestContext.Current.CancellationToken)).StatusCode);
            Assert.NotNull(app.Services.GetRequiredService<IHttpRateLimiter>());
            Assert.Equal(1, app.Services.GetRequiredService<IOptions<WireOptions>>().Value.RequestBurst);
        }
    }

    [Fact]
    public void Blob_ids_must_be_hex_hashes()
    {
        Assert.True(BlobIds.TryNormalizeHash(new string('A', 64), out var n));
        Assert.Equal(new string('a', 64), n);
        Assert.False(BlobIds.TryNormalizeHash(new string('a', 63), out _));
        Assert.False(BlobIds.TryNormalizeHash("../" + new string('a', 61), out _));
        Assert.False(BlobIds.TryNormalizeUploadId(null, out _));
    }
}
