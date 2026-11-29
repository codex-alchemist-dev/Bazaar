using System.Net.Http.Headers;
using System.Text.Json;

namespace Bazaar.Server.Notifications.Fcm;

/// <summary>JSON and header helpers for the FCM and token responses. Nothing here reads or returns recipient content.</summary>
internal static class FcmResponses
{
    /// <summary>Reads the message name from a successful send response, or an empty string when it is absent.</summary>
    public static string MessageName(string body)
    {
        var name = ReadString(body, root => root.TryGetProperty("name", out var value) ? value : null);
        return name ?? string.Empty;
    }

    /// <summary>Reads the Google error status (for example UNREGISTERED or INVALID_ARGUMENT), or null when absent.</summary>
    public static string? ErrorStatus(string body) =>
        ReadString(body, root => root.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.Object
            && error.TryGetProperty("status", out var status)
            ? status
            : null);

    /// <summary>
    /// Builds the send body: <c>{"message":{"token":"...","data":{"kind":"..."}}}</c>. The data payload holds the kind only.
    /// </summary>
    /// <param name="token">The FCM registration token of the device. FCM requires it inside the message object.</param>
    /// <param name="kind">The wake kind, an open token.</param>
    public static byte[] MessageBody(string token, string kind)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteStartObject("message");
            writer.WriteString("token", token);
            writer.WriteStartObject("data");
            writer.WriteString("kind", kind);
            writer.WriteEndObject();
            writer.WriteEndObject();
            writer.WriteEndObject();
        }

        return buffer.ToArray();
    }

    /// <summary>Reads a Retry-After value, as delta seconds or an HTTP date, into a delay from <paramref name="now"/>.</summary>
    public static TimeSpan? RetryAfterOf(RetryConditionHeaderValue? value, DateTimeOffset now)
    {
        if (value is null)
        {
            return null;
        }

        if (value.Delta is { } delta)
        {
            return delta;
        }

        if (value.Date is { } date)
        {
            var wait = date - now;
            return wait > TimeSpan.Zero ? wait : TimeSpan.Zero;
        }

        return null;
    }

    private static string? ReadString(string body, Func<JsonElement, JsonElement?> pick)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            if (pick(document.RootElement) is { ValueKind: JsonValueKind.String } value)
            {
                return value.GetString();
            }
        }
        catch (JsonException)
        {
            return null;
        }

        return null;
    }
}
