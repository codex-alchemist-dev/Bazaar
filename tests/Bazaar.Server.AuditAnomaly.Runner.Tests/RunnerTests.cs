using Bazaar.Server.AuditAnomaly.Jobs;
using Bazaar.Server.AuditAnomaly.Scope;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.AuditAnomaly.Runner.Tests;

public sealed class RunnerTests
{
    private static ConfiguredAgentScopeProvider Provider(string? global, params (string Principal, string List)[] own) =>
        new(ConfiguredAgentScopeProvider.Parse(global), own.ToDictionary(o => o.Principal, o => ConfiguredAgentScopeProvider.Parse(o.List), StringComparer.Ordinal));

    [Fact]
    public void No_list_means_everything_is_in_scope() => Assert.True(Provider(null).IsInScope("a", "secret", null));

    [Fact]
    public void Global_list_allows_exact_and_prefix_matches()
    {
        var p = Provider("gc_message, kanban_*");
        Assert.True(p.IsInScope("a", "gc_message", null));
        Assert.True(p.IsInScope("a", "kanban_card", null));
        Assert.False(p.IsInScope("a", "personal_field", null));
    }

    [Fact]
    public void Principal_list_replaces_the_global_list()
    {
        var p = Provider("gc_message", ("a", "kanban_*"));
        Assert.False(p.IsInScope("a", "gc_message", null));
        Assert.True(p.IsInScope("a", "kanban_card", null));
        Assert.True(p.IsInScope("b", "gc_message", null));
    }

    [Fact]
    public void Component_reads_the_configured_lists()
    {
        var cfg = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Bazaar:AuditAnomaly:Scope:AllowedObjectTypes"] = "gc_message",
            ["Bazaar:AuditAnomaly:Scope:Principals:agent-9"] = "vault_*",
        }).Build();
        var services = new ServiceCollection();
        new AuditAnomalyScopeComponent().AddServices(services, cfg);
        var scope = services.BuildServiceProvider().GetRequiredService<IAgentScopeProvider>();
        Assert.True(scope.IsInScope("agent-1", "gc_message", null));
        Assert.True(scope.IsInScope("agent-9", "vault_note", null));
        Assert.False(scope.IsInScope("agent-9", "gc_message", null));
    }

    [Theory]
    [InlineData(null, 60)]
    [InlineData("5", 60)]
    [InlineData("abc", 60)]
    [InlineData("10", 10)]
    [InlineData("300", 300)]
    public void Interval_uses_default_below_floor(string? value, int expected)
    {
        var cfg = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { [AuditAnomalyJobsComponent.IntervalKey] = value }).Build();
        Assert.Equal(expected, AuditAnomalyJobsComponent.ReadSeconds(cfg));
    }

    [Fact]
    public void Job_kind_is_stable() => Assert.Equal("audit-anomaly.evaluate", AnomalyEvaluateJobHandler.JobKind);
}
