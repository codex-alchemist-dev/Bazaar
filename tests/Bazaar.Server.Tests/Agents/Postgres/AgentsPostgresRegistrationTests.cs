using Bazaar.Server.Agents.Postgres;
using Bazaar.Server.Gc.Edit;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Bazaar.Server.Tests.Agents.Postgres;

/// <summary>The Postgres agents provider registers its GC use source once, however many composition paths call it.</summary>
public sealed class AgentsPostgresRegistrationTests
{
    [Fact]
    public void Registering_the_provider_twice_is_harmless_and_resolves_one_use_source()
    {
        var services = new ServiceCollection();
        services.AddSingleton(NpgsqlDataSource.Create("Host=127.0.0.1;Port=1;Database=bazaar"));

        services.AddBazaarAgentsPostgres();
        services.AddBazaarAgentsPostgres();

        using var provider = services.BuildServiceProvider();
        var sources = provider.GetServices<IGcMessageUseSource>().ToList();
        var source = Assert.Single(sources);
        Assert.IsType<InboxMessageUseSource>(source);
    }
}
