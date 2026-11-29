using Bazaar.Server.WebAdmin;
using Cdax.Status;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Bazaar.Server.StatusProviders.Tests;

public sealed class StatusProvidersRegistrationTests
{
    [Fact]
    public async Task Postgres_provider_supplies_the_facts_behind_the_status_sources()
    {
        await using var dataSource = NpgsqlDataSource.Create("Host=localhost;Database=none");
        var services = new ServiceCollection();
        services.AddSingleton(dataSource);
        services.AddBazaarStatusProviders();
        services.AddBazaarStatusProvidersPostgres();
        await using var provider = services.BuildServiceProvider();

        Assert.IsType<PostgresStatusFactsSource>(provider.GetRequiredService<IStatusFactsSource>());
        Assert.IsType<AgentQueueDepthSource>(provider.GetRequiredService<IAdminQueueDepthSource>());
        Assert.IsType<CoreHealthSource>(provider.GetRequiredService<IAdminHealthSource>());
    }

    [Fact]
    public void Feature_registration_alone_does_not_build_a_facts_source()
    {
        var services = new ServiceCollection();
        services.AddBazaarStatusProviders();
        Assert.DoesNotContain(services, d => d.ServiceType == typeof(IStatusFactsSource));
    }
}
