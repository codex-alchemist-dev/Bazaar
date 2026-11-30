using Bazaar.Secrets;
using Bazaar.Server.Identity.Signing;

namespace Bazaar.Server.Identity.Postgres;

/// <summary>
/// <see cref="ISigningKeyStore"/> over the one secret store (doc 14 "One secret store"). Each key's KEK-wrapped bytes are an
/// installation-scope secret <c>signing-key.&lt;dek id N&gt;</c>; <see cref="ISigningKeyIndex"/> keeps which keys exist, which one is live
/// and when each retired. The signer and its wrapper are unchanged. A key whose secret is gone (cleared after its grace period) reads as
/// a row with no wrap, exactly as the legacy store did.
/// </summary>
public sealed class SecretStoreSigningKeyStore(ISigningKeyIndex index, ISecretStore secrets, TimeProvider? time = null) : ISigningKeyStore
{
    /// <summary>The name prefix of every signing key secret.</summary>
    public const string NamePrefix = IdentitySecretPolicy.SigningKeyNamePrefix;

    /// <summary>The purpose of a read.</summary>
    public const string ReadPurposeValue = IdentitySecretPolicy.SigningKeyReadPurpose;

    private static readonly HostCaller _caller = new(Bazaar.Server.Identity.GitHubApp.SecretStoreGitHubAppKeyStore.Component);

    private readonly TimeProvider _time = time ?? TimeProvider.System;

    /// <summary>The secret name for a key id.</summary>
    public static SecretName NameFor(Guid dekId) => new(NamePrefix + dekId.ToString("N"));

    /// <inheritdoc />
    public async ValueTask<SigningKeyRow?> GetLiveAsync(string scope, CancellationToken cancellationToken = default)
    {
        var live = await index.GetLiveAsync(scope, cancellationToken).ConfigureAwait(false);
        return live is null ? null : await ToRowAsync(live, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<SigningKeyRow>> ListAsync(string scope, CancellationToken cancellationToken = default)
    {
        var rows = new List<SigningKeyRow>();
        foreach (var item in await index.ListAsync(scope, cancellationToken).ConfigureAwait(false))
        {
            rows.Add(await ToRowAsync(item, cancellationToken).ConfigureAwait(false));
        }

        return rows;
    }

    /// <inheritdoc />
    public async ValueTask<SigningKeyRow> RotateAsync(NewSigningKey newKey, DateTimeOffset retiredAt, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(newKey);
        var name = NameFor(newKey.DekId);
        // The secret goes in first. Nothing refers to it until the index row exists, so a reader never sees a live key without its wrap.
        using (var value = new SecretValue(newKey.WrappedDek))
        {
            await secrets.PutAsync(_caller, SecretScope.Installation, name, value, cancellationToken).ConfigureAwait(false);
        }

        if (await index.TryRotateAsync(newKey, retiredAt, cancellationToken).ConfigureAwait(false))
        {
            return new SigningKeyRow(newKey.DekId, newKey.Scope, newKey.WrappedDek, newKey.KekId, newKey.CreatedAt, null);
        }

        // Lost the race: drop our unreferenced secret and use the winner's live row.
        await secrets.DeleteAsync(_caller, SecretScope.Installation, name, cancellationToken).ConfigureAwait(false);
        var winner = await GetLiveAsync(newKey.Scope, cancellationToken).ConfigureAwait(false);
        return winner ?? throw new InvalidOperationException("A signing-key rotation lost a race, and no live key was found afterwards.");
    }

    /// <inheritdoc />
    public async ValueTask ClearRetiredWrapsAsync(string scope, DateTimeOffset retiredOnOrBefore, CancellationToken cancellationToken = default)
    {
        foreach (var id in await index.ClearRetiredAsync(scope, retiredOnOrBefore, _time.GetUtcNow(), cancellationToken).ConfigureAwait(false))
        {
            await secrets.DeleteAsync(_caller, SecretScope.Installation, NameFor(id), cancellationToken).ConfigureAwait(false);
        }
    }

    private async ValueTask<SigningKeyRow> ToRowAsync(SigningKeyIndexRow item, CancellationToken cancellationToken)
    {
        byte[]? wrapped = null;
        try
        {
            using var value = await secrets.GetAsync(_caller, SecretScope.Installation, NameFor(item.DekId), new SecretPurpose(ReadPurposeValue), cancellationToken).ConfigureAwait(false);
            wrapped = value.Bytes.ToArray();
        }
        catch (SecretNotFoundException)
        {
            // Cleared after the grace period: no wrap, as in the legacy store.
        }

        return new SigningKeyRow(item.DekId, item.Scope, wrapped, item.KekId, item.CreatedAt, item.RetiredAt);
    }
}
