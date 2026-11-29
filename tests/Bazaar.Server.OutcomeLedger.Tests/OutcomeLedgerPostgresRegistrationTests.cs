using Bazaar.Server.OutcomeLedger;
using Bazaar.Server.OutcomeLedger.Abstractions;
using Bazaar.Server.OutcomeLedger.Postgres;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Bazaar.Server.OutcomeLedger.Tests;

/// <summary>The Postgres provider picks its store at resolution time and falls back to the neutral in-memory store (no database needed).</summary>
public class OutcomeLedgerPostgresRegistrationTests
{
    [Fact]
    public void Without_a_data_source_the_neutral_in_memory_store_is_used()
    {
        var services = new ServiceCollection();
        services.AddBazaarOutcomeLedger();
        services.AddOutcomeLedgerPostgres();
        using var provider = services.BuildServiceProvider();

        Assert.IsType<InMemoryOutcomeLedgerStore>(provider.GetRequiredKeyedService<IOutcomeLedgerStore>(OutcomeLedgerStoreKeys.InMemory));
        Assert.IsType<InMemoryOutcomeLedgerStore>(provider.GetRequiredService<IOutcomeLedgerStore>());
        Assert.IsType<OutcomeRecorder>(provider.GetRequiredService<IOutcomeRecorder>());
    }

    [Fact]
    public void With_a_data_source_the_Postgres_store_is_used_whichever_order_the_registrations_run()
    {
        var services = new ServiceCollection();
        services.AddOutcomeLedgerPostgres();
        services.AddBazaarOutcomeLedger();
        using var dataSource = NpgsqlDataSource.Create("Host=127.0.0.1;Database=unused");
        services.AddSingleton(dataSource);
        using var provider = services.BuildServiceProvider();

        Assert.IsType<PgOutcomeLedgerStore>(provider.GetRequiredService<IOutcomeLedgerStore>());
    }
}
