using Bazaar.Contracts.Gateway;
using Bazaar.Server.Gateway.Usage;

namespace Bazaar.Server.Observatory;

/// <summary>
/// Prices Observatory usage rows from the gateway's dated price table (doc 23, Usage accounting). With no <see cref="PriceTable"/>
/// every row is unpriced, and the Observatory then shows cost as unknown, never zero.
/// </summary>
public sealed class PriceTableCostCalculator(PriceTable? prices) : IUsageCostCalculator
{
    /// <inheritdoc />
    public decimal? Price(GatewayUsageRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        var entry = prices?.Lookup(record.ProviderId, record.ModelId, record.Timestamp);
        return UsageCostCalculator.Compute(record.Tokens, entry);
    }
}
