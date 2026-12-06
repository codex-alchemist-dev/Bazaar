using Bazaar.Server.Identity.Kek;
using Bazaar.Server.Identity.Kek.Postgres;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Bazaar.Server.Host.Tests;

/// <summary>
/// Guards the KEK Postgres registration: two factory lambdas against one service type used to throw at host startup
/// ("indistinguishable from other services") because TryAddEnumerable needs distinct implementation types.
/// </summary>
public sealed class IdentityKekPostgresRegistrationTests
{
    [Fact]
    public async Task Registration_does_not_throw_and_resolves_both_rewrap_stores_with_validation()
    {
        var services = new ServiceCollection();
        services.AddSingleton(NpgsqlDataSource.Create("Host=localhost;Database=unused"));
        services.AddBazaarIdentityKekPostgres();
        services.AddBazaarIdentityKekPostgres(); // idempotent

        await using var sp = services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });

        var stores = sp.GetServices<IKekRewrapStore>().Select(s => s.GetType()).ToArray();
        Assert.Equal(2, stores.Length);
        Assert.Contains(typeof(PostgresKekRewrapStore), stores);
        Assert.Contains(typeof(PostgresSoulDekRewrapStore), stores);
        Assert.IsType<PostgresSoulDekStore>(sp.GetRequiredService<ISoulDekStore>());
    }
}
