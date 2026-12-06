using Bazaar.Server.Gateway.Usage;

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
