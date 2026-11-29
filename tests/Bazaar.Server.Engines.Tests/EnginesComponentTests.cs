using Bazaar.Server.EngineDispatch;
using Bazaar.Server.Engines;
using Bazaar.Server.Engines.Postgres;
using Bazaar.Server.Engines.Postgres.Grants;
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
