using Bazaar.Server.Gateway.Usage;
using Microsoft.Extensions.Configuration;

namespace Bazaar.Server.Gateway.Catalogue.Tests;

public class PriceTablesTests
{
    private static readonly DateTimeOffset _at = new(2026, 11, 22, 10, 0, 0, TimeSpan.Zero);

    private sealed class MemoryStore(PriceTable? initial = null) : IPriceTableStore
    {
        public PriceTable? Saved { get; private set; } = initial;

        public ValueTask<PriceTable?> LoadAsync(CancellationToken ct) => ValueTask.FromResult(Saved);

        public ValueTask SaveAsync(PriceTable table, CancellationToken ct)
        {
            Saved = table;
            return ValueTask.CompletedTask;
        }
    }

    [Fact]
    public void The_shipped_default_prices_the_claude_lane_models()
    {
        var table = PriceTables.LoadDefault();

        var haiku = table.Lookup("anthropic-direct", "claude-haiku-5-5", _at);
        Assert.NotNull(haiku);
        Assert.Equal(0.10m, haiku.InputPerMillion);
        Assert.Equal(0.50m, haiku.OutputPerMillion);
        Assert.NotNull(table.Lookup("anthropic-direct", "claude-sonnet-5-5", _at));
        Assert.NotNull(table.Lookup("anthropic-direct", "claude-opus-5-5", _at));
        Assert.Null(table.Lookup("anthropic-direct", "unlisted", _at));
    }

    [Fact]
    public void With_no_store_the_default_is_used()
    {
        var table = PriceTables.Resolve(new ConfigurationBuilder().Build(), store: null);

        Assert.Equal(PriceTables.LoadDefault().Version, table.Version);
    }

    [Fact]
    public void An_empty_store_is_seeded_with_the_default_and_a_stored_table_wins()
    {
        var empty = new MemoryStore();
        var seeded = PriceTables.Resolve(null, empty);
        Assert.Same(seeded, empty.Saved);

        var custom = new PriceTable("custom", [new PriceEntry("p", "m", new DateOnly(2026, 1, 1), 1m, 2m)]);
        Assert.Same(custom, PriceTables.Resolve(null, new MemoryStore(custom)));
    }

    [Fact]
    public void A_configured_file_overrides_the_store()
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, """{"version":"file","entries":[{"provider":"p","model":"m","effective_from":"2026-01-01","input_per_mtok":1,"output_per_mtok":2}]}""");
            var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Bazaar:Gateway:PriceTable:Path"] = path }).Build();

            var table = PriceTables.Resolve(config, new MemoryStore(PriceTables.LoadDefault()));

            Assert.Equal("file", table.Version);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void The_shipped_default_has_no_sources_so_every_row_is_an_estimate()
    {
        var table = PriceTables.LoadDefault();

        Assert.NotEmpty(table.Entries);
        Assert.All(table.Entries, e =>
        {
            Assert.Null(e.SourceUrl);
            Assert.Null(e.ConfirmedOn);
            Assert.Equal(new PriceBasisResult(PriceBasis.Estimate, "no source URL"), e.BasisOn(new DateOnly(2026, 12, 9), 30));
        });
    }

    [Fact]
    public void The_stale_days_setting_is_registered_with_the_documented_default_and_floor()
    {
        var key = CatalogueSettings.PriceStaleDays;

        Assert.Equal("usage.price_stale_days", key.Name);
        Assert.Equal(30, key.Default);
        Assert.NotNull(CatalogueSettings.Check(0));
        Assert.Null(CatalogueSettings.Check(1));
    }

    [Fact]
    public void An_invalid_stale_days_config_fails_the_start()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { [PriceStaleDays.ConfigKey] = "0" }).Build();

        Assert.Throws<InvalidDataException>(() => new CatalogueComponent().AddServices(new Microsoft.Extensions.DependencyInjection.ServiceCollection(), config));
    }
}
