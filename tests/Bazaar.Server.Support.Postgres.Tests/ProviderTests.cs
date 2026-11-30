using Bazaar.Server.Support.Abstractions;
using Cdax.Core;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Bazaar.Server.Support.Postgres.Tests;

/// <summary>Manifest and registration checks. They need no database: the data source is built but never opened.</summary>
public sealed class ProviderTests
{
    [Fact]
    public void Manifest_is_an_optional_provider_depending_on_the_base_module()
    {
        var m = SupportPostgresComponent.ManifestDefinition;

        Assert.Equal("support-postgres", m.Id);
        Assert.Equal(ComponentKind.Provider, m.Kind);
        Assert.False(m.EnabledByDefault);
        Assert.Equal(["support"], m.DependsOn);
        Assert.False(string.IsNullOrWhiteSpace(m.Description));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Registration_replaces_the_unbound_default_in_either_order(bool baseFirst)
    {
        await using var dataSource = NpgsqlDataSource.Create("Host=localhost;Database=unused");
        var services = new ServiceCollection();
        services.AddSingleton(dataSource);
        if (baseFirst)
        {
            SupportComponent.AddBazaarSupport(services);
            services.AddBazaarSupportPostgres();
        }
        else
        {
            services.AddBazaarSupportPostgres();
            SupportComponent.AddBazaarSupport(services);
        }

        await using var provider = services.BuildServiceProvider();

        Assert.IsType<PostgresTicketStore>(provider.GetRequiredService<ITicketStore>());
    }
}
