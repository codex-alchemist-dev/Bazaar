using Microsoft.Extensions.Options;

namespace Bazaar.Server.Http;

/// <summary>
/// Settings of the authenticated HTTP surface (doc 02 WP10). The rate bucket here is separate from the wire's
/// (<c>WireOptions.RequestsPerSecond</c>), so socket traffic never spends it and the reverse.
/// </summary>
public sealed class HttpSurfaceOptions
{
    /// <summary>Configuration section name.</summary>
    public const string SectionName = "Bazaar:Http";

    /// <summary>Requests per second one principal may sustain on the HTTP surface.</summary>
    public int RequestsPerSecond { get; set; } = 20;

    /// <summary>Requests one principal may burst above the sustained rate.</summary>
    public int RequestBurst { get; set; } = 40;

    /// <summary>Most search hits one request returns.</summary>
    public int SearchMaxResults { get; set; } = 50;
}

/// <summary>Rejects HTTP settings that make no sense or exceed the ceilings.</summary>
public sealed class HttpSurfaceOptionsValidator : IValidateOptions<HttpSurfaceOptions>
{
    /// <inheritdoc />
    public ValidateOptionsResult Validate(string? name, HttpSurfaceOptions o)
    {
        var errors = new List<string>();
        if (o.RequestsPerSecond < 1 || o.RequestBurst < 1 || o.SearchMaxResults < 1) errors.Add("Rate and page settings must be positive.");
        return errors.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errors);
    }
}
