using Bazaar.Server.Gateway.Catalogue.Postgres;
using Bazaar.Server.Gateway.Usage;
using Bazaar.Testing.Postgres;

namespace Bazaar.Server.Gateway.Catalogue.Postgres.Tests;

/// <summary>A database with the price_table component migrations (0001 and 0002) applied in order.</summary>
public sealed class PriceTableDb : PgFixture, IAsyncLifetime
{
    public override async ValueTask InitializeAsync()
    {
        if (PgSource.IsUnsupportedHost)
        {
            return;
        }

        await base.InitializeAsync();
        await PgRoles.EnsureNoLoginRoleAsync(DataSource, "bazaar_app");
        var assembly = typeof(PostgresPriceTableStore).Assembly;
        foreach (var name in assembly.GetManifestResourceNames().Where(n => n.EndsWith(".sql", StringComparison.Ordinal)).Order(StringComparer.Ordinal))
        {
            await using var stream = assembly.GetManifestResourceStream(name)!;
            using var reader = new StreamReader(stream);
            await using var cmd = DataSource.CreateCommand(await reader.ReadToEndAsync());
            await cmd.ExecuteNonQueryAsync();
        }
    }
}

/// <summary>The price table store on a real PostgreSQL. Skipped without BAZAAR_TEST_PG or Docker.</summary>
public sealed class PostgresPriceTableStoreDbTests(PriceTableDb db) : IClassFixture<PriceTableDb>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Source_and_confirmed_date_round_trip_and_rows_without_them_stay_null()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        var store = new PostgresPriceTableStore(db.DataSource);
        var from = new DateOnly(2026, 1, 1);
        var table = new PriceTable(
            "round-trip",
            [
                new PriceEntry("p", "sourced", from, 1m, 2m, sourceUrl: "https://example.test/pricing", confirmedOn: new DateOnly(2026, 12, 1)),
                new PriceEntry("p", "bare", from, 3m, 4m, cacheReadPerMillion: 0.3m),
            ]);

        await store.SaveAsync(table, Ct);
        var loaded = await store.LoadAsync(Ct);

        Assert.NotNull(loaded);
        Assert.Equal("round-trip", loaded.Version);
        var sourced = Assert.Single(loaded.Entries, e => e.ModelId == "sourced");
        Assert.Equal("https://example.test/pricing", sourced.SourceUrl);
        Assert.Equal(new DateOnly(2026, 12, 1), sourced.ConfirmedOn);
        var bare = Assert.Single(loaded.Entries, e => e.ModelId == "bare");
        Assert.Null(bare.SourceUrl);
        Assert.Null(bare.ConfirmedOn);
        Assert.Equal(0.3m, bare.CacheReadPerMillion);
    }
}
