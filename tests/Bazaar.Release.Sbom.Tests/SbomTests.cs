using System.Text;
using System.Text.Json;

namespace Bazaar.Release.Sbom.Tests;

public sealed class SbomTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("sbom").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_sbom_is_cyclonedx_1_6_lists_every_package_with_hash_and_licence_and_is_sorted_and_stable()
    {
        var generator = Samples.Generator(Samples.Pkg("Zeta", "2.0.0"), Samples.Pkg("Alpha", "1.0.0", "Apache-2.0"));

        var a = await generator.GenerateAsync(new SbomSubject("bazaar", "0.1.0"), Ct);
        var b = await generator.GenerateAsync(new SbomSubject("bazaar", "0.1.0"), Ct);

        Assert.Equal(a.Json, b.Json);
        using var doc = JsonDocument.Parse(a.Json);
        Assert.Equal("CycloneDX", doc.RootElement.GetProperty("bomFormat").GetString());
        Assert.Equal("1.6", doc.RootElement.GetProperty("specVersion").GetString());
        var comps = doc.RootElement.GetProperty("components");
        Assert.Equal("Alpha", comps[0].GetProperty("name").GetString());
        Assert.Equal("pkg:nuget/Alpha@1.0.0", comps[0].GetProperty("purl").GetString());
        Assert.Equal("Apache-2.0", comps[0].GetProperty("licenses")[0].GetProperty("expression").GetString());
        Assert.Equal(128, comps[0].GetProperty("hashes")[0].GetProperty("content").GetString()!.Length);
        Assert.Equal(2, a.Components.Count);
    }

    [Fact]
    public async Task A_build_that_cannot_produce_an_sbom_fails()
    {
        await Assert.ThrowsAsync<SbomException>(async () => await Samples.Generator().GenerateAsync(new SbomSubject("bazaar", "0.1.0"), Ct));
        await Assert.ThrowsAsync<SbomException>(async () => await Samples.Generator(Samples.Pkg("A", "1.0.0")).GenerateAsync(new SbomSubject("", "0.1.0"), Ct));
        var none = new AssetsPackageGraphSource([_root]);
        await Assert.ThrowsAsync<SbomException>(async () => await none.ReadAsync(Ct));
    }

    [Fact]
    public async Task The_package_graph_comes_from_restore_output_with_licences_from_the_nuspec_and_each_package_once()
    {
        var packages = Path.Combine(_root, "pkgs");
        Directory.CreateDirectory(Path.Combine(packages, "newtonsoft.json", "13.0.3"));
        File.WriteAllText(Path.Combine(packages, "newtonsoft.json", "13.0.3", "newtonsoft.json.nuspec"),
            "<package xmlns=\"http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd\"><metadata><license type=\"expression\">MIT</license></metadata></package>");
        foreach (var project in new[] { "a", "b" })
        {
            Directory.CreateDirectory(Path.Combine(_root, "obj", project));
            File.WriteAllText(Path.Combine(_root, "obj", project, "project.assets.json"), JsonSerializer.Serialize(new
            {
                packageFolders = new Dictionary<string, object> { [packages] = new { } },
                libraries = new Dictionary<string, object>
                {
                    ["Newtonsoft.Json/13.0.3"] = new { type = "package", sha512 = Samples.Hash, path = "newtonsoft.json/13.0.3" },
                    ["Local.Project/1.0.0"] = new { type = "project", path = "../x.csproj" },
                },
            }));
        }

        var list = await new AssetsPackageGraphSource([_root]).ReadAsync(Ct);

        var only = Assert.Single(list);
        Assert.Equal("MIT", only.LicenceSpdx);
        Assert.Equal("pkg:nuget/Newtonsoft.Json@13.0.3", only.Purl);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("{\"bomFormat\":\"SPDX\"}")]
    [InlineData("{\"bomFormat\":\"CycloneDX\",\"specVersion\":\"1.5\",\"components\":[{}]}")]
    [InlineData("{\"bomFormat\":\"CycloneDX\",\"specVersion\":\"1.6\",\"components\":[]}")]
    [InlineData("{\"bomFormat\":\"CycloneDX\",\"specVersion\":\"1.6\",\"components\":[{\"name\":\"a\"}]}")]
    public void The_validator_refuses_anything_that_is_not_a_cyclonedx_1_6_sbom_with_components(string json)
    {
        Assert.False(new SbomValidator().Validate(Encoding.UTF8.GetBytes(json)).Valid);
    }

    private static async Task<(SignedSbom Signed, TestKeySigner Signer, SbomArchive[] Archives)> SignedAsync()
    {
        var signer = new TestKeySigner();
        var archives = new[] { new SbomArchive("bazaar-0.1.0-linux-x64.tar.gz", new string('a', 64)), new SbomArchive("bazaar-0.1.0-windows-x64.zip", new string('b', 64)) };
        var attester = new ReleaseSbomAttester(Samples.Generator(Samples.Pkg("A", "1.0.0")), signer, new SbomOptions());
        return (await attester.AttestAsync("0.1.0", archives, Ct), signer, archives);
    }

    private static SbomVerifier VerifierFor(TestKeySigner key) => new(new EcdsaP256EnvelopeChecker(key.PublicKey), new SbomValidator());

    [Fact]
    public async Task A_signed_sbom_verifies_against_the_pinned_key_and_the_downloaded_archives()
    {
        var (signed, signer, archives) = await SignedAsync();

        var result = VerifierFor(signer).Verify("0.1.0", signed.SbomJson, signed.Attestation, [archives[0]]);

        Assert.True(result.Verified, result.Reason);
    }

    [Fact]
    public async Task A_tampered_sbom_is_refused()
    {
        var (signed, signer, archives) = await SignedAsync();
        var tampered = (byte[])signed.SbomJson.Clone();
        tampered[^3] ^= 1;

        Assert.Equal("sbom_hash_mismatch", VerifierFor(signer).Verify("0.1.0", tampered, signed.Attestation, [archives[0]]).Reason);
    }

    [Fact]
    public async Task A_replaced_sbom_with_a_rewritten_hash_is_refused_because_the_signature_covers_the_hash()
    {
        var (signed, signer, archives) = await SignedAsync();
        var other = await Samples.Generator(Samples.Pkg("Evil", "9.9.9")).GenerateAsync(new SbomSubject("bazaar", "0.1.0"), Ct);
        var forged = signed.Attestation with { SbomSha256 = other.Sha256Hex };

        Assert.Equal("bad_signature", VerifierFor(signer).Verify("0.1.0", other.Json, forged, [archives[0]]).Reason);
    }

    [Fact]
    public async Task A_swapped_archive_a_foreign_archive_a_wrong_key_and_a_wrong_version_are_refused()
    {
        var (signed, signer, archives) = await SignedAsync();
        var verifier = VerifierFor(signer);

        Assert.Equal("archive_hash_mismatch", verifier.Verify("0.1.0", signed.SbomJson, signed.Attestation, [archives[0] with { Sha256Hex = new string('c', 64) }]).Reason);
        Assert.Equal("archive_missing", verifier.Verify("0.1.0", signed.SbomJson, signed.Attestation, [new SbomArchive("other.zip", new string('a', 64))]).Reason);
        Assert.Equal("archive_missing", verifier.Verify("0.1.0", signed.SbomJson, signed.Attestation, []).Reason);
        Assert.Equal("wrong_key", VerifierFor(new TestKeySigner()).Verify("0.1.0", signed.SbomJson, signed.Attestation, [archives[0]]).Reason);
        Assert.Equal("version_mismatch", verifier.Verify("0.2.0", signed.SbomJson, signed.Attestation, [archives[0]]).Reason);
        Assert.Equal("bad_signature", verifier.Verify("0.1.0", signed.SbomJson, signed.Attestation with { Signature = "!!" }, [archives[0]]).Reason);
    }

    [Fact]
    public async Task A_refusing_signer_stops_the_attestation()
    {
        var signer = new TestKeySigner { Refuse = true };
        var attester = new ReleaseSbomAttester(Samples.Generator(Samples.Pkg("A", "1.0.0")), signer, new SbomOptions());

        await Assert.ThrowsAsync<SbomException>(async () => await attester.AttestAsync("0.1.0", [new SbomArchive("a.zip", new string('a', 64))], Ct));
    }

    [Fact]
    public async Task The_store_round_trips_and_refuses_unsafe_versions()
    {
        var (signed, _, _) = await SignedAsync();
        var store = new FileSignedSbomStore(_root);

        await store.SaveAsync(signed, Ct);
        var back = await store.GetAsync("0.1.0", Ct);

        Assert.NotNull(back);
        Assert.Equal(signed.SbomJson, back.SbomJson);
        Assert.Equal(signed.Attestation.Signature, back.Attestation.Signature);
        Assert.Equal(signed.Attestation.Archives.Select(a => a.Name), back.Attestation.Archives.Select(a => a.Name));
        Assert.Null(await store.GetAsync("9.9.9", Ct));
        await Assert.ThrowsAsync<ArgumentException>(async () => await store.GetAsync("../x", Ct));
    }
}
