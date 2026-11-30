using System.Text;
using Bazaar.Server.Secrets;

namespace Bazaar.Secrets;

/// <summary>
/// Implements <see cref="IProviderKeyReferences"/> (doc 14). A legacy <c>env:</c> or <c>file:</c> key reference is read once through the
/// bootstrap resolver and written to the store as <c>providers.&lt;id&gt;.key</c> when the store holds no key for that provider yet.
/// After that the store is the only source: the legacy value is never read again, and a changed env value does not overwrite the
/// stored key. Without a store the legacy reference fails closed, because a provider key outside the store is not allowed.
/// </summary>
public sealed class ProviderKeyMigrator(Func<ISecretStore?> storeAccessor, ISecretResolver bootstrap) : IProviderKeyReferences, IDisposable
{
    /// <summary>The host component that imports a legacy key. Policy must hold a manage grant for it (the default policy wrapper does).</summary>
    public const string ImportComponent = "provider-key-import";

    private static readonly HostCaller _caller = new(ImportComponent);

    private readonly Func<ISecretStore?> _storeAccessor = storeAccessor ?? throw new ArgumentNullException(nameof(storeAccessor));
    private readonly ISecretResolver _bootstrap = bootstrap ?? throw new ArgumentNullException(nameof(bootstrap));
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <inheritdoc />
    public void Dispose() => _gate.Dispose();

    /// <inheritdoc />
    public async ValueTask<string> EffectiveAsync(string providerId, string configuredReference, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(providerId);
        ArgumentNullException.ThrowIfNull(configuredReference);

        var canonical = ProviderKeyReference.For(providerId);
        var configured = configuredReference.Trim();
        if (configured.Length == 0)
        {
            return canonical;
        }

        if (configured.StartsWith(SecretStoreResolver.Prefix, StringComparison.Ordinal))
        {
            return configured;
        }

        if (!ProviderKeyReference.IsLegacyReference(configured))
        {
            throw new SecretResolutionException(configured, "a provider key reference must be secret://bazaar/... (or a legacy env: or file: reference to import once)");
        }

        var store = _storeAccessor()
            ?? throw new SecretResolutionException(
                configured,
                "provider keys live in the secret store and none is configured; set Bazaar:Secrets:Kek, then the legacy value is imported once");
        await ImportOnceAsync(store, providerId, configured, cancellationToken).ConfigureAwait(false);
        return canonical;
    }

    private async Task ImportOnceAsync(ISecretStore store, string providerId, string legacy, CancellationToken ct)
    {
        var name = new SecretName($"providers.{providerId}.key");
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (await ExistsAsync(store, name, legacy, ct).ConfigureAwait(false))
            {
                return;
            }

            string value;
            try
            {
                value = await _bootstrap.ResolveAsync(legacy, ct).ConfigureAwait(false);
            }
            catch (SecretResolutionException)
            {
                // Nothing to import: the stored key may be added later through the setup wizard or the admin tool.
                return;
            }

            using var secret = SecretValue.FromText(value);
            await store.PutAsync(_caller, SecretScope.Installation, name, secret, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private static async Task<bool> ExistsAsync(ISecretStore store, SecretName name, string reference, CancellationToken ct)
    {
        try
        {
            using var existing = await store.GetAsync(
                new HostCaller(SecretStoreResolver.ComponentName), SecretScope.Installation, name, SecretStoreResolver.ResolvePurpose, ct)
                .ConfigureAwait(false);
            return true;
        }
        catch (SecretNotFoundException)
        {
            return false;
        }
        catch (SecretAccessDeniedException)
        {
            throw new SecretResolutionException(reference, "access to the provider key area of the secret store was denied");
        }
    }
}
