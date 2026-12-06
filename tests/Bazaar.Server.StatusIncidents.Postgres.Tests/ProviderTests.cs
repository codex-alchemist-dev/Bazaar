using Bazaar.Server.StatusIncidents.Abstractions;
using Cdax.Core;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Bazaar.Server.StatusIncidents.Postgres.Tests;

/// <summary>Manifest and registration checks. They need no database: the data source is built but never opened.</summary>
public sealed class ProviderTests
{
    [Fact]
    public void Manifest_is_an_optional_provider_depending_on_the_base_module()
    {
        var m = StatusIncidentsPostgresComponent.ManifestDefinition;

        Assert.Equal("status-incidents-postgres", m.Id);
        Assert.Equal(ComponentKind.Provider, m.Kind);
        Assert.False(m.EnabledByDefault);
        Assert.Equal(["status-incidents"], m.DependsOn);
        Assert.False(string.IsNullOrWhiteSpace(m.Description));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Registration_replaces_the_unbound_defaults_in_either_order(bool baseFirst)
    {
        await using var dataSource = NpgsqlDataSource.Create("Host=localhost;Database=unused");
        var services = new ServiceCollection();
        services.AddSingleton(dataSource);
        if (baseFirst)
        {
            StatusIncidentsComponent.AddBazaarStatusIncidents(services);
            services.AddBazaarStatusIncidentsPostgres();
        }
        else
        {
            services.AddBazaarStatusIncidentsPostgres();
            StatusIncidentsComponent.AddBazaarStatusIncidents(services);
        }

        await using var provider = services.BuildServiceProvider();

        Assert.IsType<PostgresStatusComponentStore>(provider.GetRequiredService<IStatusComponentStore>());
        Assert.IsType<PostgresStatusIncidentStore>(provider.GetRequiredService<IStatusIncidentStore>());
        Assert.IsType<PostgresStatusSnapshotStore>(provider.GetRequiredService<IStatusSnapshotStore>());
    }

    [Fact]
    public void Component_registers_the_stores_and_not_the_in_memory_ones()
    {
        var services = new ServiceCollection();

        StatusIncidentsComponent.AddBazaarStatusIncidents(services);
        services.AddBazaarStatusIncidentsPostgres();

        Assert.DoesNotContain(services, d => d.ImplementationType?.Name.StartsWith("InMemory", StringComparison.Ordinal) == true);
    }
}
