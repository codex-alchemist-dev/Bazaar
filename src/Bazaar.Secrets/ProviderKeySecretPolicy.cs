namespace Bazaar.Secrets;

/// <summary>
/// The default grant for provider keys (doc 14, "Provider keys" [PROPOSED]). Over the operator's policy it allows exactly two things, both
/// limited to the installation scope and to secret names that start with <c>providers.</c>: the reference resolver reads a key
/// (<see cref="SecretStoreResolver"/>), and the one-time import writes a key (<see cref="ProviderKeyMigrator"/>). Every other request
/// goes to the inner policy unchanged, so the grant cannot reach any other secret.
/// </summary>
public sealed class ProviderKeySecretPolicy(ISecretPolicy inner) : ISecretPolicy
{
    private const string _namePrefix = "providers.";

    /// <inheritdoc />
    public Task<bool> AllowsAsync(string component, SecretScope scope, SecretName? name, SecretPurpose purpose, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(purpose);
        return IsProviderKeyAccess(component, scope, name, purpose)
            ? Task.FromResult(true)
            : inner.AllowsAsync(component, scope, name, purpose, ct);
    }

    private static bool IsProviderKeyAccess(string component, SecretScope scope, SecretName? name, SecretPurpose purpose)
    {
        if (scope.Key != SecretScope.Installation.Key
            || name is null
            || !name.Value.StartsWith(_namePrefix, StringComparison.Ordinal))
        {
            return false;
        }

        return (component == SecretStoreResolver.ComponentName && purpose == SecretStoreResolver.ResolvePurpose)
            || (component == ProviderKeyMigrator.ImportComponent && purpose == SecretPurposes.Manage);
    }
}
