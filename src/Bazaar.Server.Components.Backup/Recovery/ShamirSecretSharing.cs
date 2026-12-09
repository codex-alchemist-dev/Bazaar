using System.Security.Cryptography;
using System.Text;

namespace Bazaar.Server.Components.Backup.Recovery;

/// <summary>One Shamir share: the x coordinate (1 to 255, never 0) and one y byte per secret byte.</summary>
public sealed record RecoveryShare(byte Index, byte[] Value);

/// <summary>The shares of one split plus a key check so a combine can tell a wrong or short set from the real secret.</summary>
public sealed record RecoveryShareSet(IReadOnlyList<RecoveryShare> Shares, int Threshold, byte[] KeyCheck);

/// <summary>Why a combine was refused.</summary>
public sealed class ShamirException(string message) : Exception(message);

/// <summary>
/// k-of-n Shamir secret sharing over GF(256) (doc 48 section 7: each backup owner holds a share). Splits a secret
/// (for example the recovery bundle key) so any <c>k</c> shares recover it and fewer reveal nothing. Combine refuses
/// duplicate share indices (a reused share counts once and is rejected, never silently double counted) and checks the
/// result against a key check, so k-1 shares fail loudly instead of returning a wrong secret.
/// </summary>
public static class ShamirSecretSharing
{
    /// <summary>The most shares a split can make (x coordinates 1 to 255).</summary>
    public const int MaxShares = 255;

    private static readonly byte[] _exp = new byte[512];
    private static readonly byte[] _log = new byte[256];

    static ShamirSecretSharing()
    {
        // GF(256) with the AES polynomial 0x11b, generator 3.
        var x = 1;
        for (var i = 0; i < 255; i++)
        {
            _exp[i] = (byte)x;
            _log[x] = (byte)i;
            var doubled = x << 1;
            if ((doubled & 0x100) != 0)
            {
                doubled ^= 0x11b;
            }

            x = doubled ^ x;
            x &= 0xff;
        }

        for (var i = 255; i < 512; i++)
        {
            _exp[i] = _exp[i - 255];
        }
    }

    /// <summary>Splits <paramref name="secret"/> into <paramref name="n"/> shares, any <paramref name="k"/> of which recover it.</summary>
    /// <exception cref="ArgumentOutOfRangeException">k or n is out of range (1 &lt;= k &lt;= n &lt;= 255).</exception>
    public static RecoveryShareSet Split(ReadOnlySpan<byte> secret, int k, int n)
    {
        if (secret.IsEmpty)
        {
            throw new ArgumentException("The secret must not be empty.", nameof(secret));
        }

        if (n < 1 || n > MaxShares)
        {
            throw new ArgumentOutOfRangeException(nameof(n), $"n must be between 1 and {MaxShares}.");
        }

        if (k < 1 || k > n)
        {
            throw new ArgumentOutOfRangeException(nameof(k), "k must be between 1 and n.");
        }

        var values = new byte[n][];
        for (var s = 0; s < n; s++)
        {
            values[s] = new byte[secret.Length];
        }

        var coeffs = new byte[k];
        for (var b = 0; b < secret.Length; b++)
        {
            coeffs[0] = secret[b];
            if (k > 1)
            {
                RandomNumberGenerator.Fill(coeffs.AsSpan(1));
                if (coeffs[k - 1] == 0)
                {
                    // Keep the polynomial at full degree so k-1 shares carry no information.
                    coeffs[k - 1] = (byte)RandomNumberGenerator.GetInt32(1, 256);
                }
            }

            for (var s = 0; s < n; s++)
            {
                values[s][b] = Evaluate(coeffs, (byte)(s + 1));
            }
        }

        CryptographicOperations.ZeroMemory(coeffs);
        var shares = new RecoveryShare[n];
        for (var s = 0; s < n; s++)
        {
            shares[s] = new RecoveryShare((byte)(s + 1), values[s]);
        }

        return new RecoveryShareSet(shares, k, KeyCheckFor(secret));
    }

    /// <summary>
    /// Recovers the secret from at least the threshold of distinct shares.
    /// </summary>
    /// <exception cref="ShamirException">Too few shares, a duplicate or invalid index, mismatched lengths, or the key check fails.</exception>
    public static byte[] Combine(IReadOnlyCollection<RecoveryShare> shares, int threshold, ReadOnlySpan<byte> keyCheck)
    {
        ArgumentNullException.ThrowIfNull(shares);
        ArgumentOutOfRangeException.ThrowIfLessThan(threshold, 1);

        if (shares.Count < threshold)
        {
            throw new ShamirException($"Need {threshold} shares, got {shares.Count}.");
        }

        var seen = new HashSet<byte>();
        foreach (var share in shares)
        {
            ArgumentNullException.ThrowIfNull(share);
            if (share.Index == 0)
            {
                throw new ShamirException("Share index 0 is invalid.");
            }

            if (!seen.Add(share.Index))
            {
                throw new ShamirException($"Share {share.Index} was presented more than once.");
            }
        }

        var list = shares.ToArray();
        var length = list[0].Value.Length;
        if (length == 0 || list.Any(s => s.Value.Length != length))
        {
            throw new ShamirException("Shares have different or empty lengths.");
        }

        // Lagrange interpolation at x = 0 using exactly the first `threshold` shares.
        var used = list.Take(threshold).ToArray();
        var secret = new byte[length];
        for (var b = 0; b < length; b++)
        {
            byte acc = 0;
            for (var i = 0; i < used.Length; i++)
            {
                byte num = 1;
                byte den = 1;
                for (var j = 0; j < used.Length; j++)
                {
                    if (i == j)
                    {
                        continue;
                    }

                    num = Mul(num, used[j].Index);
                    den = Mul(den, (byte)(used[i].Index ^ used[j].Index));
                }

                acc ^= Mul(used[i].Value[b], Div(num, den));
            }

            secret[b] = acc;
        }

        if (!CryptographicOperations.FixedTimeEquals(KeyCheckFor(secret), keyCheck))
        {
            CryptographicOperations.ZeroMemory(secret);
            throw new ShamirException("The shares do not reconstruct the secret.");
        }

        return secret;
    }

    private static byte[] KeyCheckFor(ReadOnlySpan<byte> secret)
    {
        var tag = "bazaar.recovery.shamir.keycheck.v1"u8;
        var data = new byte[tag.Length + secret.Length];
        tag.CopyTo(data);
        secret.CopyTo(data.AsSpan(tag.Length));
        var hash = SHA256.HashData(data);
        CryptographicOperations.ZeroMemory(data);
        return hash;
    }

    private static byte Evaluate(byte[] coeffs, byte x)
    {
        byte result = 0;
        for (var i = coeffs.Length - 1; i >= 0; i--)
        {
            result = (byte)(Mul(result, x) ^ coeffs[i]);
        }

        return result;
    }

    private static byte Mul(byte a, byte b) => a == 0 || b == 0 ? (byte)0 : _exp[_log[a] + _log[b]];

    private static byte Div(byte a, byte b) => a == 0 ? (byte)0 : _exp[_log[a] + 255 - _log[b]];
}
