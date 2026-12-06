using Bazaar.Server.AgentSafety.AutoContainment;
using Bazaar.Server.AgentSafety.Persistence;
using Bazaar.Server.AgentSafety.Postgres;
using Bazaar.Server.Security;
using Bazaar.Server.Security.KillSwitch;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Bazaar.Server.AgentSafety.Tests;

public sealed class AgentSafetyPostgresRegistrationTests
{
    [Fact]
    public async Task The_postgres_stores_win_over_the_in_memory_defaults_registered_after_them()
    {
        await using var dataSource = NpgsqlDataSource.Create("Host=127.0.0.1;Database=unused");
        var services = new ServiceCollection();
        services.AddSingleton(dataSource);
        services.AddBazaarAgentSafetyPostgres();
        services.AddAgentSafety(new ConfigurationBuilder().Build());
        using var provider = services.BuildServiceProvider();

        Assert.IsType<PostgresNonceStore>(provider.GetRequiredService<INonceStore>());
        Assert.IsType<PostgresContainmentRecordStore>(provider.GetRequiredService<IContainmentRecordStore>());
    }

    [Fact]
    public async Task The_provider_component_replaces_the_stores_the_feature_component_registered_first()
    {
        await using var dataSource = NpgsqlDataSource.Create("Host=127.0.0.1;Database=unused");
        var configuration = new ConfigurationBuilder().Build();
        var services = new ServiceCollection();
        services.AddSingleton(dataSource);
        services.AddLogging();
        new AgentSafetyComponent().AddServices(services, configuration);
        new AgentSafetyPostgresComponent().AddServices(services, configuration);
        using var provider = services.BuildServiceProvider();

        Assert.IsType<PostgresNonceStore>(provider.GetRequiredService<INonceStore>());
        Assert.IsType<PostgresContainmentRecordStore>(provider.GetRequiredService<IContainmentRecordStore>());
        Assert.Equal("agent-safety", AgentSafetyPostgresComponent.ManifestDefinition.SoftDependsOn!.Single());
    }

    [Fact]
    public void With_no_data_source_the_provider_registers_the_fail_closed_stand_ins_and_resolution_does_not_throw()
    {
        var services = new ServiceCollection();
        services.AddBazaarAgentSafetyPostgres();
        using var provider = services.BuildServiceProvider();

        var nonces = Assert.IsType<UnavailableNonceStore>(provider.GetRequiredService<INonceStore>());
        Assert.IsType<UnavailableContainmentRecordStore>(provider.GetRequiredService<IContainmentRecordStore>());
        Assert.Contains("NpgsqlDataSource", nonces.Part.Reason);
    }
}
