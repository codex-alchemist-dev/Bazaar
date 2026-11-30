using Bazaar.Server.WebAdmin;
using Cdax.Core.Hosting;
using Cdax.Status;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Degradation.Tests;

public sealed class DegradationTests
{
    private interface IForeign;

    private sealed class Foreign : IForeign;

    private interface IOffered
    {
        string Name { get; }
    }

    private sealed class Offered(string name) : IOffered
    {
        public string Name { get; } = name;
    }

    private static ServiceProvider Build(bool withForeign, bool withComponent = true)
    {
        var services = new ServiceCollection();
        if (withComponent)
        {
            new DegradationComponent().AddServices(services, new ConfigurationBuilder().Build());
        }

        if (withForeign)
        {
            services.AddSingleton<IForeign, Foreign>();
        }

        services.TryAddSingletonOrUnavailable<IOffered>(
            "demo",
            "offered",
            [typeof(IForeign)],
            sp => new Offered("real:" + sp.GetRequiredService<IForeign>().GetType().Name),
            part => new Offered("unavailable:" + part.Reason));
        return services.BuildServiceProvider();
    }

    [Fact]
    public void Part_is_built_when_the_foreign_service_is_registered()
    {
        using var sp = Build(withForeign: true);

        Assert.Equal("real:Foreign", sp.GetRequiredService<IOffered>().Name);
        Assert.Empty(sp.GetRequiredService<IDegradedParts>().Snapshot());
    }

    [Fact]
    public void Part_falls_back_and_is_reported_when_the_foreign_service_is_missing()
    {
        using var sp = Build(withForeign: false);

        Assert.StartsWith("unavailable:", sp.GetRequiredService<IOffered>().Name, StringComparison.Ordinal);
        var part = Assert.Single(sp.GetRequiredService<IDegradedParts>().Snapshot());
        Assert.Equal("demo:offered", part.Name);
        Assert.Equal(["IForeign"], part.Missing);
    }

    [Fact]
    public void Fallback_works_without_the_degradation_module()
    {
        using var sp = Build(withForeign: false, withComponent: false);

        Assert.StartsWith("unavailable:", sp.GetRequiredService<IOffered>().Name, StringComparison.Ordinal);
        Assert.Null(sp.GetService<IDegradedParts>());
    }

    [Fact]
    public void Or_null_resolves_to_null_when_a_need_is_missing()
    {
        var services = new ServiceCollection();
        services.TryAddSingletonOrNull<IOffered>("demo", "offered", [typeof(IForeign)], _ => new Offered("real"));
        using var sp = services.BuildServiceProvider();

        Assert.Null(sp.GetService<IOffered>());
    }

    [Fact]
    public void GetOptional_reports_a_missing_service()
    {
        var services = new ServiceCollection();
        new DegradationComponent().AddServices(services, new ConfigurationBuilder().Build());
        using var sp = services.BuildServiceProvider();

        Assert.Null(sp.GetOptional<IForeign>("demo", "lookup"));
        Assert.Equal("demo:lookup", Assert.Single(sp.GetRequiredService<IDegradedParts>().Snapshot()).Name);
    }

    [Theory]
    [InlineData(false, HealthState.Degraded)]
    [InlineData(true, HealthState.Healthy)]
    public async Task Health_says_degraded_when_a_need_is_missing_and_never_failing(bool withForeign, string expected)
    {
        using var sp = Build(withForeign);

        var check = Assert.Single(await sp.GetRequiredService<IAdminHealthSource>().GetAsync(TestContext.Current.CancellationToken));

        Assert.Equal("demo:offered", check.Name);
        Assert.Equal(expected, check.State);
    }

    [Fact]
    public void Component_manifest_has_no_dependencies()
    {
        Assert.Empty(DegradationComponent.ManifestDefinition.DependsOn);
    }
}
