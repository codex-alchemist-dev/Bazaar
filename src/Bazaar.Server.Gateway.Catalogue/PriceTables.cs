using Bazaar.Server.Gateway.Usage;
using Microsoft.Extensions.Configuration;

namespace Bazaar.Server.Gateway.Catalogue;

/// <summary>
/// Persists the dated price table (doc 23, table <c>price_table</c>; Usage accounting). The Postgres provider implements it.
/// Without a store the catalogue module still prices from the shipped default table, so cost never depends on a database.
/// </summary>
public interface IPriceTableStore
{
    /// <summary>The stored table, or null when none has been saved yet.</summary>
    ValueTask<PriceTable?> LoadAsync(CancellationToken ct);

    /// <summary>Replaces the stored table. Repricing adds dated entries; old entries are kept by the caller passing them again.</summary>
    ValueTask SaveAsync(PriceTable table, CancellationToken ct);
}

/// <summary>The price table the gateway and the Observatory price usage with (doc 23, "Cost is computed at read time from a dated price_table").</summary>
public static class PriceTables
{
    /// <summary>Logical name of the embedded default table.</summary>
    public const string DefaultResourceName = "Bazaar.Server.Gateway.Catalogue.DefaultCatalogue.default-price-table.json";

    /// <summary>The table shipped inside this assembly: the verified Claude lane list prices (docs/research, pricing_cost_model).</summary>
    public static PriceTable LoadDefault()
    {
        using var stream = typeof(PriceTables).Assembly.GetManifestResourceStream(DefaultResourceName)
            ?? throw new InvalidDataException($"Embedded resource '{DefaultResourceName}' is missing.");
        using var reader = new StreamReader(stream);
        return PriceTableLoader.Parse(reader.ReadToEnd());
    }

    /// <summary>
    /// Resolves the table in force. Order: the file named by <c>Bazaar:Gateway:PriceTable:Path</c> (an operator override; a set but
    /// unreadable file fails the start), then the store, and when the store is empty it is seeded with the default; with no store, the default.
    /// </summary>
    public static PriceTable Resolve(IConfiguration? configuration, IPriceTableStore? store)
    {
        var path = configuration?["Bazaar:Gateway:PriceTable:Path"];
        if (!string.IsNullOrWhiteSpace(path))
        {
            return PriceTableLoader.Parse(File.ReadAllText(path));
        }

        if (store is null)
        {
            return LoadDefault();
        }

        var stored = store.LoadAsync(CancellationToken.None).AsTask().GetAwaiter().GetResult();
        if (stored is not null)
        {
            return stored;
        }

        var seeded = LoadDefault();
        store.SaveAsync(seeded, CancellationToken.None).AsTask().GetAwaiter().GetResult();
        return seeded;
    }
}
