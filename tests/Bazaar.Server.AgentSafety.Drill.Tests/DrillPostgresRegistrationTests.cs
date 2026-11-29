using Bazaar.Server.AgentSafety.Drill.Persistence;
using Bazaar.Server.AgentSafety.Drill.Postgres;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Bazaar.Server.AgentSafety.Drill.Tests;

public sealed class DrillPostgresRegistrationTests
{
    [Fact]
    public async Task The_postgres_result_store_replaces_the_in_memory_default_whichever_registers_first()
    {
        await using var dataSource = NpgsqlDataSource.Create("Host=127.0.0.1;Database=unused");

        var drillFirst = new ServiceCollection();
        drillFirst.AddSingleton(dataSource);
        drillFirst.AddBazaarKillSwitchDrill();
        drillFirst.AddBazaarKillSwitchDrillPostgres();
        using var first = drillFirst.BuildServiceProvider();
        Assert.IsType<PostgresDrillResultStore>(first.GetRequiredService<IDrillResultStore>());

        var postgresFirst = new ServiceCollection();
        postgresFirst.AddSingleton(dataSource);
        postgresFirst.AddBazaarKillSwitchDrillPostgres();
        postgresFirst.AddBazaarKillSwitchDrill();
        using var second = postgresFirst.BuildServiceProvider();
        Assert.IsType<PostgresDrillResultStore>(second.GetRequiredService<IDrillResultStore>());
    }
}
