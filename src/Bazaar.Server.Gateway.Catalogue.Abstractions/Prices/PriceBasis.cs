namespace Bazaar.Server.Gateway.Usage;

/// <summary>Whether a cost rests on a sourced, recently confirmed price (doc 23, price provenance) or is an estimate.</summary>
public enum PriceBasis
{
    /// <summary>Every price used has a source URL and a confirmed-on date within the stale window.</summary>
    Verified,

    /// <summary>At least one price lacks a source, a confirmed date, or is stale. Never shown as verified.</summary>
    Estimate,
}

/// <summary>A <see cref="PriceBasis"/> with the reason when it is an estimate (null when verified).</summary>
public sealed record PriceBasisResult(PriceBasis Basis, string? Reason)
{
    /// <summary>The wire label: <c>verified</c> or <c>estimate</c>.</summary>
    public string Label => Basis == PriceBasis.Verified ? "verified" : "estimate";

    /// <summary>Combines the basis of several priced rows: verified only when all are; otherwise an estimate with the first reason. None at all is an estimate.</summary>
    public static PriceBasisResult Combine(IEnumerable<PriceBasisResult> results)
    {
        ArgumentNullException.ThrowIfNull(results);
        var any = false;
        foreach (var r in results)
        {
            any = true;
            if (r.Basis != PriceBasis.Verified)
            {
                return r;
            }
        }

        return any ? new PriceBasisResult(PriceBasis.Verified, null) : new PriceBasisResult(PriceBasis.Estimate, "no price rows");
    }
}

/// <summary>The stale-days setting <c>usage.price_stale_days</c> (config key <see cref="ConfigKey"/>): default 30, at least 1.</summary>
public static class PriceStaleDays
{
    /// <summary>The configuration key.</summary>
    public const string ConfigKey = "Bazaar:Gateway:PriceTable:StaleDays";

    /// <summary>The shipped default.</summary>
    public const int Default = 30;

    /// <summary>Parses the raw configuration value; null or blank gives the default and anything not an integer of 1 or more throws.</summary>
    public static int Parse(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return Default;
        }

        if (!int.TryParse(raw, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var days) || days < 1)
        {
            throw new InvalidDataException($"{ConfigKey} must be a whole number of days, 1 or more (got '{raw}').");
        }

        return days;
    }
}

/// <summary>
/// The stale-days value in force right now (<c>usage.price_stale_days</c>, doc 23). A calculator reads <see cref="Current"/> for each
/// basis, so a change made at run time reaches it without a restart. The value is always 1 or more.
/// </summary>
public interface IPriceStaleDaysSource
{
    /// <summary>Days a price's confirmed-on date stays fresh.</summary>
    int Current { get; }
}

/// <summary>A fixed <see cref="IPriceStaleDaysSource"/>, for a host with no settings store.</summary>
public sealed class FixedPriceStaleDays : IPriceStaleDaysSource
{
    /// <summary>Builds it. Throws when <paramref name="days"/> is below 1.</summary>
    public FixedPriceStaleDays(int days)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(days, 1);
        Current = days;
    }

    /// <inheritdoc />
    public int Current { get; }
}
