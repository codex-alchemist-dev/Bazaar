using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.AuditSinks.Tests;

public sealed class AuditSinksComponentTests
{
    private static readonly string[] _dependsOn = ["audit"];

    [Fact]
    public void Manifest_is_a_feature_on_the_audit_log()
    {
        var manifest = new AuditSinksComponent().Manifest;

        Assert.Equal("audit-sinks", manifest.Id);
        Assert.Equal(Cdax.Core.ComponentKind.Feature, manifest.Kind);
        Assert.Equal(_dependsOn, manifest.DependsOn);
        Assert.Contains("feature:audit-sinks", manifest.Provides);
    }

    [Fact]
    public void It_registers_no_sink_and_starts_no_dispatcher_by_default()
    {
        var services = new ServiceCollection();

        new AuditSinksComponent().AddServices(services, new ConfigurationBuilder().Build());

        // Only the module health contract is registered: no sink, no dispatcher.
        Assert.NotEmpty(services);
        Assert.All(services, d => Assert.Equal("IModuleHealth", d.ServiceType.Name));
    }
}
