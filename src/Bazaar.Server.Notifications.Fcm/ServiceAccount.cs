using System.Security.Cryptography;
using System.Text.Json;

namespace Bazaar.Server.Notifications.Fcm;

/// <summary>
/// The fields of a Google service-account JSON file that the FCM channel uses. The private key is held in memory only and is
/// never written to a log or an error message.
/// </summary>
/// <param name="ClientEmail">The service account's email, used as the JWT issuer.</param>
/// <param name="PrivateKeyPem">The RSA private key in PEM form, used to sign the JWT assertion.</param>
/// <param name="TokenUri">The OAuth2 token endpoint the assertion is exchanged at. Must be an absolute https URI.</param>
internal sealed record ServiceAccount(string ClientEmail, string PrivateKeyPem, Uri TokenUri)
{
    /// <summary>Reads and checks a service-account file.</summary>
    /// <param name="path">The path to the JSON file.</param>
    /// <exception cref="InvalidOperationException">A field is missing or malformed. The message names the field only.</exception>
    public static ServiceAccount Load(string path) => Parse(File.ReadAllText(path));

    /// <summary>Parses the JSON text of a service-account file.</summary>
    /// <param name="json">The file contents.</param>
    /// <exception cref="InvalidOperationException">A field is missing or malformed. The message names the field only.</exception>
    public static ServiceAccount Parse(string json)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json);
        }
        catch (JsonException)
        {
            throw new InvalidOperationException("The FCM service-account file is not valid JSON.");
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                throw new InvalidOperationException("The FCM service-account file is not a JSON object.");
            }

            var clientEmail = ReadString(root, "client_email");
            var privateKey = ReadString(root, "private_key");
            var tokenUriText = ReadString(root, "token_uri");

            if (!ImportsAsRsa(privateKey))
            {
                throw new InvalidOperationException("The FCM service-account field 'private_key' is not a valid RSA PEM key.");
            }

            if (!Uri.TryCreate(tokenUriText, UriKind.Absolute, out var tokenUri) || tokenUri.Scheme != Uri.UriSchemeHttps)
            {
                throw new InvalidOperationException("The FCM service-account field 'token_uri' must be an absolute https URI.");
            }

            return new ServiceAccount(clientEmail, privateKey, tokenUri);
        }
    }

    private static string ReadString(JsonElement root, string field)
    {
        if (!root.TryGetProperty(field, out var value))
        {
            throw new InvalidOperationException($"The FCM service-account file is missing the field '{field}'.");
        }

        if (value.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(value.GetString()))
        {
            throw new InvalidOperationException($"The FCM service-account field '{field}' is malformed.");
        }

        return value.GetString()!;
    }

    private static bool ImportsAsRsa(string pem)
    {
        try
        {
            using var rsa = RSA.Create();
            rsa.ImportFromPem(pem);
            return true;
        }
        catch (CryptographicException)
        {
            return false;
        }
    }
}
