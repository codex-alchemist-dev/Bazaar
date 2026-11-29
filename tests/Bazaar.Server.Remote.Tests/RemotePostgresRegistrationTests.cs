using Bazaar.Server.Components.Remote;
using Bazaar.Server.Remote.Postgres;
using Bazaar.Server.WebAdmin;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Bazaar.Server.Remote.Tests;

public sealed class RemotePostgresRegistrationTests
{
    [Fact]
    public void The_postgres_registration_provides_the_store_and_both_directories_over_one_data_source()
    {
        var services = new ServiceCollection();
        services.AddSingleton(NpgsqlDataSource.Create("Host=localhost"));
        services.AddBazaarRemotePostgres();
        using var sp = services.BuildServiceProvider();

        Assert.IsType<PostgresRefreshCredentialStore>(sp.GetRequiredService<IRefreshCredentialStore>());
        Assert.IsType<PostgresAdminDirectory>(sp.GetRequiredService<IAdminUserDirectory>());
        Assert.Same(sp.GetRequiredService<IAdminUserDirectory>(), sp.GetRequiredService<IAdminDeviceDirectory>());
    }

    [Fact]
    public void A_store_registered_before_the_postgres_registration_is_kept()
    {
        var services = new ServiceCollection();
        services.AddSingleton(NpgsqlDataSource.Create("Host=localhost"));
        var mine = new InMemoryRefreshCredentialStore();
        services.AddSingleton<IRefreshCredentialStore>(mine);
        services.AddBazaarRemotePostgres();
        using var sp = services.BuildServiceProvider();

        Assert.Same(mine, sp.GetRequiredService<IRefreshCredentialStore>());
    }
}
