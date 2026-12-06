using Bazaar.Server.Alerts;
using Bazaar.Server.Host.Composition;
using Bazaar.Server.IssueFiler;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Host.Tests;

/// <summary>
/// The Alert and Issue Filer Postgres providers are components (BAZAAR-COMPONENTS.md sections 2.3 and 3): they sit in the distribution,
/// follow their neutral module's default, and the host registers their stores only while they are enabled.
/// </summary>
public sealed class ProviderComponentWiringTests
{
    private static ServiceCollection Compose(params (string Id, bool Enabled)[] overrides)
    {
        var settings = new Dictionary<string, string?>
        {
            ["Bazaar:Host:DataRoot"] = Path.Combine(Path.GetTempPath(), "bazaar-host-test-" + Guid.NewGuid().ToString("N")),
            ["Bazaar:DevAuth:Enabled"] = "true",
            ["Bazaar:DevAuth:TokenSecret"] = "dev-secret-for-graph-test",
        };
        foreach (var (id, enabled) in overrides)
        {
            settings["Cdax:Modules:" + id + ":Enabled"] = enabled ? "true" : "false";
        }

        var services = new ServiceCollection();
        services.AddBazaarHostApplication(new ConfigurationBuilder().AddInMemoryCollection(settings).Build());
        return services;
    }

    [Fact]
    public void Both_providers_are_listed_with_manifests_that_depend_on_their_neutral_module()
    {
        var manifests = HostComponents.All.Select(c => c.Manifest).ToDictionary(m => m.Id);

        var alerts = manifests["alerts-postgres"];
        Assert.Equal(["alerts"], alerts.DependsOn);
        Assert.Equal(manifests["alerts"].EnabledByDefault, alerts.EnabledByDefault);
        Assert.False(string.IsNullOrWhiteSpace(alerts.Description));
        Assert.NotEmpty(alerts.Tags!);

        var filer = manifests["issue-filer-postgres"];
        Assert.Equal(["issue-filer"], filer.DependsOn);
        Assert.Equal(manifests["issue-filer"].EnabledByDefault, filer.EnabledByDefault);
        Assert.False(string.IsNullOrWhiteSpace(filer.Description));
        Assert.NotEmpty(filer.Tags!);
    }

    [Fact]
    public void Alert_store_is_registered_only_while_the_provider_is_enabled()
    {
        static bool Has(IServiceCollection s) => s.Any(d => d.ServiceType == typeof(IAlertStore));

        Assert.True(Has(Compose()));
        Assert.False(Has(Compose(("alerts-postgres", false))));
    }

    [Fact]
    public void Issue_ledger_follows_the_provider_and_is_off_by_default_like_the_module()
    {
        static bool Has(IServiceCollection s) => s.Any(d => d.ServiceType == typeof(IIssueLedgerWriter));

        Assert.False(Has(Compose()));
        Assert.True(Has(Compose(("issue-filer", true), ("issue-filer-postgres", true))));
    }
}
