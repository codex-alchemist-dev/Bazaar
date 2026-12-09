using Microsoft.Extensions.Configuration;

namespace Bazaar.Release.Sbom.Osv;

/// <summary>Operator settings under <c>Bazaar:Release:Sbom:Osv</c> (doc 49 section 3.2, PROPOSED). Every value has a safe shipped default.</summary>
public sealed class OsvOptions
{
    /// <summary>The configuration section.</summary>
    public const string SectionName = "Bazaar:Release:Sbom:Osv";

    /// <summary>The OSV API base URL. HTTPS, or a loopback address for a local mirror.</summary>
    public Uri BaseUrl { get; init; } = new("https://api.osv.dev");

    /// <summary>How long one answer is reused. A stale entry is never served when the feed is down.</summary>
    public TimeSpan CacheTtl { get; init; } = TimeSpan.FromHours(6);

    /// <summary>The time limit of one request.</summary>
    public TimeSpan RequestTimeout { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>The time limit of a whole scan.</summary>
    public TimeSpan TotalBudget { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>Packages per batch query (OSV allows 1000).</summary>
    public int BatchSize { get; init; } = 500;

    /// <summary>Detail requests in flight at once.</summary>
    public int DetailConcurrency { get; init; } = 8;

    /// <summary>The most advisory detail lookups one scan makes; more holds the scan.</summary>
    public int MaxDetailLookups { get; init; } = 500;

    /// <summary>The largest response body accepted, in bytes.</summary>
    public int MaxResponseBytes { get; init; } = 8 * 1024 * 1024;

    /// <summary>Reads the section and validates it.</summary>
    public static OsvOptions Read(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var s = configuration.GetSection(SectionName);
        var d = new OsvOptions();
        var o = new OsvOptions
        {
            BaseUrl = Uri.TryCreate(s["BaseUrl"], UriKind.Absolute, out var u) ? u : d.BaseUrl,
            CacheTtl = Span(s["CacheTtlMinutes"], TimeSpan.FromMinutes, d.CacheTtl),
            RequestTimeout = Span(s["RequestTimeoutSeconds"], TimeSpan.FromSeconds, d.RequestTimeout),
            TotalBudget = Span(s["TotalBudgetSeconds"], TimeSpan.FromSeconds, d.TotalBudget),
            BatchSize = int.TryParse(s["BatchSize"], out var b) ? b : d.BatchSize,
            DetailConcurrency = int.TryParse(s["DetailConcurrency"], out var c) ? c : d.DetailConcurrency,
            MaxDetailLookups = int.TryParse(s["MaxDetailLookups"], out var m) ? m : d.MaxDetailLookups,
        };
        o.Validate();
        return o;
    }

    /// <summary>Throws <see cref="ArgumentException"/> for a value that is unsafe or out of range.</summary>
    public void Validate()
    {
        if (BaseUrl.Scheme != Uri.UriSchemeHttps && !(BaseUrl.Scheme == Uri.UriSchemeHttp && BaseUrl.IsLoopback))
        {
            throw new ArgumentException("The OSV base URL must be HTTPS, or HTTP on a loopback address.", nameof(BaseUrl));
        }

        if (!string.IsNullOrEmpty(BaseUrl.UserInfo))
        {
            throw new ArgumentException("The OSV base URL must not carry credentials.", nameof(BaseUrl));
        }

        if (CacheTtl < TimeSpan.Zero || RequestTimeout <= TimeSpan.Zero || TotalBudget < RequestTimeout
            || BatchSize is < 1 or > 1000 || DetailConcurrency is < 1 or > 32 || MaxDetailLookups < 1 || MaxResponseBytes < 1024)
        {
            throw new ArgumentException("An OSV setting is out of range.");
        }
    }

    private static TimeSpan Span(string? text, Func<double, TimeSpan> make, TimeSpan fallback) =>
        double.TryParse(text, System.Globalization.CultureInfo.InvariantCulture, out var v) ? make(v) : fallback;
}
