using Bazaar.Server.Agents.Data;
using Bazaar.Server.Agents.Postgres;
using Bazaar.Server.Agents.Turns;
using Bazaar.Server.Mentions;
using Bazaar.Server.Mentions.Postgres;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Bazaar.Server.Tests.Agents.Turns;

public sealed class AgentTurnsComponentTests
{
    [Fact]
    public async Task Postgres_provider_registers_the_agent_repository_without_connecting()
    {
        using var dataSource = NpgsqlDataSource.Create("Host=127.0.0.1;Port=1;Database=bazaar");
        var services = new ServiceCollection();
        services.AddSingleton(dataSource);
        services.AddBazaarMentionsPostgres();
        services.AddBazaarAgentsPostgres();

        services.AddCdaxModules(new ConfigurationBuilder().Build(), [new AgentTurnsComponent()]);

        await using var provider = services.BuildServiceProvider();
        Assert.NotNull(provider.GetRequiredService<AgentRepository>());
    }

    [Fact]
    public async Task Component_registers_the_handle_store_as_the_agent_handle_assigner_with_the_postgres_provider()
    {
        using var dataSource = NpgsqlDataSource.Create("Host=127.0.0.1;Port=1;Database=bazaar");
        var services = new ServiceCollection();
        services.AddSingleton(dataSource);
        services.AddBazaarMentionsPostgres();

        services.AddCdaxModules(new ConfigurationBuilder().Build(), [new AgentTurnsComponent()]);

        await using var provider = services.BuildServiceProvider();
        var assigner = provider.GetRequiredService<IAgentHandleAssigner>();
        Assert.IsType<PrincipalHandleRepository>(assigner);
        Assert.Same(provider.GetRequiredService<PrincipalHandleRepository>(), assigner);
    }
}
