using System.Globalization;
using System.Security.Cryptography;

namespace Bazaar.Server.Identity.GitHubApp;

/// <summary>
/// Checks a GitHub App id and PEM private key from the operator before anything is stored (doc 14, C05). Validation runs first, so a
/// refused import writes nothing. Errors never include the key text.
/// </summary>
public static class GitHubAppKeyValidation
{
    /// <summary>Parses the App id. Returns it only when it is a positive whole number.</summary>
    /// <exception cref="ArgumentException">The id is not a positive whole number.</exception>
    public static long ParseAppId(string? text)
    {
        if (!long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var appId) || appId <= 0)
        {
            throw new ArgumentException("The GitHub App id must be a positive whole number.", nameof(text));
        }

        return appId;
    }

    /// <summary>Checks that the text is an RSA private key in PEM form, and returns it unchanged.</summary>
    /// <exception cref="ArgumentException">The text is not an RSA private key in PEM form.</exception>
    public static string ValidatePrivateKeyPem(string? pem)
    {
        if (string.IsNullOrWhiteSpace(pem) || !pem.Contains("PRIVATE KEY", StringComparison.Ordinal))
        {
            throw new ArgumentException("The key file must hold a PEM private key.", nameof(pem));
        }

        try
        {
            using var rsa = RSA.Create();
            rsa.ImportFromPem(pem);
        }
        catch (CryptographicException)
        {
            throw new ArgumentException("The key file is not a readable RSA private key in PEM form.", nameof(pem));
        }

        return pem;
    }
}
