namespace Bazaar.Install.Trust;

/// <summary>
/// The publisher trust store a host has before a provider is composed: it trusts no key, holds no state and cannot be added to, so
/// every signature check fails closed (doc 48 section 1). The durable store is <c>PostgresTrustedKeyStore</c> in
/// <c>Bazaar.Install.Postgres</c>, which replaces this one.
/// </summary>
public sealed class EmptyTrustedKeyStore : ITrustedKeyStore
{
    /// <inheritdoc />
    public TrustedModuleKey? Find(string keyId)
    {
        ArgumentNullException.ThrowIfNull(keyId);
        return null;
    }
}
