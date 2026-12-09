using System.Net;
using System.Collections.Immutable;
using Npgsql;

namespace Bazaar.Server.VmEgress.Postgres.Tests;

/// <summary>The contract against Postgres, plus what only a durable store can show: the kill switch survives a restart and concurrent blocks never share an epoch.</summary>
[Trait("Category", "Postgres")]
public sealed class PostgresEgressAllowlistStoreContractTests : EgressAllowlistStoreContract
{
    private Bazaar.Testing.Postgres.PgTestDatabase? _db;
    private NpgsqlDataSource? _source;

    protected override async Task<IEgressAllowlistStore> OpenAsync(CancellationToken ct)
    {
        _db = await EgressDatabase.CreateAsync(ct);
        _source = NpgsqlDataSource.Create(_db.ConnectionString);
        return new PostgresEgressAllowlistStore(_source);
    }

    protected override async ValueTask CloseAsync()
    {
        if (_source is not null)
            await _source.DisposeAsync();
        if (_db is not null)
            await _db.DisposeAsync();
    }

    [Fact]
    public async Task A_block_survives_a_restart_on_the_same_database()
    {
        var ct = TestContext.Current.CancellationToken;
        var epoch = await Store.BlockAsync("agent-a", ct);

        await using var restarted = NpgsqlDataSource.Create(_db!.ConnectionString);
        var fresh = new PostgresEgressAllowlistStore(restarted);

        Assert.True(await fresh.IsBlockedAsync("agent-a", ct));
        Assert.Equal(epoch, await fresh.GetBlockEpochAsync("agent-a", ct));
    }

    [Fact]
    public async Task Approved_rules_survive_a_restart_on_the_same_database()
    {
        var ct = TestContext.Current.CancellationToken;
        await Store.SaveAsync("agent-a", new EgressRules(ImmutableArray.Create("example.com"), IPAddress.Parse("10.0.0.5"), 8443), ct);

        await using var restarted = NpgsqlDataSource.Create(_db!.ConnectionString);
        var read = await new PostgresEgressAllowlistStore(restarted).GetAsync("agent-a", ct);

        Assert.Equal(["example.com"], read!.AllowedDestinations);
    }

    [Fact]
    public async Task Concurrent_blocks_each_get_a_distinct_epoch_with_no_gap()
    {
        var ct = TestContext.Current.CancellationToken;
        var tasks = Enumerable.Range(0, 20).Select(_ => Store.BlockAsync("agent-a", ct)).ToArray();

        var epochs = await Task.WhenAll(tasks);

        Assert.Equal(Enumerable.Range(1, 20).Select(i => (long)i), epochs.Order());
        Assert.Equal(20L, await Store.GetBlockEpochAsync("agent-a", ct));
    }
}
