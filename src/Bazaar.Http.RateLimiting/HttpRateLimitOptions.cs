using Microsoft.Extensions.Options;

namespace Bazaar.Http.RateLimiting;

/// <summary>
/// Settings of the HTTP rate bucket (doc 02 WP10). The bucket is separate from the wire's (<c>WireOptions.RequestsPerSecond</c>),
/// so socket traffic never spends it and the reverse. The keys stay under <c>Bazaar:Http</c>, as before.
/// </summary>
public sealed class HttpRateLimitOptions
{
    /// <summary>Configuration section name.</summary>
    public const string SectionName = "Bazaar:Http";

    /// <summary>Requests per second one principal may sustain on the HTTP surface.</summary>
    public int RequestsPerSecond { get; set; } = 20;

    /// <summary>Requests one principal may burst above the sustained rate.</summary>
    public int RequestBurst { get; set; } = 40;
}

/// <summary>Rejects HTTP rate settings that are not positive.</summary>
public sealed class HttpRateLimitOptionsValidator : IValidateOptions<HttpRateLimitOptions>
{
    /// <inheritdoc />
    public ValidateOptionsResult Validate(string? name, HttpRateLimitOptions o) =>
        o.RequestsPerSecond < 1 || o.RequestBurst < 1
            ? ValidateOptionsResult.Fail("Rate settings must be positive.")
            : ValidateOptionsResult.Success;
}
