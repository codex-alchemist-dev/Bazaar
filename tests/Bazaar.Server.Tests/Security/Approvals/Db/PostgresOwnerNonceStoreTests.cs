using Bazaar.Approvals;
using Bazaar.Approvals.Db;
using Bazaar.Testing.Postgres;

namespace Bazaar.Server.Tests.Security.Approvals.Db;

/// <summary>The durable owner nonce store (doc 32 section 5a): a nonce is spent once, even across store instances.</summary>
public sealed class PostgresOwnerNonceStoreTests
{
    private static readonly DateTimeOffset _expires = new(2026, 11, 16, 12, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static void SkipWithoutDatabase() =>
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");

    private static byte[] Nonce(byte seed) => Enumerable.Range(0, 16).Select(i => (byte)(seed + i)).ToArray();

    [Fact]
    public async Task A_nonce_is_spent_once_even_through_a_new_store_instance()
    {
        SkipWithoutDatabase();
        await using var db = await ApprovalTestDb.CreateAsync(Ct);
        var first = new PostgresOwnerNonceStore(db.DataSource);

        Assert.True(await first.TryUseAsync(Nonce(1), _expires, Ct));
        Assert.True(await new PostgresOwnerNonceStore(db.DataSource).TryUseAsync(Nonce(2), _expires, Ct));
        Assert.False(await new PostgresOwnerNonceStore(db.DataSource).TryUseAsync(Nonce(1), _expires, Ct));
    }

    [Fact]
    public async Task Parallel_inserts_of_the_same_nonce_let_exactly_one_succeed()
    {
        SkipWithoutDatabase();
        await using var db = await ApprovalTestDb.CreateAsync(Ct);

        // Separate store instances over the one data source, as concurrent merge requests would be: the insert-if-absent
        // is a single statement, so the database (not a lock in this process) decides the winner.
        var results = await Task.WhenAll(Enumerable.Range(0, 16).Select(_ =>
            Task.Run(() => new PostgresOwnerNonceStore(db.DataSource).TryUseAsync(Nonce(7), _expires, Ct))));

        Assert.Equal(1, results.Count(spent => spent));
        Assert.False(await new PostgresOwnerNonceStore(db.DataSource).TryUseAsync(Nonce(7), _expires, Ct));
    }

    [Fact]
    public async Task Parallel_inserts_of_different_nonces_all_succeed_once()
    {
        SkipWithoutDatabase();
        await using var db = await ApprovalTestDb.CreateAsync(Ct);

        var first = await Task.WhenAll(Enumerable.Range(0, 8).Select(i =>
            Task.Run(() => new PostgresOwnerNonceStore(db.DataSource).TryUseAsync(Nonce((byte)(40 + i)), _expires, Ct))));
        var second = await Task.WhenAll(Enumerable.Range(0, 8).Select(i =>
            Task.Run(() => new PostgresOwnerNonceStore(db.DataSource).TryUseAsync(Nonce((byte)(40 + i)), _expires, Ct))));

        Assert.All(first, spent => Assert.True(spent));
        Assert.All(second, spent => Assert.False(spent));
    }

    [Fact]
    public async Task Purge_removes_only_expired_nonces()
    {
        SkipWithoutDatabase();
        await using var db = await ApprovalTestDb.CreateAsync(Ct);
        var store = new PostgresOwnerNonceStore(db.DataSource);
        await store.TryUseAsync(Nonce(1), _expires.AddHours(-1), Ct);
        await store.TryUseAsync(Nonce(2), _expires, Ct);

        Assert.Equal(1, await store.PurgeExpiredAsync(_expires.AddMinutes(-30), Ct));
        Assert.True(await store.TryUseAsync(Nonce(1), _expires, Ct));
    }
}
