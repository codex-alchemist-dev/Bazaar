using Microsoft.Extensions.Options;

namespace Bazaar.Search.Http;

/// <summary>
/// Settings of the search route (<c>GET /search</c>, doc 02 WP10). The route reads the same <c>Bazaar:Http</c> section as the
/// HTTP surface, so the operator's <c>SearchMaxResults</c> key and default stay as they were.
/// </summary>
public sealed class SearchHttpOptions
{
    /// <summary>Configuration section name, shared with the HTTP surface.</summary>
    public const string SectionName = "Bazaar:Http";

    /// <summary>Most search hits one request returns.</summary>
    public int SearchMaxResults { get; set; } = 50;
}

/// <summary>Rejects search settings that make no sense.</summary>
public sealed class SearchHttpOptionsValidator : IValidateOptions<SearchHttpOptions>
{
    /// <inheritdoc />
    public ValidateOptionsResult Validate(string? name, SearchHttpOptions o) =>
        o.SearchMaxResults < 1
            ? ValidateOptionsResult.Fail("SearchMaxResults must be at least 1.")
            : ValidateOptionsResult.Success;
}
