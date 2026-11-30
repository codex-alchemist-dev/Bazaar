using Bazaar.Server.Modules.Health;
using Cdax.Kodo.Modules;

namespace Bazaar.Server.Portability.Tests;

public class PortabilityHealthTests
{
    private sealed class Jobs(ImportJobHealthSnapshot? snapshot, bool throws = false) : IImportJobHealthSource
    {
        public ValueTask<ImportJobHealthSnapshot> ReadAsync(CancellationToken ct) =>
            throws ? throw new InvalidOperationException("secret detail") : ValueTask.FromResult(snapshot!);
    }

    private sealed class Dep(string id, ModuleHealthStatus status, bool throws = false) : IPortabilityDependencyProbe
    {
        public string DependencyId => id;

        public ValueTask<ModuleHealthCheck> ProbeAsync(CancellationToken ct) =>
            throws ? throw new InvalidOperationException("boom") : ValueTask.FromResult(new ModuleHealthCheck(status, "x", DateTimeOffset.UnixEpoch));
    }

    private sealed class FailingImporter(bool throws = false) : IMappingImporter
    {
        public string Id => "failing.test";
        public string Version => "1";
        public string FormatId => "failing";
        public ImporterDeclaration Declaration => new("failing", [ImportTargetKind.VaultFile]);
        public ImporterSelfTestResult SelfTest() => throws ? throw new InvalidOperationException("boom") : new(false, "bad");
        public MappingResult Map(SourceRecord record, MappingRules rules) => MappingResult.Skip("n/a");
        public DetectResult Detect(ImportSource source) => throw new NotSupportedException();
        public IReadOnlyList<SourceRecord> Parse(ImportSource source) => throw new NotSupportedException();
    }

    private static readonly ImportJobHealthSnapshot _clean = new(0, 0, []);

    [Fact]
    public async Task Liveness_and_module_id()
    {
        var health = new PortabilityHealth([]);
        Assert.Equal("portability", health.ModuleId);
        Assert.Equal(HealthStatus.Pass, (await health.LivenessAsync(TestContext.Current.CancellationToken)).Status);
    }

    [Fact]
    public async Task Readiness_is_healthy_without_a_job_source_or_with_clean_jobs()
    {
        var ct = TestContext.Current.CancellationToken;
        Assert.Equal(HealthStatus.Pass, (await new PortabilityHealth([]).ReadinessAsync(ct)).Status);
        Assert.Equal(HealthStatus.Pass, (await new PortabilityHealth([], new Jobs(_clean)).ReadinessAsync(ct)).Status);
    }

    [Fact]
    public async Task Readiness_is_degraded_for_each_alert_kind()
    {
        var health = new PortabilityHealth([], new Jobs(new(1, 2, ["trello.json"])));
        var check = await health.ReadinessAsync(TestContext.Current.CancellationToken);
        Assert.Equal(HealthStatus.Warn, check.Status);
        Assert.Contains("failed verification", check.Reason);
        Assert.Contains("stalled", check.Reason);
        Assert.Contains("crash loop", check.Reason);
        Assert.DoesNotContain("trello", check.Reason);
    }

    [Fact]
    public void Alerts_are_pure_and_ordered()
    {
        Assert.Empty(PortabilityJobAlerts.Evaluate(_clean));
        var kinds = PortabilityJobAlerts.Evaluate(new(1, 1, ["a"])).Select(a => a.Kind);
        Assert.Equal(["failed_verify", "stalled", "parser_crash_loop"], kinds);
    }

    [Fact]
    public async Task Readiness_is_unknown_when_the_source_throws_and_hides_the_message()
    {
        var check = await new PortabilityHealth([], new Jobs(null, throws: true)).ReadinessAsync(TestContext.Current.CancellationToken);
        Assert.Equal(HealthStatus.Unknown, check.Status);
        Assert.DoesNotContain("secret", check.Reason);
    }

    [Fact]
    public async Task Dependencies_are_declared_soft_and_a_bad_probe_warns_readiness()
    {
        var ct = TestContext.Current.CancellationToken;
        var health = new PortabilityHealth([], dependencies: [new Dep("sandbox", ModuleHealthStatus.Failing), new Dep("other", ModuleHealthStatus.Healthy)]);
        Assert.Equal(["sandbox", "other"], health.Dependencies.Select(d => d.Id));
        Assert.All(health.Dependencies, d => Assert.Equal(DependencyKind.Soft, d.Kind));
        var ready = await health.ReadinessAsync(ct);
        Assert.Equal(HealthStatus.Warn, ready.Status);
        Assert.Contains("sandbox", ready.Reason);
        Assert.DoesNotContain("other", ready.Reason);
        Assert.Empty(new PortabilityHealth([]).Dependencies);
    }

    [Fact]
    public async Task A_throwing_dependency_probe_makes_readiness_unknown_and_hides_the_message()
    {
        var health = new PortabilityHealth([], dependencies: [new Dep("other", ModuleHealthStatus.Healthy, throws: true)]);
        var ready = await health.ReadinessAsync(TestContext.Current.CancellationToken);
        Assert.Equal(HealthStatus.Unknown, ready.Status);
        Assert.DoesNotContain("boom", ready.Reason);
    }

    [Fact]
    public async Task Self_test_with_no_importers_is_unknown_not_healthy()
    {
        var check = await new PortabilityHealth([]).SelfTestAsync(SelfTestScope.Quick, TestContext.Current.CancellationToken);
        Assert.Equal(HealthStatus.Unknown, check.Status);
    }

    [Theory]
    [InlineData(SelfTestScope.Quick)]
    [InlineData(SelfTestScope.Full)]
    public async Task Self_test_passes_for_the_built_in_importers(SelfTestScope scope)
    {
        var health = new PortabilityHealth([new TrelloMappingImporter(), new DocxMappingImporter(), new ObsidianMappingImporter(), new MilanoteMappingImporter(), new MiroMappingImporter()]);
        var check = await health.SelfTestAsync(scope, TestContext.Current.CancellationToken);
        Assert.Equal(HealthStatus.Pass, check.Status);
    }

    [Fact]
    public async Task Self_test_fails_and_names_only_the_importer_id()
    {
        var check = await new PortabilityHealth([new FailingImporter()]).SelfTestAsync(SelfTestScope.Quick, TestContext.Current.CancellationToken);
        Assert.Equal(HealthStatus.Fail, check.Status);
        Assert.Contains("failing.test", check.Reason);
        Assert.DoesNotContain("bad", check.Reason);
    }

    [Fact]
    public async Task Self_test_treats_a_throwing_importer_as_failed()
    {
        var check = await new PortabilityHealth([new FailingImporter(throws: true)]).SelfTestAsync(SelfTestScope.Quick, TestContext.Current.CancellationToken);
        Assert.Equal(HealthStatus.Fail, check.Status);
    }

    [Fact]
    public async Task Self_test_reports_a_real_duration_for_a_run_that_did_work()
    {
        var check = await new PortabilityHealth([new FailingImporter()]).SelfTestAsync(SelfTestScope.Quick, TestContext.Current.CancellationToken);
        Assert.True(check.Duration >= TimeSpan.Zero);
        Assert.True(check.LeftNoResidue);
    }
}
