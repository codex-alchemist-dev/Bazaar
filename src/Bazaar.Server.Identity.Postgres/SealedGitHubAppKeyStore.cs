using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Bazaar.Server.Identity.GitHubApp;
using Bazaar.Server.Identity.Kek;

namespace Bazaar.Server.Identity.Postgres;

/// <summary>
/// Durable, sealed <see cref="IGitHubAppKeyStore"/> (doc 14, C05; doc 61 sealed storage). Each App's id and PEM key are sealed with
/// AES-256-GCM under the install-scope data key (<c>soul_dek</c>, scope <c>install</c>). That data key is wrapped by the host KEK
/// through <see cref="IKekProvider"/>. The associated data names the agent, so a record moved to another agent does not open.
/// Keys are never held in memory-only storage. Only host-side code reads them; no VM, agent tool or browser path does.
/// </summary>
public sealed class SealedGitHubAppKeyStore(IKekProvider kek, ISoulDekStore deks, IGitHubAppCredentialRows rows, TimeProvider? time = null)
    : IGitHubAppKeyStore
{
    /// <summary>The <c>soul_dek</c> scope that holds provider and GitHub App data keys.</summary>
    public const string InstallScope = "install";

    private const int _nonceSize = 12;
    private const int _tagSize = 16;

    private readonly SoulDekService _deks = new(kek, deks);
    private readonly IGitHubAppCredentialRows _rows = rows;
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    /// <summary>Seals and stores the App for an agent, retiring any earlier record for that agent.</summary>
    /// <param name="agentId">The agent that owns the App.</param>
    /// <param name="credentials">The App id and PEM private key.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    public async ValueTask SetAppAsync(string agentId, GitHubAppCredentials credentials, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(agentId);
        ArgumentNullException.ThrowIfNull(credentials);

        using var dek = await _deks.GetOrCreateAsync(InstallScope, cancellationToken).ConfigureAwait(false);
        var nonce = RandomNumberGenerator.GetBytes(_nonceSize);
        var plaintext = Encoding.UTF8.GetBytes(credentials.AppId.ToString(CultureInfo.InvariantCulture) + "\n" + credentials.PrivateKeyPem);
        try
        {
            var sealedBytes = Seal(dek.Key.Span, nonce, plaintext, agentId);
            await _rows.ReplaceActiveAsync(
                    new GitHubAppCredentialRow(agentId, sealedBytes, nonce, dek.DekId),
                    _time.GetUtcNow(),
                    cancellationToken)
                .ConfigureAwait(false);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plaintext);
        }
    }

    /// <inheritdoc />
    public async ValueTask<GitHubAppCredentials> GetAppAsync(string agentId, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(agentId))
        {
            throw new GitHubAppKeyNotFoundException(agentId ?? string.Empty);
        }

        var row = await _rows.GetActiveAsync(agentId, cancellationToken).ConfigureAwait(false)
            ?? throw new GitHubAppKeyNotFoundException(agentId);

        using var dek = await _deks.OpenAsync(InstallScope, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("The install data key is missing, so sealed GitHub App keys cannot be opened.");
        if (dek.DekId != row.DekId)
        {
            throw new InvalidOperationException("A GitHub App key was sealed under a retired install key and cannot be opened.");
        }

        var plaintext = Open(dek.Key.Span, row, agentId);
        try
        {
            var text = Encoding.UTF8.GetString(plaintext);
            var newline = text.IndexOf('\n', StringComparison.Ordinal);
            if (newline <= 0
                || !long.TryParse(text.AsSpan(0, newline), NumberStyles.None, CultureInfo.InvariantCulture, out var appId))
            {
                throw new InvalidOperationException("The sealed GitHub App record is malformed.");
            }

            return new GitHubAppCredentials(appId, text[(newline + 1)..]);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plaintext);
        }
    }

    private static byte[] AssociatedData(string agentId) => Encoding.UTF8.GetBytes("bazaar.github_app.v1:" + agentId);

    private static byte[] Seal(ReadOnlySpan<byte> key, byte[] nonce, ReadOnlySpan<byte> plaintext, string agentId)
    {
        var sealedBytes = new byte[plaintext.Length + _tagSize];
        using var aes = new AesGcm(key, _tagSize);
        aes.Encrypt(nonce, plaintext, sealedBytes.AsSpan(0, plaintext.Length), sealedBytes.AsSpan(plaintext.Length), AssociatedData(agentId));
        return sealedBytes;
    }

    private static byte[] Open(ReadOnlySpan<byte> key, GitHubAppCredentialRow row, string agentId)
    {
        if (row.Sealed.Length <= _tagSize || row.Nonce.Length != _nonceSize)
        {
            throw new InvalidOperationException("The sealed GitHub App record is malformed.");
        }

        var body = row.Sealed.AsSpan(0, row.Sealed.Length - _tagSize);
        var tag = row.Sealed.AsSpan(row.Sealed.Length - _tagSize);
        var plaintext = new byte[body.Length];
        using var aes = new AesGcm(key, _tagSize);
        aes.Decrypt(row.Nonce, body, tag, plaintext, AssociatedData(agentId));
        return plaintext;
    }
}
