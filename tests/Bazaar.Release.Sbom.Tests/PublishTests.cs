using System.Text.Json;
using Bazaar.UpdateFeed;

namespace Bazaar.Release.Sbom.Tests;

public sealed class PublishTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("pub").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string MakeSet()
    {
        var set = Path.Combine(_root, "out");
        foreach (var t in new[] { "windows-x64", "linux-x64" })
        {
            Directory.CreateDirectory(Path.Combine(set, t));
            File.WriteAllText(Path.Combine(set, t, "app.bin"), "payload-" + t);
        }

        return set;
    }

    private UpdateFeedPublisher Publisher(TestKeySigner signer, params SbomComponent[] graph)
    {
        var layout = new UpdateFeedLayout(Path.Combine(_root, "feed"));
        var attester = new ReleaseSbomAttester(Samples.Generator(graph), signer, new SbomOptions());
        return new UpdateFeedPublisher(layout, signer, "1.0", "1.2", "1", attester, new FileSignedSbomStore(layout.Root));
    }

    [Fact]
    public async Task A_publish_writes_the_sbom_and_an_attestation_that_binds_it_to_every_archive_and_verifies()
    {
        var signer = new TestKeySigner();

        var result = await Publisher(signer, Samples.Pkg("Lib", "1.0.0")).PublishAsync(new UpdateFeedPublishRequest(MakeSet(), "0.1.0", "Stable"), Ct);

        Assert.True(result.Published, result.Summary);
        var store = new FileSignedSbomStore(Path.Combine(_root, "feed"));
        var signed = await store.GetAsync("0.1.0", Ct);
        Assert.NotNull(signed);
        Assert.Equal(["bazaar-0.1.0-linux-x64.tar.gz", "bazaar-0.1.0-windows-x64.zip"], signed.Attestation.Archives.Select(a => a.Name));
        using var manifest = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(_root, "feed", "manifest-windows.json")));
        var published = manifest.RootElement.GetProperty("artifacts")[0].GetProperty("sha256").GetString();
        var verifier = new SbomVerifier(new EcdsaP256EnvelopeChecker(signer.PublicKey), new SbomValidator());
        Assert.True(verifier.Verify("0.1.0", signed.SbomJson, signed.Attestation, [new SbomArchive("bazaar-0.1.0-windows-x64.zip", published!)]).Verified);
    }

    [Fact]
    public async Task A_build_that_cannot_produce_its_sbom_is_not_published_and_the_previous_feed_stays()
    {
        var signer = new TestKeySigner();
        Assert.True((await Publisher(signer, Samples.Pkg("Lib", "1.0.0")).PublishAsync(new UpdateFeedPublishRequest(MakeSet(), "0.1.0", "Stable"), Ct)).Published);
        var manifest = Path.Combine(_root, "feed", "manifest-windows.json");
        var before = File.ReadAllBytes(manifest);

        var result = await Publisher(signer).PublishAsync(new UpdateFeedPublishRequest(MakeSet(), "0.2.0", "Stable"), Ct);

        Assert.False(result.Published);
        Assert.Equal(before, File.ReadAllBytes(manifest));
    }

    [Fact]
    public async Task A_new_publish_removes_the_old_versions_sbom()
    {
        var signer = new TestKeySigner();
        var publisher = Publisher(signer, Samples.Pkg("Lib", "1.0.0"));
        await publisher.PublishAsync(new UpdateFeedPublishRequest(MakeSet(), "0.1.0", "Stable"), Ct);
        await publisher.PublishAsync(new UpdateFeedPublishRequest(MakeSet(), "0.2.0", "Stable"), Ct);

        var files = Directory.GetFiles(Path.Combine(_root, "feed", "sbom")).Select(Path.GetFileName).ToArray();

        Assert.DoesNotContain(files, f => f!.Contains("0.1.0", StringComparison.Ordinal));
        Assert.Contains("bazaar-0.2.0.cdx.json", files);
    }
}
