namespace Bazaar.Release.Sbom.Tests;

public sealed class GateTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("gate").FullName;
    private readonly FileSignedSbomStore _store;

    public GateTests() => _store = new FileSignedSbomStore(_root);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<ReleasePromotionGate> GateAsync(FakeAdvisories advisories, SbomOptions? options = null, bool withSbom = true, params SbomComponent[] components)
    {
        options ??= new SbomOptions();
        if (withSbom)
        {
            var attester = new ReleaseSbomAttester(Samples.Generator(components.Length == 0 ? [Samples.Pkg("Lib", "1.0.0")] : components), new TestKeySigner(), options);
            await _store.SaveAsync(await attester.AttestAsync("0.1.0", [new SbomArchive("a.zip", new string('a', 64))], Ct), Ct);
        }

        return new ReleasePromotionGate(_store, new SbomValidator(), new SbomScanner(advisories, options), options);
    }

    [Fact]
    public async Task A_known_critical_vulnerability_blocks_promotion_past_canary()
    {
        var gate = await GateAsync(new FakeAdvisories(new Advisory("CVE-2026-1", AdvisorySeverity.Critical, "Lib", "1.0.0", "bad")));

        var verdict = await gate.CheckAsync("0.1.0", "canary", Ct);

        Assert.False(verdict.Allowed);
        Assert.Equal("critical_vulnerability", verdict.Reason);
        Assert.Equal(["CVE-2026-1"], verdict.Findings);
    }

    [Fact]
    public async Task A_clean_scan_allows_and_a_high_only_blocks_when_the_operator_tightens_the_setting()
    {
        var high = new Advisory("CVE-2026-2", AdvisorySeverity.High, "Lib", "1.0.0", "meh");

        Assert.True((await (await GateAsync(new FakeAdvisories())).CheckAsync("0.1.0", "canary", Ct)).Allowed);
        Assert.True((await (await GateAsync(new FakeAdvisories(high))).CheckAsync("0.1.0", "canary", Ct)).Allowed);
        Assert.False((await (await GateAsync(new FakeAdvisories(high), new SbomOptions { BlockAtOrAbove = AdvisorySeverity.High })).CheckAsync("0.1.0", "canary", Ct)).Allowed);
    }

    [Fact]
    public async Task No_sbom_or_an_unreachable_advisory_feed_holds_the_build_instead_of_passing_it()
    {
        Assert.Equal("no_sbom", (await (await GateAsync(new FakeAdvisories(), withSbom: false)).CheckAsync("0.1.0", "canary", Ct)).Reason);
        Assert.Equal("scan_unavailable", (await (await GateAsync(new FakeAdvisories { Down = true })).CheckAsync("0.1.0", "canary", Ct)).Reason);
        Assert.True((await (await GateAsync(new FakeAdvisories(), new SbomOptions { RequireSbom = false }, withSbom: false)).CheckAsync("0.1.0", "canary", Ct)).Allowed);
    }

    [Fact]
    public async Task A_denied_licence_blocks_and_an_undeclared_one_only_blocks_when_asked()
    {
        var bad = await GateAsync(new FakeAdvisories(), components: Samples.Pkg("Lib", "1.0.0", "MIT OR BUSL-1.1"));
        Assert.Equal("licence_denied", (await bad.CheckAsync("0.1.0", "early", Ct)).Reason);

        var undeclared = await GateAsync(new FakeAdvisories(), components: Samples.Pkg("Lib", "1.0.0", null));
        Assert.True((await undeclared.CheckAsync("0.1.0", "canary", Ct)).Allowed);
        var strict = await GateAsync(new FakeAdvisories(), new SbomOptions { BlockUndeclaredLicence = true }, components: Samples.Pkg("Lib", "1.0.0", null));
        Assert.Equal("licence_denied", (await strict.CheckAsync("0.1.0", "canary", Ct)).Reason);
    }

    [Fact]
    public void A_setting_cannot_loosen_the_critical_block()
    {
        Assert.Throws<ArgumentException>(() => new SbomOptions { BlockAtOrAbove = AdvisorySeverity.Medium }.Validate());
        Assert.Throws<ArgumentException>(() => new SbomOptions { BlockAtOrAbove = AdvisorySeverity.Unknown }.Validate());
    }

    [Fact]
    public async Task The_advisory_file_and_the_unconfigured_source_behave_as_documented()
    {
        var file = Path.Combine(_root, "adv.json");
        await File.WriteAllTextAsync(file, "[{\"id\":\"CVE-9\",\"severity\":\"critical\",\"package\":\"lib\",\"versions\":[\"1.0.0\"],\"summary\":\"s\"}]", Ct);

        var found = await new FileAdvisorySource(file).FindAsync([Samples.Pkg("Lib", "1.0.0"), Samples.Pkg("Lib", "2.0.0")], Ct);

        Assert.Equal("CVE-9", Assert.Single(found).Id);
        await Assert.ThrowsAsync<SbomException>(async () => await new UnconfiguredAdvisorySource().FindAsync([], Ct));
        await Assert.ThrowsAsync<SbomException>(async () => await new FileAdvisorySource(Path.Combine(_root, "missing.json")).FindAsync([], Ct));
    }
}
