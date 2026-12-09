using Microsoft.Extensions.Configuration;

namespace Bazaar.Erasure;

/// <summary>
/// Reads the proof settings from configuration: <c>Bazaar:Erasure:Proof:SubjectSalt</c> (base64, at least 16 bytes) and
/// <c>Bazaar:Erasure:BackupWindowDays</c> (the erasure window of doc 33). A missing or invalid value yields null, so no proof is
/// issued. There is no default window: it needs counsel (doc 33), so the operator sets it.
/// </summary>
public sealed class ConfiguredErasureProofSettings(IConfiguration configuration) : IErasureProofSaltSource, IBackupExpirySource
{
    /// <inheritdoc />
    public ValueTask<byte[]?> GetSaltAsync(CancellationToken ct = default)
    {
        var text = configuration["Bazaar:Erasure:Proof:SubjectSalt"];
        byte[]? salt = null;
        if (!string.IsNullOrWhiteSpace(text))
        {
            try
            {
                var bytes = Convert.FromBase64String(text.Trim());
                if (bytes.Length >= SubjectRefHasher.MinSaltLength)
                    salt = bytes;
            }
            catch (FormatException)
            {
                // Not base64: treated as not configured.
            }
        }

        return ValueTask.FromResult(salt);
    }

    /// <inheritdoc />
    public ValueTask<DateTimeOffset?> GetBackupExpiryAsync(DateTimeOffset erasedAt, CancellationToken ct = default)
    {
        DateTimeOffset? expiry = null;
        if (int.TryParse(configuration["Bazaar:Erasure:BackupWindowDays"], out var days) && days is >= 0 and <= 3650)
            expiry = erasedAt.ToUniversalTime().AddDays(days);
        return ValueTask.FromResult(expiry);
    }
}
