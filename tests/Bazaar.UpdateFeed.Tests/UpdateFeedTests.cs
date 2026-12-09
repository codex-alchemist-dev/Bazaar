using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Bazaar.ModuleRebuild;
using Bazaar.Server.Rollout;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Bazaar.UpdateFeed.Tests;

public sealed class UpdateFeedTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("feed").FullName;
    private static readonly string _fingerprint = new('b', 64);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private sealed class FakeSigner : IUpdateFeedSigner
    {
        public bool Refuse { get; set; }

        public Task<UpdateFeedSignature> SignAsync(ReadOnlyMemory<byte> digest, CancellationToken ct = default) =>
            Refuse ? throw new UpdateFeedSigningException("refused") : Task.FromResult(new UpdateFeedSignature([1, 1, 0, 0, 0, 1, .. digest.ToArray()], _fingerprint));
    }

    private string MakeSet(bool incomplete = false)
    {
        var set = Path.Combine(_root, "out");
        foreach (var t in new[] { "windows-x64", "linux-x64", "android-apk" })
        {
            Directory.CreateDirectory(Path.Combine(set, t));
            File.WriteAllText(Path.Combine(set, t, "app.bin"), "payload-" + t);
        }

        if (incomplete)
        {
            File.WriteAllText(Path.Combine(set, "INCOMPLETE"), "");
        }

        return set;
    }

    private UpdateFeedPublisher Publisher(FakeSigner signer) => new(new UpdateFeedLayout(Path.Combine(_root, "feed")), signer, "1.0", "1.2", "1");

    [Fact]
    public async Task Publishes_a_manifest_per_os_with_digests_and_signatures_and_skips_android()
    {
        var result = await Publisher(new FakeSigner()).PublishAsync(new UpdateFeedPublishRequest(MakeSet(), "0.1.0", "Stable"), TestContext.Current.CancellationToken);

        Assert.True(result.Published, result.Summary);
        var feed = Path.Combine(_root, "feed");
        using var win = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(feed, "manifest-windows.json")));
        var art = win.RootElement.GetProperty("artifacts")[0];
        Assert.Equal("zip", art.GetProperty("format").GetString());
        var file = Path.Combine(feed, "files", "bazaar-0.1.0-windows-x64.zip");
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(file))), art.GetProperty("sha256").GetString());
        Assert.False(string.IsNullOrEmpty(art.GetProperty("signature").GetString()));
        Assert.Equal(_fingerprint, win.RootElement.GetProperty("signingKeyFingerprint").GetString());
        using var lin = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(feed, "manifest-linux.json")));
        Assert.EndsWith(".sig", lin.RootElement.GetProperty("artifacts")[0].GetProperty("signatureUrl").GetString(), StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine(feed, "files", "bazaar-0.1.0-linux-x64.tar.gz.sig")));
        Assert.DoesNotContain(Directory.GetFiles(Path.Combine(feed, "files")), f => f.Contains("android", StringComparison.Ordinal));
    }

    [Fact]
    public async Task An_incomplete_set_is_refused_and_a_signer_refusal_leaves_the_previous_manifest()
    {
        var publisher = Publisher(new FakeSigner());
        Assert.True((await publisher.PublishAsync(new UpdateFeedPublishRequest(MakeSet(), "0.1.0", "Stable"), TestContext.Current.CancellationToken)).Published);
        var manifest = Path.Combine(_root, "feed", "manifest-windows.json");
        var before = File.ReadAllBytes(manifest);

        var incomplete = await publisher.PublishAsync(new UpdateFeedPublishRequest(MakeSet(incomplete: true), "0.2.0", "Stable"), TestContext.Current.CancellationToken);
        var refused = await Publisher(new FakeSigner { Refuse = true }).PublishAsync(new UpdateFeedPublishRequest(MakeSet(), "0.3.0", "Stable"), TestContext.Current.CancellationToken);

        Assert.False(incomplete.Published);
        Assert.False(refused.Published);
        Assert.Equal(before, File.ReadAllBytes(manifest));
    }

    [Fact]
    public async Task A_new_publish_removes_the_old_versions_files()
    {
        var publisher = Publisher(new FakeSigner());
        await publisher.PublishAsync(new UpdateFeedPublishRequest(MakeSet(), "0.1.0", "Stable"), TestContext.Current.CancellationToken);
        await publisher.PublishAsync(new UpdateFeedPublishRequest(MakeSet(), "0.2.0", "Stable"), TestContext.Current.CancellationToken);

        var files = Directory.GetFiles(Path.Combine(_root, "feed", "files")).Select(Path.GetFileName).ToArray();
        Assert.DoesNotContain(files, f => f!.Contains("0.1.0", StringComparison.Ordinal));
        Assert.Contains("bazaar-0.2.0-windows-x64.zip", files);
    }

    [Fact]
    public async Task The_routes_serve_the_manifest_and_files_and_refuse_bad_names()
    {
        await Publisher(new FakeSigner()).PublishAsync(new UpdateFeedPublishRequest(MakeSet(), "0.1.0", "Stable"), TestContext.Current.CancellationToken);
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddSingleton(new UpdateFeedLayout(Path.Combine(_root, "feed")));
        await using var app = builder.Build();
        app.MapBazaarUpdateFeed();
        await app.StartAsync(TestContext.Current.CancellationToken);
        using var http = new HttpClient { BaseAddress = new Uri(app.Urls.First()) };
        var ct = TestContext.Current.CancellationToken;

        var manifest = await http.GetAsync("/updates/latest?os=windows", ct);
        Assert.Equal(HttpStatusCode.OK, manifest.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("/updates/files/bazaar-0.1.0-windows-x64.zip", ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await http.GetAsync("/updates/latest?os=beos", ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync("/updates/files/..%2Fmanifest-windows.json", ct)).StatusCode);
        await app.StopAsync(ct);
    }

    private sealed class FakeOfferFilter(Func<string, OfferDecision> decide) : IRolloutOfferFilter
    {
        public string? SeenChannel { get; private set; }

        public string? SeenVersion { get; private set; }

        public ValueTask<OfferDecision> DecideAsync(string installId, string channel, string version, CancellationToken cancellationToken)
        {
            SeenChannel = channel;
            SeenVersion = version;
            return ValueTask.FromResult(decide(installId));
        }
    }

    [Fact]
    public async Task With_the_rollout_filter_composed_the_manifest_is_offered_only_to_installs_the_filter_allows()
    {
        await Publisher(new FakeSigner()).PublishAsync(new UpdateFeedPublishRequest(MakeSet(), "0.1.0", "Stable"), TestContext.Current.CancellationToken);
        var filter = new FakeOfferFilter(install => install == "in-ring"
            ? new OfferDecision(true, OfferReasons.InRing)
            : new OfferDecision(false, install == "halted-for" ? OfferReasons.Halted : OfferReasons.NotInRing));
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddSingleton(new UpdateFeedLayout(Path.Combine(_root, "feed")));
        builder.Services.AddSingleton<IRolloutOfferFilter>(filter);
        await using var app = builder.Build();
        app.MapBazaarUpdateFeed();
        await app.StartAsync(TestContext.Current.CancellationToken);
        using var http = new HttpClient { BaseAddress = new Uri(app.Urls.First()) };
        var ct = TestContext.Current.CancellationToken;

        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("/updates/latest?os=windows&install=in-ring", ct)).StatusCode);
        Assert.Equal(("stable", "0.1.0"), (filter.SeenChannel, filter.SeenVersion));
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync("/updates/latest?os=windows&install=halted-for", ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync("/updates/latest?os=windows&install=outside", ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await http.GetAsync("/updates/latest?os=windows", ct)).StatusCode);
        await app.StopAsync(ct);
    }

    [Fact]
    public async Task The_rebuild_step_publishes_only_after_a_good_build()
    {
        var publisher = new RecordingPublisher();
        var good = new PublishingClientRebuild(new StubRebuild(true), publisher, "set", "0.1.0", "Stable");
        var bad = new PublishingClientRebuild(new StubRebuild(false), publisher, "set", "0.1.0", "Stable");

        Assert.True((await bad.RebuildAsync(new RebuildRequest("b", 1, []), TestContext.Current.CancellationToken)).Succeeded is false);
        Assert.Equal(0, publisher.Calls);
        Assert.True((await good.RebuildAsync(new RebuildRequest("b", 1, []), TestContext.Current.CancellationToken)).Succeeded);
        Assert.Equal(1, publisher.Calls);
    }

    private sealed class StubRebuild(bool ok) : IClientRebuild
    {
        public Task<ClientRebuildResult> RebuildAsync(RebuildRequest request, CancellationToken ct = default) => Task.FromResult(new ClientRebuildResult(ok, "built"));
    }

    private sealed class RecordingPublisher : IUpdateFeedPublisher
    {
        public int Calls { get; private set; }

        public Task<UpdateFeedPublishResult> PublishAsync(UpdateFeedPublishRequest request, CancellationToken ct = default)
        {
            Calls++;
            return Task.FromResult(new UpdateFeedPublishResult(true, "ok"));
        }
    }
}
