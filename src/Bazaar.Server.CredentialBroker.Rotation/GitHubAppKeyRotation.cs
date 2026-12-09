using System.Collections.Concurrent;
using Bazaar.Secrets;
using Bazaar.Server.Identity.GitHubApp;

namespace Bazaar.Server.CredentialBroker.Rotation;

/// <summary>
/// The <c>github-app-key</c> rotation class (doc 48 section 10, doc 14). <see cref="RewrapAsync"/> asks the issuer for a new private key
/// per App and keeps it staged in memory; nothing is stored, so the stored key and its record stay the active ones. The test call signs an
/// App JWT with each new key and mints, then discards, one narrow installation token. Only <see cref="RetireOldAsync"/> writes the new key
/// to the secret store (the record <c>github-app.&lt;agent&gt;</c>) and revokes the old one at the source. <see cref="DiscardAsync"/>
/// revokes the staged new keys and leaves the stored keys untouched. A staged key lost to a crash is an unused extra key at the source,
/// which the issuer can sweep. Keys never reach audit, exceptions or <c>ToString</c>.
/// </summary>
public sealed class GitHubAppKeyRotation(
    IGitHubAppRotationRoster roster,
    IGitHubAppKeyIssuer issuer,
    ISecretStore secrets,
    GitHubAppJwtSigner signer,
    IGitHubInstallationTokenClient client) : IRotatableSecretClass
{
    /// <summary>The class name and its setting key segment.</summary>
    public const string ClassName = "github-app-key";

    private static readonly TimeSpan _testLifetime = TimeSpan.FromMinutes(5);

    private readonly SecretStoreGitHubAppKeyStore _keys = new(secrets);
    private readonly ConcurrentDictionary<string, List<Entry>> _staged = new(StringComparer.Ordinal);

    /// <inheritdoc />
    public string Name => ClassName;

    /// <inheritdoc />
    public async Task<string> RewrapAsync(CancellationToken ct)
    {
        var subjects = await roster.ListAsync(ct).ConfigureAwait(false);
        if (subjects.Count == 0)
        {
            throw new InvalidOperationException("No GitHub App is registered for rotation.");
        }

        var entries = new List<Entry>(subjects.Count);
        try
        {
            foreach (var subject in subjects)
            {
                var old = await _keys.GetAppAsync(subject.AgentId, ct).ConfigureAwait(false);
                var issued = await issuer.IssueAsync(subject.AgentId, ct).ConfigureAwait(false);
                entries.Add(new Entry(subject, new IssuedGitHubAppKey(old.AppId, old.PrivateKeyPem), issued));
            }
        }
        catch
        {
            await RevokeNewKeysAsync(entries).ConfigureAwait(false);
            throw;
        }

        var id = Guid.NewGuid().ToString("N");
        _staged[id] = entries;
        return id;
    }

    /// <inheritdoc />
    public async Task<bool> TestCallAsync(string candidate, CancellationToken ct)
    {
        if (!_staged.TryGetValue(candidate, out var entries))
        {
            return false;
        }

        foreach (var entry in entries)
        {
            try
            {
                var credentials = new GitHubAppCredentials(
                    entry.New.AppId,
                    GitHubAppKeyValidation.ValidatePrivateKeyPem(entry.New.PrivateKeyPem));
                var jwt = signer.CreateJwt(credentials.AppId, credentials.PrivateKeyPem);
                var request = new GitHubAppTokenRequest(entry.Subject.InstallationId, [entry.Subject.Repository], entry.Subject.Permissions, _testLifetime);

                // The token proves the key works. It is dropped here: never stored, logged or returned.
                _ = await client.CreateInstallationTokenAsync(entry.Subject.InstallationId, jwt, request, ct).ConfigureAwait(false);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                return false;
            }
        }

        return true;
    }

    /// <inheritdoc />
    public async Task RetireOldAsync(string candidate, CancellationToken ct)
    {
        if (!_staged.TryGetValue(candidate, out var entries))
        {
            throw new InvalidOperationException("No such rotation candidate.");
        }

        // Each App is switched on its own: store the new key first, then revoke the old one at the source. A failure leaves the
        // remaining entries staged, so a retry does not lose their new keys.
        while (entries.Count > 0)
        {
            var entry = entries[0];
            await _keys.SetAppAsync(entry.Subject.AgentId, new GitHubAppCredentials(entry.New.AppId, entry.New.PrivateKeyPem), ct).ConfigureAwait(false);
            entries.RemoveAt(0);
            await issuer.RevokeAsync(entry.Subject.AgentId, entry.Old, ct).ConfigureAwait(false);
        }

        _staged.TryRemove(candidate, out _);
    }

    /// <inheritdoc />
    public async Task DiscardAsync(string candidate, CancellationToken ct)
    {
        if (_staged.TryRemove(candidate, out var entries))
        {
            await RevokeNewKeysAsync(entries).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public override string ToString() => "GitHubAppKeyRotation(" + ClassName + ")";

    private async Task RevokeNewKeysAsync(List<Entry> entries)
    {
        foreach (var entry in entries)
        {
            try
            {
                await issuer.RevokeAsync(entry.Subject.AgentId, entry.New, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                // Best effort: an unrevoked extra key is unused, and the stored key is untouched either way.
            }
        }
    }

    private sealed record Entry(GitHubAppRotationSubject Subject, IssuedGitHubAppKey Old, IssuedGitHubAppKey New);
}
