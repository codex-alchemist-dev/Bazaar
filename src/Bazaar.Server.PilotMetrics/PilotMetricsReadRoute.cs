using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Matching;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.PilotMetrics;

/// <summary>
/// <c>POST /company/pilot-metrics</c> with <c>{ "fromUtc": "...", "untilUtc": "..." }</c>; both fields are optional and an empty body counts
/// as <c>{}</c>. Answers <c>{ fromUtc, untilUtc, metrics: [{ key, available, unavailableReason, numerator, denominator, value, unit, truncated }] }</c>.
/// An unavailable metric carries nulls and a reason, never zeros.
/// </summary>
/// <remarks>
/// The guard runs first and a non-null guard result is returned as it is. A body that is not a JSON object, a field that is not an ISO-8601
/// string, an empty or reversed window, a window over <c>MaxWindowDays</c>, or a body over 4 KB answers 400. The JSON is written by hand with
/// <see cref="Utf8JsonWriter"/>, so the module stays AOT-safe.
/// </remarks>
public static class PilotMetricsReadRoute
{
    /// <summary>Route path.</summary>
    public const string Path = "/company/pilot-metrics";

    private const int _maxBodyBytes = 4096;

    /// <summary>Maps the route onto <paramref name="routes"/>.</summary>
    public static IEndpointRouteBuilder MapCompanyPilotMetrics(this IEndpointRouteBuilder routes, Func<HttpContext, ValueTask<IResult?>> guard)
    {
        ArgumentNullException.ThrowIfNull(routes);
        ArgumentNullException.ThrowIfNull(guard);

        RequestDelegate handler = async http =>
        {
            var refused = await guard(http);
            var result = refused ?? await HandleAsync(http);
            await result.ExecuteAsync(http);
        };
        routes.Map(Path, handler).WithMetadata(new HttpMethodMetadata(["POST"]));
        return routes;
    }

    private static async Task<IResult> HandleAsync(HttpContext http)
    {
        var bytes = await ReadBodyAsync(http.Request, http.RequestAborted);
        if (bytes is null || !TryReadWindow(bytes, out var from, out var until))
        {
            return BadRequest();
        }

        try
        {
            var report = await http.RequestServices.GetRequiredService<IPilotMetricsService>().ReportAsync(from, until, http.RequestAborted);
            return Results.Bytes(Write(report), "application/json");
        }
        catch (ArgumentException)
        {
            return BadRequest();
        }
    }

    private static byte[] Write(PilotMetricsReport report)
    {
        using var stream = new MemoryStream();
        using (var json = new Utf8JsonWriter(stream))
        {
            json.WriteStartObject();
            json.WriteString("fromUtc", report.FromUtc.ToString("O", CultureInfo.InvariantCulture));
            json.WriteString("untilUtc", report.UntilUtc.ToString("O", CultureInfo.InvariantCulture));
            json.WriteStartArray("metrics");
            foreach (var metric in report.Metrics)
            {
                json.WriteStartObject();
                json.WriteString("key", metric.Key);
                json.WriteBoolean("available", metric.Available);
                WriteNullable(json, "unavailableReason", metric.UnavailableReason);
                WriteNullable(json, "numerator", metric.Numerator);
                WriteNullable(json, "denominator", metric.Denominator);
                if (metric.Value is { } value)
                {
                    json.WriteNumber("value", value);
                }
                else
                {
                    json.WriteNull("value");
                }

                json.WriteString("unit", metric.Unit);
                json.WriteBoolean("truncated", metric.Truncated);
                json.WriteEndObject();
            }

            json.WriteEndArray();
            json.WriteEndObject();
        }

        return stream.ToArray();
    }

    private static void WriteNullable(Utf8JsonWriter json, string name, string? value)
    {
        if (value is null)
        {
            json.WriteNull(name);
        }
        else
        {
            json.WriteString(name, value);
        }
    }

    private static void WriteNullable(Utf8JsonWriter json, string name, long? value)
    {
        if (value is { } number)
        {
            json.WriteNumber(name, number);
        }
        else
        {
            json.WriteNull(name);
        }
    }

    /// <summary>Reads the optional window. False for anything that is not an empty body or an object with ISO-8601 string fields.</summary>
    private static bool TryReadWindow(byte[] bytes, out DateTimeOffset? from, out DateTimeOffset? until)
    {
        from = null;
        until = null;
        if (bytes.Length == 0)
        {
            return true;
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(bytes);
        }
        catch (JsonException)
        {
            return false;
        }

        using (document)
        {
            var root = document.RootElement;
            return root.ValueKind == JsonValueKind.Object
                && TryReadInstant(root, "fromUtc", out from)
                && TryReadInstant(root, "untilUtc", out until);
        }
    }

    private static bool TryReadInstant(JsonElement root, string name, out DateTimeOffset? value)
    {
        value = null;
        if (!root.TryGetProperty(name, out var element) || element.ValueKind == JsonValueKind.Null)
        {
            return true;
        }

        if (element.ValueKind != JsonValueKind.String
            || !DateTimeOffset.TryParse(element.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var parsed))
        {
            return false;
        }

        value = parsed;
        return true;
    }

    private static async Task<byte[]?> ReadBodyAsync(HttpRequest request, CancellationToken ct)
    {
        if (request.ContentLength is > _maxBodyBytes)
        {
            return null;
        }

        using var buffer = new MemoryStream();
        var chunk = new byte[1024];
        int read;
        while ((read = await request.Body.ReadAsync(chunk, ct)) > 0)
        {
            buffer.Write(chunk, 0, read);
            if (buffer.Length > _maxBodyBytes)
            {
                return null;
            }
        }

        return buffer.ToArray();
    }

    private static IResult BadRequest() =>
        Results.Text("""{"error":"bad_request"}""", "application/json", statusCode: StatusCodes.Status400BadRequest);
}
