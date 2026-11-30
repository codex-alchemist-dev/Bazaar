using System.Security.Cryptography;
using Bazaar.Secrets;

namespace Bazaar.Server.Mail.BuiltIn.Identity;

/// <summary>
/// Resolves the installation's credential hashing key through <see cref="ISecretStore"/> (doc 14). The first use creates a random
/// 32-byte key and stores it; later uses read it back. The key stays in memory for the process, because every login needs it. Without
/// a secret store the provider fails, and the authenticator turns that into a denial.
/// </summary>
internal sealed class CredentialKeyProvider(ISecretStore? store) : IDisposable
{
    /// <summary>The stored secret's name. Lower case, no value in it.</summary>
    public static readonly SecretName KeyName = new("mail.builtin.credential-hmac");

    private static readonly HostCaller _caller = new("mail-builtin-identity");
    private static readonly SecretPurpose _purpose = new("mail.credential.hash");

    private readonly SemaphoreSlim _gate = new(1, 1);
    private byte[]? _key;

    /// <inheritdoc />
    public void Dispose() => _gate.Dispose();

    /// <summary>The key bytes. The array is shared: callers never change or keep it past the call.</summary>
    public async ValueTask<byte[]> GetAsync(CancellationToken ct)
    {
        if (_key is { } cached)
        {
            return cached;
        }

        if (store is null)
        {
            throw new MailboxAuthenticatorUnavailableException();
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_key is { } raced)
            {
                return raced;
            }

            byte[] key;
            try
            {
                using var existing = await store.GetAsync(_caller, SecretScope.Installation, KeyName, _purpose, ct).ConfigureAwait(false);
                key = existing.Bytes.ToArray();
            }
            catch (SecretNotFoundException)
            {
                key = RandomNumberGenerator.GetBytes(32);
                using var fresh = new SecretValue(key);
                await store.PutAsync(_caller, SecretScope.Installation, KeyName, fresh, ct).ConfigureAwait(false);
            }

            _key = key;
            return key;
        }
        finally
        {
            _gate.Release();
        }
    }
}
