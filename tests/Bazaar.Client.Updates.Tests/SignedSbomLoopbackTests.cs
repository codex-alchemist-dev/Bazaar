using System.Net;
using System.Security.Cryptography;
using Bazaar.Release.Sbom;
using Bazaar.UpdateFeed;
using Bazaar.Updates;
using Cdax.Ouroboros;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Client.Updates.Tests;

/// <summary>
/// The Windows head's SBOM check against a real feed: the real publisher writes the release, Kestrel serves it on 127.0.0.1 only, and the
/// client reads it back with <see cref="UpdateFeedClient"/> (doc 49 section 3.3, PROPOSED).
/// </summary>
public sealed class SignedSbomLoopbackTests : IAsyncLifetime
{
    private const string _version = "0.2.0";
    private static readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    private readonly string _root = Directory.CreateTempSubdirectory("sbom-feed").FullName;
    private readonly Key _key = new();
    private WebApplication? _app;
    private HttpClient? _http;
    private string _zip = "";
    private string _zipHash = "";

    private sealed class Key : IUpdateFeedSigner
    {
        private readonly ECDsa _ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);

        public byte[] Spki => _ecdsa.ExportSubjectPublicKeyInfo();

        public string Fingerprint => Convert.ToHexStringLower(SHA256.HashData(Spki));

        // Identity's engine signs the message with SHA-256, and the feed's message is the digest (see SbomVerifier.cs).
        public Task<UpdateFeedSignature> SignAsync(ReadOnlyMemory<byte> digest, CancellationToken ct = default)
        {
            var sig = _ecdsa.SignData(digest.Span, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
            var envelope = new byte[6 + sig.Length];
            envelope[0] = 1;
            envelope[1] = 1;
            sig.CopyTo(envelope, 6);
            return Task.FromResult(new UpdateFeedSignature(envelope, Fingerprint));
        }
    }

    private sealed class Graph : IPackageGraphSource
    {
        public ValueTask<IReadOnlyList<SbomComponent>> ReadAsync(CancellationToken cancellationToken = default) =>
            ValueTask.FromResult<IReadOnlyList<SbomComponent>>([new SbomComponent("Lib", "1.0.0", "pkg:nuget/Lib@1.0.0", null, "MIT")]);
    }

    public async ValueTask InitializeAsync()
    {
        var set = Path.Combine(_root, "set", "windows-x64");
        Directory.CreateDirectory(set);
        await File.WriteAllTextAsync(Path.Combine(set, "app.bin"), "payload", _ct);
        var layout = new UpdateFeedLayout(Path.Combine(_root, "feed"));
        var attester = new ReleaseSbomAttester(new CycloneDxGenerator(new Graph(), new SbomValidator()), _key, new SbomOptions());
        var publisher = new UpdateFeedPublisher(layout, _key, "1.0", "1.2", "1", attester, new FileSignedSbomStore(layout.Root));
        var result = await publisher.PublishAsync(new UpdateFeedPublishRequest(Path.Combine(_root, "set"), _version, "Stable"), _ct);
        Assert.True(result.Published, result.Summary);
        _zip = Path.Combine(layout.FilesDirectory, $"bazaar-{_version}-windows-x64.zip");
        _zipHash = Convert.ToHexStringLower(SHA256.HashData(await File.ReadAllBytesAsync(_zip, _ct)));

        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddSingleton(layout);
        _app = builder.Build();
        _app.MapBazaarUpdateFeed();
        await _app.StartAsync(_ct);
        var url = _app.Urls.First();
        Assert.StartsWith("http://127.0.0.1:", url, StringComparison.Ordinal);
        _http = new HttpClient { BaseAddress = new Uri(url + "/") };
    }

    public async ValueTask DisposeAsync()
    {
        _http?.Dispose();
        if (_app is not null)
        {
            await _app.StopAsync(_ct);
            await _app.DisposeAsync();
        }

        Directory.Delete(_root, recursive: true);
    }

    private PinnedKeySbomCheck Check(bool require = true) => new(new UpdateFeedClient(_http!), new EcdsaP256EnvelopeChecker(_key.Spki), require);

    private static string PackageName => $"bazaar-{_version}-windows-x64.zip";

    [Fact]
    public async Task The_published_release_passes_the_check_for_the_package_that_was_published()
    {
        Assert.Null(await Check().VerifyAsync(_version, PackageName, _zipHash, _ct));
    }

    [Fact]
    public async Task A_different_package_a_different_name_and_a_different_key_are_refused()
    {
        Assert.Equal("archive_hash_mismatch", await Check().VerifyAsync(_version, PackageName, new string('0', 64), _ct));
        Assert.Equal("archive_missing", await Check().VerifyAsync(_version, "other.zip", _zipHash, _ct));
        var other = new PinnedKeySbomCheck(new UpdateFeedClient(_http!), new EcdsaP256EnvelopeChecker(new Key().Spki));
        Assert.Equal("wrong_key", await other.VerifyAsync(_version, PackageName, _zipHash, _ct));
    }

    [Fact]
    public async Task A_tampered_sbom_on_the_feed_is_refused()
    {
        var sbom = Path.Combine(_root, "feed", "sbom", SbomAttestation.SbomFileName(_version));
        var bytes = await File.ReadAllBytesAsync(sbom, _ct);
        bytes[^3] ^= 1;
        await File.WriteAllBytesAsync(sbom, bytes, _ct);

        Assert.Equal("sbom_hash_mismatch", await Check().VerifyAsync(_version, PackageName, _zipHash, _ct));
    }

    [Fact]
    public async Task A_version_with_no_sbom_is_refused_unless_the_build_does_not_require_one()
    {
        Assert.Equal("sbom_missing", await Check().VerifyAsync("0.9.9", "x.zip", _zipHash, _ct));
        Assert.Null(await Check(require: false).VerifyAsync("0.9.9", "x.zip", _zipHash, _ct));
        await Assert.ThrowsAsync<ArgumentException>(async () => await new UpdateFeedClient(_http!).GetSignedSbomAsync("../x", _ct));
    }

    [Fact]
    public async Task The_updater_stops_before_ready_when_the_sbom_check_fails_and_proceeds_when_it_passes()
    {
        var manifest = new UpdateManifest(_version, new Uri("https://updates.example/files/" + PackageName), _zipHash, [9]);

        var good = await DownloadAsync(manifest, Check());
        var bad = await DownloadAsync(manifest with { Sha256Hex = _zipHash }, new PinnedKeySbomCheck(new UpdateFeedClient(_http!), new EcdsaP256EnvelopeChecker(new Key().Spki)));

        Assert.Equal(ClientUpdatePhase.Ready, good.Phase);
        Assert.Equal(ClientUpdatePhase.Failed, bad.Phase);
        Assert.Equal(ClientUpdateFailure.SbomRejected, bad.Failure);
    }

    private async Task<ClientUpdateState> DownloadAsync(UpdateManifest manifest, IClientSbomCheck check)
    {
        using var updater = new ClientUpdater(
            new ClientUpdateOptions { FeedBaseUrl = new Uri("https://updates.example/feed/") },
            new Engine(_zip), new Manifests(manifest), new AlwaysValid(), check);
        Assert.Equal(ClientUpdatePhase.Available, (await updater.CheckAsync(_ct)).Phase);
        return await updater.DownloadAsync(null, _ct);
    }

    private sealed class Engine(string package) : IClientUpdateEngine
    {
        public string? InstalledVersion => "0.1.0+abc1234";

        public Task<string?> CheckAsync(Uri feed, string velopackChannel, CancellationToken ct) => Task.FromResult<string?>(_version);

        public Task<string> DownloadAsync(IProgress<int>? progress, CancellationToken ct) => Task.FromResult(package);

        public void ApplyAndRestart()
        {
        }
    }

    private sealed class Manifests(UpdateManifest manifest) : IClientUpdateManifestSource
    {
        public Task<UpdateManifest?> GetManifestAsync(UpdateChannel channel, CancellationToken ct) => Task.FromResult<UpdateManifest?>(manifest);
    }

    private sealed class AlwaysValid : IUpdateSignatureVerifier
    {
        public bool Verify(ReadOnlySpan<byte> package, ReadOnlySpan<byte> signature) => true;
    }
}
