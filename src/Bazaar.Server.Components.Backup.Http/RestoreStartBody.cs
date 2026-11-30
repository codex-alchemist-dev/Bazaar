using System.Text.Json;

namespace Bazaar.Server.Components.Backup.Http;

/// <summary>
/// The parsed start body. The passphrase is read straight from the JSON bytes into a char buffer, so no string of it exists until
/// the wizard call needs one, and <see cref="Dispose"/> clears the buffer. Nothing here prints it.
/// </summary>
internal sealed class RestoreStartBody : IDisposable
{
    private const int _maxPassphraseChars = 1024;
    private const int _maxIdChars = 128;

    private char[] _passphrase = [];

    public string? BundleName { get; private set; }

    public string? RecoveryCaseId { get; private set; }

    public string? RestoreId { get; private set; }

    public string? OverwriteConfirmedRestoreId { get; private set; }

    public DateTimeOffset? PointInTime { get; private set; }

    /// <summary>True when a non-empty passphrase was read.</summary>
    public bool HasPassphrase => _passphrase.Length > 0;

    /// <summary>
    /// Hands the passphrase to the wizard as a string, which the wizard's request type requires, and clears the buffer here. The
    /// caller must not keep or print the string.
    /// </summary>
    public string TakePassphrase()
    {
        var text = new string(_passphrase);
        Array.Clear(_passphrase);
        _passphrase = [];
        return text;
    }

    public void Dispose()
    {
        Array.Clear(_passphrase);
        _passphrase = [];
    }

    /// <summary>Parses <paramref name="json"/>, or returns null when it is not the expected object. Never throws on bad input.</summary>
    public static RestoreStartBody? Parse(ReadOnlySpan<byte> json)
    {
        var body = new RestoreStartBody();
        try
        {
            if (!body.Read(json))
            {
                body.Dispose();
                return null;
            }

            return body;
        }
        catch (Exception ex) when (ex is JsonException or FormatException or InvalidOperationException or ArgumentException)
        {
            body.Dispose();
            return null;
        }
    }

    private bool Read(ReadOnlySpan<byte> json)
    {
        var reader = new Utf8JsonReader(json, new JsonReaderOptions { CommentHandling = JsonCommentHandling.Disallow, MaxDepth = 8 });
        if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
        {
            return false;
        }

        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.EndObject)
            {
                return reader.Read() == false;
            }

            if (reader.TokenType != JsonTokenType.PropertyName)
            {
                return false;
            }

            var name = reader.GetString();
            if (!reader.Read())
            {
                return false;
            }

            switch (name)
            {
                case "bundleName":
                    BundleName = ReadString(ref reader, _maxIdChars);
                    break;
                case "recoveryCaseId":
                    RecoveryCaseId = ReadString(ref reader, _maxIdChars);
                    break;
                case "restoreId":
                    RestoreId = ReadString(ref reader, _maxIdChars);
                    break;
                case "overwriteConfirmedRestoreId":
                    OverwriteConfirmedRestoreId = ReadString(ref reader, _maxIdChars);
                    break;
                case "pointInTime":
                    PointInTime = reader.TokenType == JsonTokenType.Null ? null : reader.GetDateTimeOffset();
                    break;
                case "passphrase":
                    ReadPassphrase(ref reader);
                    break;
                default:
                    reader.Skip();
                    break;
            }
        }

        return false;
    }

    private static string? ReadString(ref Utf8JsonReader reader, int max)
    {
        if (reader.TokenType == JsonTokenType.Null)
        {
            return null;
        }

        if (reader.TokenType != JsonTokenType.String)
        {
            throw new JsonException();
        }

        var value = reader.GetString();
        return value is { Length: > 0 } && value.Length <= max ? value : throw new JsonException();
    }

    private void ReadPassphrase(ref Utf8JsonReader reader)
    {
        if (reader.TokenType != JsonTokenType.String)
        {
            throw new JsonException();
        }

        var buffer = new char[reader.ValueSpan.Length];
        try
        {
            var written = reader.CopyString(buffer);
            if (written is 0 or > _maxPassphraseChars)
            {
                throw new JsonException();
            }

            Array.Clear(_passphrase);
            _passphrase = buffer.AsSpan(0, written).ToArray();
        }
        finally
        {
            Array.Clear(buffer);
        }
    }
}
