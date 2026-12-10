using Bazaar.Server.Gateway.Pipeline;
using Bazaar.Server.Secrets;

namespace Bazaar.Server.Gateway.LocalRuntime;

/// <summary>
/// Serves the runtime's key for the local runtime provider's secret reference only. Every other reference goes to
/// <paramref name="fallback"/>. The key is read through <see cref="ISecretResolver"/> on each call, so rotating the value behind
/// the reference takes effect without a restart. With no key configured the provider has no reference and this is not consulted.
/// </summary>
public sealed class LocalRuntimeSecretSource(
    string keyReference,
    ISecretResolver resolver,
    IProviderSecretSource fallback,
    IProviderKeyReferences? keys = null) : IProviderSecretSource
{
    /// <summary>The provider id in the secret store: <c>secret://bazaar/providers/local-runtime/key</c> (doc 14).</summary>
    public const string ProviderId = LocalRuntimeProvider.ProviderId;

    private readonly string _keyReference = keyReference ?? throw new ArgumentNullException(nameof(keyReference));
    private readonly ISecretResolver _resolver = resolver ?? throw new ArgumentNullException(nameof(resolver));
    private readonly IProviderSecretSource _fallback = fallback ?? throw new ArgumentNullException(nameof(fallback));

    public ValueTask<string?> ResolveAsync(string secretRef, CancellationToken ct)
    {
        if (!string.Equals(secretRef, LocalRuntimeProvider.SecretRef, StringComparison.Ordinal))
        {
            return _fallback.ResolveAsync(secretRef, ct);
        }

        return ResolveKeyAsync(ct);
    }

    // A resolution failure throws SecretResolutionException, which names the reference and never the value. The gateway turns
    // any throw into a skipped candidate.
    private async ValueTask<string?> ResolveKeyAsync(CancellationToken ct)
    {
        var reference = keys is null ? _keyReference : await keys.EffectiveAsync(ProviderId, _keyReference, ct).ConfigureAwait(false);
        return await _resolver.ResolveAsync(reference, ct).ConfigureAwait(false);
    }
}

/// <summary>
/// Start-time check that a configured key resolves, so a missing variable or file stops the start with a clear error instead of
/// failing every call later. Does nothing when no key is configured: a runtime with no auth has nothing to check.
/// </summary>
public static class LocalRuntimeStartupCheck
{
    public static async Task VerifyKeyAsync(LocalRuntimeOptions options, ISecretResolver resolver, CancellationToken ct, IProviderKeyReferences? keys = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(resolver);
        if (!options.Enabled || !options.HasApiKey)
        {
            return;
        }

        string key;
        try
        {
            var reference = keys is null
                ? options.ApiKey
                : await keys.EffectiveAsync(LocalRuntimeSecretSource.ProviderId, options.ApiKey, ct).ConfigureAwait(false);
            key = await resolver.ResolveAsync(reference, ct).ConfigureAwait(false);
        }
        catch (SecretResolutionException ex)
        {
            throw new InvalidOperationException(
                $"{LocalRuntimeOptions.SectionName}:ApiKey could not be resolved, so the local runtime source cannot start. {ex.Message}",
                ex);
        }

        if (string.IsNullOrWhiteSpace(key))
        {
            throw new InvalidOperationException($"{LocalRuntimeOptions.SectionName}:ApiKey resolved to an empty value.");
        }
    }
}
