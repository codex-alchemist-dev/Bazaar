using Bazaar.Server.CompanyMemory.Postgres;
using Bazaar.Server.Knowledge.CompanyMemory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Bazaar.Server.CompanyMemory.Tests;

/// <summary>The Postgres registration picks the index from the container, without connecting to a database.</summary>
public sealed class CompanyMemoryPostgresServiceCollectionTests
{
    [Fact]
    public void Without_a_data_source_the_in_memory_index_stays()
    {
        var services = new ServiceCollection();
        new CompanyMemoryComponent().AddServices(services, new ConfigurationBuilder().Build());
        services.AddBazaarCompanyMemoryPostgres();
        using var provider = services.BuildServiceProvider();

        Assert.IsType<InMemoryDecisionLinkIndex>(provider.GetRequiredService<IDecisionLinkIndex>());
    }

    [Fact]
    public async Task With_a_data_source_the_index_is_the_Postgres_one_and_stays_a_singleton()
    {
        await using var dataSource = NpgsqlDataSource.Create("Host=localhost;Database=unused");
        var services = new ServiceCollection();
        services.AddSingleton(dataSource);
        new CompanyMemoryComponent().AddServices(services, new ConfigurationBuilder().Build());
        services.AddBazaarCompanyMemoryPostgres();
        using var provider = services.BuildServiceProvider();

        var index = provider.GetRequiredService<IDecisionLinkIndex>();
        Assert.IsType<PgDecisionLinkIndex>(index);
        Assert.Same(index, provider.GetRequiredService<IDecisionLinkIndex>());
    }

    [Fact]
    public async Task Registering_before_the_component_keeps_the_Postgres_index()
    {
        await using var dataSource = NpgsqlDataSource.Create("Host=localhost;Database=unused");
        var services = new ServiceCollection();
        services.AddSingleton(dataSource);
        services.AddBazaarCompanyMemoryPostgres();
        new CompanyMemoryComponent().AddServices(services, new ConfigurationBuilder().Build());
        using var provider = services.BuildServiceProvider();

        Assert.IsType<PgDecisionLinkIndex>(provider.GetRequiredService<IDecisionLinkIndex>());
    }
}
