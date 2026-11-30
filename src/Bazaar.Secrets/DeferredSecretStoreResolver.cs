using Bazaar.Server.Secrets;

namespace Bazaar.Secrets;

/// <summary>
/// <c>secret://bazaar/</c> references in the resolver chain (doc 14). The store is looked up on first use, so a host with the store
/// off (<c>Bazaar:Secrets:Kek</c> at <c>none</c>) still builds the chain and fails closed, naming the cause, when a reference is read.
/// </summary>
public sealed class DeferredSecretStoreResolver(Func<ISecretStore?> storeAccessor) : ISecretResolver
{
    private readonly Func<ISecretStore?> _storeAccessor = storeAccessor ?? throw new ArgumentNullException(nameof(storeAccessor));

    /// <inheritdoc />
    public bool CanResolve(string reference)
    {
        ArgumentNullException.ThrowIfNull(reference);
        return reference.StartsWith(SecretStoreResolver.Prefix, StringComparison.Ordinal);
    }

    /// <inheritdoc />
    public ValueTask<string> ResolveAsync(string reference, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reference);
        var store = _storeAccessor()
            ?? throw new SecretResolutionException(reference, "no secret store is configured; set Bazaar:Secrets:Kek to turn it on");
        return new SecretStoreResolver(store).ResolveAsync(reference, cancellationToken);
    }
}
