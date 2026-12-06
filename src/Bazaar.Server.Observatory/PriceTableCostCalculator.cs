using Bazaar.Contracts.Gateway;
using Bazaar.Server.Gateway.Usage;

namespace Bazaar.Server.Observatory;

/// <summary>
/// Prices Observatory usage rows from the gateway's dated price table (doc 23, Usage accounting). With no <see cref="PriceTable"/>
/// every row is unpriced, and the Observatory then shows cost as unknown, never zero.
/// </summary>
public sealed class PriceTableCostCalculator : IUsageCostCalculator
{
    private readonly Func<PriceTable?> _prices;

    public PriceTableCostCalculator(PriceTable? prices) => _prices = () => prices;

    /// <summary>Builds one that takes the table at use, not at construction: reading it may open the database, which must wait for the data-volume guard.</summary>
    private PriceTableCostCalculator(Func<PriceTable?> prices, bool _) => _prices = prices ?? throw new ArgumentNullException(nameof(prices));

    public static PriceTableCostCalculator FromSource(Func<PriceTable?> prices) => new(prices, true);

    /// <inheritdoc />
    public decimal? Price(GatewayUsageRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        var entry = _prices()?.Lookup(record.ProviderId, record.ModelId, record.Timestamp);
        return UsageCostCalculator.Compute(record.Tokens, entry);
    }
}
