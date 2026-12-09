namespace Bazaar.Server.Gateway.Usage;

/// <summary>
/// One provider model's list price from a date on, in USD per million tokens. Unset cache rates take the
/// documented defaults: cache writes at 1.25x input (5 minute) and 2x input (1 hour), and cache reads at the
/// input rate, which never undercounts.
/// </summary>
public sealed record PriceEntry
{
    /// <summary>The shape before the source and confirmation date existed (API 1.0), kept so the removal rule of doc 49 section 8 holds.</summary>
    public PriceEntry(
        string providerId,
        string modelId,
        DateOnly effectiveFrom,
        decimal inputPerMillion,
        decimal outputPerMillion,
        decimal? cacheReadPerMillion,
        decimal? cacheWrite5mPerMillion,
        decimal? cacheWrite1hPerMillion)
        : this(providerId, modelId, effectiveFrom, inputPerMillion, outputPerMillion, cacheReadPerMillion, cacheWrite5mPerMillion, cacheWrite1hPerMillion, null, null)
    {
    }

    /// <summary>Validates the prices: every rate must be zero or more.</summary>
    public PriceEntry(
        string providerId,
        string modelId,
        DateOnly effectiveFrom,
        decimal inputPerMillion,
        decimal outputPerMillion,
        decimal? cacheReadPerMillion = null,
        decimal? cacheWrite5mPerMillion = null,
        decimal? cacheWrite1hPerMillion = null,
        string? sourceUrl = null,
        DateOnly? confirmedOn = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(providerId);
        ArgumentException.ThrowIfNullOrWhiteSpace(modelId);
        RequireNonNegative(inputPerMillion, nameof(inputPerMillion));
        RequireNonNegative(outputPerMillion, nameof(outputPerMillion));
        if (cacheReadPerMillion is { } read)
        {
            RequireNonNegative(read, nameof(cacheReadPerMillion));
        }

        if (cacheWrite5mPerMillion is { } write5m)
        {
            RequireNonNegative(write5m, nameof(cacheWrite5mPerMillion));
        }

        if (cacheWrite1hPerMillion is { } write1h)
        {
            RequireNonNegative(write1h, nameof(cacheWrite1hPerMillion));
        }

        if (sourceUrl is not null
            && (!Uri.TryCreate(sourceUrl, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new ArgumentException("A price source must be an absolute https URL.", nameof(sourceUrl));
        }

        ProviderId = providerId;
        ModelId = modelId;
        EffectiveFrom = effectiveFrom;
        InputPerMillion = inputPerMillion;
        OutputPerMillion = outputPerMillion;
        CacheReadPerMillion = cacheReadPerMillion;
        CacheWrite5mPerMillion = cacheWrite5mPerMillion;
        CacheWrite1hPerMillion = cacheWrite1hPerMillion;
        SourceUrl = sourceUrl;
        ConfirmedOn = confirmedOn;
    }

    /// <summary>The provider the price applies to.</summary>
    public string ProviderId { get; }

    /// <summary>The model the price applies to.</summary>
    public string ModelId { get; }

    /// <summary>The first UTC date the price applies to.</summary>
    public DateOnly EffectiveFrom { get; }

    /// <summary>Uncached input rate.</summary>
    public decimal InputPerMillion { get; }

    /// <summary>Output rate. Thinking is billed through this rate as well.</summary>
    public decimal OutputPerMillion { get; }

    /// <summary>Cache read rate as set, or null to use the input rate.</summary>
    public decimal? CacheReadPerMillion { get; }

    /// <summary>5 minute cache write rate as set, or null to use 1.25x input.</summary>
    public decimal? CacheWrite5mPerMillion { get; }

    /// <summary>1 hour cache write rate as set, or null to use 2x input.</summary>
    public decimal? CacheWrite1hPerMillion { get; }

    /// <summary>Where the price was read from: an absolute https URL, or null when no source is recorded (doc 23, price provenance).</summary>
    public string? SourceUrl { get; }

    /// <summary>The UTC date the price was last checked against <see cref="SourceUrl"/>, or null when it was never confirmed.</summary>
    public DateOnly? ConfirmedOn { get; }

    /// <summary>
    /// Whether this price counts as verified on <paramref name="today"/> (doc 23, price provenance): a source URL and a confirmed-on date
    /// that is not in the future and no more than <paramref name="staleDays"/> days old. Otherwise an estimate, with the reason.
    /// </summary>
    public PriceBasisResult BasisOn(DateOnly today, int staleDays)
    {
        if (SourceUrl is null)
        {
            return new PriceBasisResult(PriceBasis.Estimate, "no source URL");
        }

        if (ConfirmedOn is not { } confirmed)
        {
            return new PriceBasisResult(PriceBasis.Estimate, "no confirmed-on date");
        }

        if (confirmed > today)
        {
            return new PriceBasisResult(PriceBasis.Estimate, "confirmed-on date is in the future");
        }

        return today.DayNumber - confirmed.DayNumber > staleDays
            ? new PriceBasisResult(PriceBasis.Estimate, $"confirmed on {confirmed:yyyy-MM-dd}, stale after {staleDays} days")
            : new PriceBasisResult(PriceBasis.Verified, null);
    }

    /// <summary>The cache read rate in force: the set value, or the input rate when unset.</summary>
    public decimal CacheReadRate => CacheReadPerMillion ?? InputPerMillion;

    /// <summary>The 5 minute cache write rate in force: the set value, or 1.25x input when unset.</summary>
    public decimal CacheWrite5mRate => CacheWrite5mPerMillion ?? InputPerMillion * 1.25m;

    /// <summary>The 1 hour cache write rate in force: the set value, or 2x input when unset.</summary>
    public decimal CacheWrite1hRate => CacheWrite1hPerMillion ?? InputPerMillion * 2m;

    private static void RequireNonNegative(decimal value, string name)
    {
        if (value < 0)
        {
            throw new ArgumentOutOfRangeException(name, value, "A price cannot be negative.");
        }
    }
}
