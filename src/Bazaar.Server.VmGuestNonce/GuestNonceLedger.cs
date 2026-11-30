using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using Bazaar.Server.VmTransport;

namespace Bazaar.Server.VmGuestNonce;

/// <summary>
/// The guest nonce ledger (doc 16 "Guest nonce", PROPOSED). Issues one random 32-byte nonce per VM start, keeps only its SHA-256 hash, and accepts
/// it once within its lifetime. It is also the <see cref="IGuestNonceVerifier"/> the guest channel asks at Hello.
/// </summary>
/// <remarks>
/// The plaintext leaves the ledger once, as <see cref="IssuedGuestNonce.Value"/>, and is never logged here. A presented value that is empty or longer
/// than <see cref="MaxPresentedLength"/> is refused before the store is asked, so a hostile guest cannot make the host hash or store large input.
/// </remarks>
public sealed class GuestNonceLedger : IGuestNonceLedger
{
    /// <summary>The longest presented value the verifier hashes. A nonce is 43 characters, so this leaves room and no more.</summary>
    public const int MaxPresentedLength = 128;

    private const int _nonceBytes = 32;

    private readonly IGuestNonceStore _store;
    private readonly GuestNonceOptions _options;
    private readonly TimeProvider _time;

    /// <summary>Creates the ledger over a store, with the lifetime from <paramref name="options"/> and the clock from <paramref name="time"/>.</summary>
    public GuestNonceLedger(IGuestNonceStore store, GuestNonceOptions options, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(time);
        _store = store;
        _options = options;
        _time = time;
    }

    /// <inheritdoc />
    public async ValueTask<IssuedGuestNonce> IssueAsync(Guid vmId, CancellationToken ct)
    {
        var bytes = RandomNumberGenerator.GetBytes(_nonceBytes);
        try
        {
            var value = Base64Url.EncodeToString(bytes);
            var hash = SHA256.HashData(Encoding.UTF8.GetBytes(value));
            var now = _time.GetUtcNow();
            var expiresAt = now + _options.Lifetime;
            await _store.UpsertAsync(new GuestNonceRecord(vmId, hash, now, expiresAt, null), ct).ConfigureAwait(false);
            return new IssuedGuestNonce(value, expiresAt);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }

    /// <inheritdoc />
    public ValueTask<bool> HasPendingAsync(Guid vmId, CancellationToken ct) =>
        _store.HasPendingAsync(vmId, _time.GetUtcNow(), ct);

    /// <inheritdoc />
    public ValueTask RevokeAsync(Guid vmId, CancellationToken ct) =>
        _store.DeleteAsync(vmId, ct);

    /// <inheritdoc />
    public ValueTask<bool> VerifyAndConsumeAsync(Guid vmId, string presented, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(presented) || presented.Length > MaxPresentedLength)
        {
            return ValueTask.FromResult(false);
        }

        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(presented));
        return _store.TryConsumeAsync(vmId, hash, _time.GetUtcNow(), ct);
    }
}
