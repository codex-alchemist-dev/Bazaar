using Bazaar.Contracts.Engines;
using Bazaar.Server.EngineDispatch;
using Bazaar.Server.Engines;
using Bazaar.Server.Engines.Postgres;
using Bazaar.Server.Engines.Postgres.Grants;
using Bazaar.Server.Engines.Registry;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Bazaar.Server.Engines.Tests;

public sealed class EnginesComponentTests
{
    [Fact]
    public void Component_alone_registers_no_grant_reader()
    {
        var services = new ServiceCollection();
        using var dataSource = NpgsqlDataSource.Create("Host=localhost;Database=none");
        services.AddSingleton(dataSource);
        new EnginesComponent().AddServices(services, new ConfigurationBuilder().Build());

        using var provider = services.BuildServiceProvider();

        Assert.Null(provider.GetService<IEngineGrantReader>());
        Assert.Equal("engines", EnginesComponent.ManifestDefinition.MigrationNamespace);
    }

    [Fact]
    public void The_registry_is_filled_from_every_manifest_the_engine_components_register()
    {
        var services = new ServiceCollection();
        new EnginesComponent().AddServices(services, new ConfigurationBuilder().Build());
        services.AddSingleton(new EngineManifest("alpha", "0.1.0", [EngineCapability.ScriptCheck], NeedsGuiHost: false));
        services.AddSingleton(new EngineManifest("beta", "0.1.0", [EngineCapability.ScriptCheck], NeedsGuiHost: false));

        using var provider = services.BuildServiceProvider();
        var registry = provider.GetRequiredService<EngineCapabilityRegistry>();

        Assert.Equal(["alpha", "beta"], registry.AdaptersWithCapability(EngineCapability.ScriptCheck));
        Assert.Same(registry, provider.GetRequiredService<EngineCapabilityRegistry>());
    }

    [Fact]
    public void A_duplicate_engine_manifest_fails_when_the_registry_is_built()
    {
        var services = new ServiceCollection();
        new EnginesComponent().AddServices(services, new ConfigurationBuilder().Build());
        services.AddSingleton(new EngineManifest("alpha", "0.1.0", [EngineCapability.ScriptCheck], NeedsGuiHost: false));
        services.AddSingleton(new EngineManifest("alpha", "0.2.0", [EngineCapability.Import], NeedsGuiHost: false));

        using var provider = services.BuildServiceProvider();

        Assert.Throws<InvalidOperationException>(() => provider.GetRequiredService<EngineCapabilityRegistry>());
    }

    [Fact]
    public void Postgres_registration_adds_the_postgres_grant_reader_over_the_host_data_source()
    {
        var services = new ServiceCollection();
        using var dataSource = NpgsqlDataSource.Create("Host=localhost;Database=none");
        services.AddSingleton(dataSource);
        new EnginesComponent().AddServices(services, new ConfigurationBuilder().Build());
        services.AddBazaarEnginesPostgres();

        using var provider = services.BuildServiceProvider();

        Assert.IsType<PostgresEngineGrantReader>(provider.GetRequiredService<IEngineGrantReader>());
        Assert.IsType<EngineGrantStore>(provider.GetRequiredService<EngineGrantStore>());
    }
}
