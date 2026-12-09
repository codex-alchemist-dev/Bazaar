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
    private readonly Func<int> _staleDays;

    public PriceTableCostCalculator(PriceTable? prices, TimeProvider? clock = null, int staleDays = PriceStaleDays.Default)
        : this(() => prices, clock, () => staleDays)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(staleDays, 1);
    }

    /// <summary>Builds one that takes the table at use, not at construction: reading it may open the database, which must wait for the data-volume guard.</summary>
    private PriceTableCostCalculator(Func<PriceTable?> prices, TimeProvider? clock, Func<int> staleDays)
    {
        ArgumentNullException.ThrowIfNull(prices);
        ArgumentNullException.ThrowIfNull(staleDays);
        _prices = prices;
        _clock = clock ?? TimeProvider.System;
        _staleDays = staleDays;
    }

    public static PriceTableCostCalculator FromSource(Func<PriceTable?> prices, TimeProvider? clock = null, int staleDays = PriceStaleDays.Default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(staleDays, 1);
        return new(prices, clock, () => staleDays);
    }

    /// <summary>Builds one that reads the stale-days value for each basis, so a run-time change of the setting reaches it (doc 23).</summary>
    public static PriceTableCostCalculator FromSource(Func<PriceTable?> prices, TimeProvider? clock, IPriceStaleDaysSource staleDays)
    {
        ArgumentNullException.ThrowIfNull(staleDays);
        return new(prices, clock, () => staleDays.Current);
    }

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
        return Entry(record)?.BasisOn(DateOnly.FromDateTime(_clock.GetUtcNow().UtcDateTime), Math.Max(1, _staleDays()));
    }

    private PriceEntry? Entry(GatewayUsageRecord record) => _prices()?.Lookup(record.ProviderId, record.ModelId, record.Timestamp);
}
