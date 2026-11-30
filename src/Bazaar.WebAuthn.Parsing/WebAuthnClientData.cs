using System.Buffers.Text;
using System.Text.Json;

namespace Bazaar.WebAuthn.Parsing;

/// <summary>
/// The collected client data of a WebAuthn ceremony (W3C WebAuthn section 5.8.1), parsed strictly: the type, the challenge
/// (base64url, decoded) and the origin must be present and non-empty strings, and a cross-origin request is refused. The caller
/// decides what the type, challenge and origin must equal. Extension members are not read here.
/// </summary>
public sealed record WebAuthnClientData(string Type, byte[] Challenge, string Origin)
{
    /// <summary>The longest client data accepted, in bytes.</summary>
    public const int MaxLength = 2048;

    /// <summary>The shortest decoded challenge accepted, in bytes.</summary>
    public const int MinChallengeLength = 16;

    /// <summary>The longest decoded challenge accepted, in bytes.</summary>
    public const int MaxChallengeLength = 64;

    /// <summary>Parses the JSON. Returns false for an empty, oversized, malformed, deep or commented document, or a missing or mistyped member.</summary>
    public static bool TryParse(ReadOnlySpan<byte> json, out WebAuthnClientData? parsed)
    {
        parsed = null;
        if (json.IsEmpty || json.Length > MaxLength)
        {
            return false;
        }

        try
        {
            var reader = new Utf8JsonReader(json, new JsonReaderOptions { MaxDepth = 4, CommentHandling = JsonCommentHandling.Disallow });
            using var doc = JsonDocument.ParseValue(ref reader);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !TryString(root, "type", out var type)
                || !TryString(root, "challenge", out var challengeText) || !TryString(root, "origin", out var origin))
            {
                return false;
            }

            // A cross-origin request is never a first-party ceremony. An absent member or an explicit false is fine.
            if (root.TryGetProperty("crossOrigin", out var cross) && cross.ValueKind != JsonValueKind.False)
            {
                return false;
            }

            if (!TryDecodeChallenge(challengeText, out var challenge))
            {
                return false;
            }

            parsed = new WebAuthnClientData(type, challenge, origin);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool TryDecodeChallenge(string text, out byte[] challenge)
    {
        challenge = [];
        if (text.Length > (MaxChallengeLength * 4 / 3) + 4)
        {
            return false;
        }

        try
        {
            challenge = Base64Url.DecodeFromChars(text);
        }
        catch (FormatException)
        {
            return false;
        }

        return challenge.Length is >= MinChallengeLength and <= MaxChallengeLength;
    }

    private static bool TryString(JsonElement element, string name, out string value)
    {
        value = string.Empty;
        if (!element.TryGetProperty(name, out var p) || p.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        value = p.GetString() ?? string.Empty;
        return value.Length > 0;
    }
}
