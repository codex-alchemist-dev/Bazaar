using Bazaar.Degradation;
using Bazaar.Server.OutcomeLedger;
using Bazaar.Server.OutcomeLedger.Abstractions;
using Bazaar.Server.OutcomeLedger.Postgres;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Bazaar.Server.OutcomeLedger.Tests;

/// <summary>The Postgres provider picks its store at resolution time and falls back to the neutral fail-closed store (no database needed).</summary>
public class OutcomeLedgerPostgresRegistrationTests
{
    [Fact]
    public async Task Without_a_data_source_the_neutral_unavailable_store_is_used_and_refuses_appends()
    {
        var services = new ServiceCollection();
        services.AddBazaarOutcomeLedger();
        services.AddOutcomeLedgerPostgres();
        using var provider = services.BuildServiceProvider();

        Assert.IsType<UnavailableOutcomeLedgerStore>(provider.GetRequiredKeyedService<IOutcomeLedgerStore>(OutcomeLedgerStoreKeys.Fallback));
        var store = Assert.IsType<UnavailableOutcomeLedgerStore>(provider.GetRequiredService<IOutcomeLedgerStore>());
        Assert.IsType<OutcomeRecorder>(provider.GetRequiredService<IOutcomeRecorder>());
        await Assert.ThrowsAsync<PartUnavailableException>(() => store.AppendAsync(null!, DateTimeOffset.UnixEpoch, TestContext.Current.CancellationToken));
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

    [Fact]
    public void The_reader_resolves_only_with_a_data_source()
    {
        var without = new ServiceCollection();
        without.AddBazaarOutcomeLedger();
        without.AddOutcomeLedgerPostgres();
        using var bare = without.BuildServiceProvider();
        Assert.Null(bare.GetService<IOutcomeLedgerReader>());

        var with = new ServiceCollection();
        with.AddOutcomeLedgerPostgres();
        using var dataSource = NpgsqlDataSource.Create("Host=127.0.0.1;Database=unused");
        with.AddSingleton(dataSource);
        using var provider = with.BuildServiceProvider();
        Assert.IsType<PgOutcomeLedgerReader>(provider.GetRequiredService<IOutcomeLedgerReader>());
    }
}
