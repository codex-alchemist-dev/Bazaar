using Bazaar.Contracts.Gateway;
using Bazaar.Server.Gateway.Usage;

namespace Bazaar.Server.Observatory;

/// <summary>
/// Prices Observatory usage rows from the gateway's dated price table (doc 23, Usage accounting). With no <see cref="PriceTable"/>
/// every row is unpriced, and the Observatory then shows cost as unknown, never zero.
/// </summary>
public sealed class PriceTableCostCalculator : IUsageCostCalculator, IUsageCostBasis
{
    private readonly Func<PriceTable?> _prices;
    private readonly TimeProvider _clock;
    private readonly int _staleDays;

    public PriceTableCostCalculator(PriceTable? prices, TimeProvider? clock = null, int staleDays = PriceStaleDays.Default)
        : this(() => prices, clock, staleDays)
    {
    }

    /// <summary>Builds one that takes the table at use, not at construction: reading it may open the database, which must wait for the data-volume guard.</summary>
    private PriceTableCostCalculator(Func<PriceTable?> prices, TimeProvider? clock, int staleDays)
    {
        ArgumentNullException.ThrowIfNull(prices);
        ArgumentOutOfRangeException.ThrowIfLessThan(staleDays, 1);
        _prices = prices;
        _clock = clock ?? TimeProvider.System;
        _staleDays = staleDays;
    }

    public static PriceTableCostCalculator FromSource(Func<PriceTable?> prices, TimeProvider? clock = null, int staleDays = PriceStaleDays.Default) =>
        new(prices, clock, staleDays);

    /// <inheritdoc />
    public decimal? Price(GatewayUsageRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        return UsageCostCalculator.Compute(record.Tokens, Entry(record));
    }

    /// <inheritdoc />
    public PriceBasisResult? Basis(GatewayUsageRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        return Entry(record)?.BasisOn(DateOnly.FromDateTime(_clock.GetUtcNow().UtcDateTime), _staleDays);
    }

    private PriceEntry? Entry(GatewayUsageRecord record) => _prices()?.Lookup(record.ProviderId, record.ModelId, record.Timestamp);
}
