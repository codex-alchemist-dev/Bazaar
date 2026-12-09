using Bazaar.Contracts.Gateway;
using Bazaar.Server.Gateway.Usage;

namespace Bazaar.Server.Observatory;

/// <summary>
/// Reports whether a priced row's cost is verified or an estimate (doc 23, price provenance), from the price entry it was priced with.
/// A sibling of <see cref="IUsageCostCalculator"/>: a calculator that does not implement it leaves every cost an estimate.
/// </summary>
public interface IUsageCostBasis
{
    /// <summary>The basis of the price used for the row, or null when the row has no price.</summary>
    PriceBasisResult? Basis(GatewayUsageRecord record);
}

/// <summary>Collects the basis of the priced rows of one group and combines them (doc 23, price provenance).</summary>
public sealed class CostBasisCollector(IUsageCostCalculator calculator)
{
    private readonly IUsageCostBasis? _basis = calculator as IUsageCostBasis;
    private PriceBasisResult? _firstEstimate;
    private bool _anyPriced;

    /// <summary>Notes a row that was priced. Without a basis source the row counts as an estimate.</summary>
    public void Priced(GatewayUsageRecord record)
    {
        _anyPriced = true;
        if (_firstEstimate is null)
        {
            var result = _basis?.Basis(record) ?? new PriceBasisResult(PriceBasis.Estimate, "no price provenance is available");
            if (result.Basis != PriceBasis.Verified)
            {
                _firstEstimate = result;
            }
        }
    }

    /// <summary>Verified only when every priced row is; no priced rows is an estimate.</summary>
    public PriceBasisResult Result() =>
        !_anyPriced ? new PriceBasisResult(PriceBasis.Estimate, "no price rows")
        : _firstEstimate ?? new PriceBasisResult(PriceBasis.Verified, null);
}
