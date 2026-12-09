namespace Bazaar.Server.Identity.GitHubApp;

/// <summary>
/// The operator settings that say where GitHub lives (doc 21 settings table, doc 43 section 7). One owner, so every GitHub client reads the
/// same address and GitHub Enterprise Server needs one change. Both are startup configuration; a malformed value fails startup, so a typo
/// never sends a token or a report to an unintended host. The only <c>github.com</c> literals in the code base are the defaults below.
/// </summary>
public static class GitHubEndpointSettings
{
    /// <summary>Configuration key of the REST API root (for example GitHub Enterprise Server's <c>https://host/api/v3/</c>).</summary>
    public const string ApiBaseAddressKey = "Bazaar:GitHub:ApiBaseAddress";

    /// <summary>Configuration key of the web address used to build pull request and issue links.</summary>
    public const string WebBaseAddressKey = "Bazaar:GitHub:WebBaseAddress";

    /// <summary>The API root used when <see cref="ApiBaseAddressKey"/> is not set: github.com.</summary>
    public static readonly Uri DefaultApiBaseAddress = new("https://api.github.com/");

    /// <summary>The web address used when <see cref="WebBaseAddressKey"/> is not set: github.com.</summary>
    public static readonly Uri DefaultWebBaseAddress = new("https://github.com/");

    /// <summary>Parses the API root setting. Unset or blank gives <see cref="DefaultApiBaseAddress"/>; anything else must be an absolute http or https address.</summary>
    /// <param name="value">The configured value, or null.</param>
    /// <returns>The API root, with a trailing slash.</returns>
    /// <exception cref="InvalidOperationException">The value is not an absolute http or https address.</exception>
    public static Uri ParseApiBaseAddress(string? value) => Parse(value, ApiBaseAddressKey, DefaultApiBaseAddress);

    /// <summary>Parses the web address setting. Unset or blank gives <see cref="DefaultWebBaseAddress"/>; anything else must be an absolute http or https address.</summary>
    /// <param name="value">The configured value, or null.</param>
    /// <returns>The web address, with a trailing slash.</returns>
    /// <exception cref="InvalidOperationException">The value is not an absolute http or https address.</exception>
    public static Uri ParseWebBaseAddress(string? value) => Parse(value, WebBaseAddressKey, DefaultWebBaseAddress);

    private static Uri Parse(string? value, string key, Uri fallback)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return fallback;
        }

        if (!Uri.TryCreate(value.Trim(), UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http"))
        {
            throw new InvalidOperationException($"{key} must be an absolute http or https address.");
        }

        return uri.AbsoluteUri.EndsWith('/') ? uri : new Uri(uri.AbsoluteUri + "/");
    }
}
