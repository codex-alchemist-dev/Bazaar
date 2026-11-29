using Microsoft.Extensions.Options;

namespace Bazaar.Vault.Http;

/// <summary>
/// The Vault's HTTP settings. They live in the same <c>Bazaar:Http</c> section as the HTTP surface, so operator config keeps
/// its meaning now that the vault routes are a module.
/// </summary>
public sealed class VaultHttpOptions
{
    /// <summary>Configuration section name, shared with the authenticated HTTP surface.</summary>
    public const string SectionName = "Bazaar:Http";

    /// <summary>Most Vault search cards one request returns.</summary>
    public int SearchMaxResults { get; set; } = 50;
}

/// <summary>Rejects Vault HTTP settings that make no sense.</summary>
public sealed class VaultHttpOptionsValidator : IValidateOptions<VaultHttpOptions>
{
    /// <inheritdoc />
    public ValidateOptionsResult Validate(string? name, VaultHttpOptions o) =>
        o.SearchMaxResults < 1
            ? ValidateOptionsResult.Fail("SearchMaxResults must be positive.")
            : ValidateOptionsResult.Success;
}
