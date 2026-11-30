namespace Bazaar.Server.Secrets;

/// <summary>
/// Turns the reference an operator configured for a provider key into the reference the provider reads (doc 14, "Provider keys
/// [PROPOSED]"). Provider keys live in the secret store under <c>secret://bazaar/providers/&lt;id&gt;/key</c>. A legacy
/// <c>env:</c> or <c>file:</c> reference is a one-time migration source: its value is imported into the store the first time it is
/// needed, and the provider reads the store from then on. The result never carries a value.
/// </summary>
public interface IProviderKeyReferences
{
    /// <summary>
    /// The store reference to resolve for <paramref name="providerId"/>. A <c>secret://bazaar/</c> reference is returned unchanged.
    /// An empty reference means the canonical one (<see cref="ProviderKeyReference.For"/>).
    /// </summary>
    /// <exception cref="SecretResolutionException">The reference is a legacy one and no secret store is configured, or the import failed.</exception>
    ValueTask<string> EffectiveAsync(string providerId, string configuredReference, CancellationToken cancellationToken);
}

/// <summary>Names of provider key secrets in the store.</summary>
public static class ProviderKeyReference
{
    /// <summary>The reference prefix every provider key reference starts with.</summary>
    public const string Prefix = "secret://bazaar/providers/";

    /// <summary>The canonical reference for a provider's key, for example <c>secret://bazaar/providers/anthropic/key</c>.</summary>
    public static string For(string providerId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(providerId);
        return Prefix + providerId + "/key";
    }

    /// <summary>True for a store reference in the provider key area.</summary>
    public static bool IsStoreReference(string text) =>
        text.StartsWith(Prefix, StringComparison.Ordinal) && text.Length > Prefix.Length;

    /// <summary>True for a legacy bootstrap reference (<c>env:</c> or <c>file:</c>) that only the one-time import may read.</summary>
    public static bool IsLegacyReference(string text) =>
        (text.StartsWith("env:", StringComparison.Ordinal) && text.Length > "env:".Length)
        || (text.StartsWith("file:", StringComparison.Ordinal) && text.Length > "file:".Length);
}
