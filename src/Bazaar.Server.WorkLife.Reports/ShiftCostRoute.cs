using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Matching;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.WorkLife.Reports;

/// <summary>
/// <c>POST /company/work-life/shift-cost</c> (doc 09, WP11). The body is <c>{ fromUtc?, untilUtc?, agentIds?, arms? }</c>; an empty body
/// counts as <c>{}</c>. With neither bound the window is the last <c>Bazaar:WorkLifeReports:DefaultWindowDays</c> days. <c>arms</c> is
/// exactly two <c>{ label, agentIds }</c> objects, control first, with no agent in both. A body that is not an object, a bound that is
/// not an ISO 8601 instant with an offset, an empty or inverted or over-long window, a malformed arm or a body over 64 KB answers 400.
/// The answer is the report as JSON. The report says whether costs are <c>verified</c> or an <c>estimate</c> (<c>costBasis</c>, with <c>costBasisReason</c>; doc 23 price provenance).
/// </summary>
/// <remarks>
/// The guard runs first and its refusal is returned as it is. Agent activity is visible to every authenticated surface caller in v1
/// (doc 23 Q2), the same gate as the Observatory routes. The JSON is written by hand so the module stays AOT-safe.
/// </remarks>
public static class ShiftCostRoute
{
    /// <summary>Route path.</summary>
    public const string Path = "/company/work-life/shift-cost";

    private const int _maxBodyBytes = 64 * 1024;
    private const int _maxAgents = 500;

    /// <summary>Maps the route onto <paramref name="routes"/>.</summary>
    public static IEndpointRouteBuilder MapShiftCostReport(this IEndpointRouteBuilder routes, Func<HttpContext, ValueTask<IResult?>> guard)
    {
        ArgumentNullException.ThrowIfNull(routes);
        ArgumentNullException.ThrowIfNull(guard);
        // A RequestDelegate with the POST method metadata keeps the route free of reflection, so the module stays AOT-safe.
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
        var options = http.RequestServices.GetRequiredService<ShiftCostReportOptions>();
        var clock = http.RequestServices.GetRequiredService<TimeProvider>();
        if (bytes is null || !TryParse(bytes, options, clock.GetUtcNow(), out var request))
        {
            return Results.Text("""{"error":"bad_request"}""", "application/json", statusCode: StatusCodes.Status400BadRequest);
        }

        var service = http.RequestServices.GetService<ShiftCostReportService>();
        if (service is null)
        {
            return Results.Text("""{"error":"unavailable"}""", "application/json", statusCode: StatusCodes.Status503ServiceUnavailable);
        }

        var report = await service.BuildAsync(request, http.RequestAborted);
        return Results.Bytes(ShiftCostJson.Write(report), "application/json");
    }

    /// <summary>Parses and checks a body. False for anything the route answers 400 for.</summary>
    internal static bool TryParse(byte[] bytes, ShiftCostReportOptions options, DateTimeOffset now, out ShiftCostRequest request)
    {
        request = null!;
        JsonDocument? document = null;
        try
        {
            if (bytes.Length > 0)
            {
                document = JsonDocument.Parse(bytes);
                if (document.RootElement.ValueKind != JsonValueKind.Object)
                {
                    return false;
                }
            }

            DateTimeOffset? from = null;
            DateTimeOffset? until = null;
            IReadOnlyList<string>? agentIds = null;
            IReadOnlyList<ShiftArmRequest> arms = [];
            if (document is not null)
            {
                var root = document.RootElement;
                if (!TryInstant(root, "fromUtc", out from) || !TryInstant(root, "untilUtc", out until))
                {
                    return false;
                }

                if (root.TryGetProperty("agentIds", out var idsElement) && idsElement.ValueKind != JsonValueKind.Null)
                {
                    if (!TryIds(idsElement, out var ids))
                    {
                        return false;
                    }

                    agentIds = ids;
                }

                if (root.TryGetProperty("arms", out var armsElement) && armsElement.ValueKind != JsonValueKind.Null && !TryArms(armsElement, out arms))
                {
                    return false;
                }
            }

            var windowEnd = until ?? (from is { } f0 && f0 > now ? f0 : now);
            var windowStart = from ?? windowEnd.AddDays(-options.DefaultWindowDays);
            if (windowStart >= windowEnd || windowEnd - windowStart > TimeSpan.FromDays(options.MaxWindowDays))
            {
                return false;
            }

            request = new ShiftCostRequest(windowStart, windowEnd, agentIds, arms);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
        finally
        {
            document?.Dispose();
        }
    }

    private static bool TryInstant(JsonElement root, string name, out DateTimeOffset? value)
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

        value = parsed.ToUniversalTime();
        return true;
    }

    private static bool TryIds(JsonElement element, out IReadOnlyList<string> ids)
    {
        ids = [];
        if (element.ValueKind != JsonValueKind.Array || element.GetArrayLength() > _maxAgents)
        {
            return false;
        }

        var list = new List<string>();
        foreach (var item in element.EnumerateArray())
        {
            var text = item.ValueKind == JsonValueKind.String ? item.GetString() : null;
            if (string.IsNullOrWhiteSpace(text))
            {
                return false;
            }

            list.Add(text.Trim());
        }

        ids = list;
        return true;
    }

    private static bool TryArms(JsonElement element, out IReadOnlyList<ShiftArmRequest> arms)
    {
        arms = [];
        if (element.ValueKind != JsonValueKind.Array || element.GetArrayLength() != 2)
        {
            return false;
        }

        var list = new List<ShiftArmRequest>(2);
        foreach (var item in element.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object
                || !item.TryGetProperty("label", out var label) || label.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(label.GetString())
                || !item.TryGetProperty("agentIds", out var ids) || !TryIds(ids, out var agentIds) || agentIds.Count == 0)
            {
                return false;
            }

            list.Add(new ShiftArmRequest(label.GetString()!.Trim(), agentIds));
        }

        var overlap = list[0].AgentIds.Intersect(list[1].AgentIds, StringComparer.OrdinalIgnoreCase).Any();
        if (overlap)
        {
            return false;
        }

        arms = list;
        return true;
    }

    private static async Task<byte[]?> ReadBodyAsync(HttpRequest request, CancellationToken ct)
    {
        if (request.ContentLength is > _maxBodyBytes)
        {
            return null;
        }

        using var buffer = new MemoryStream();
        var chunk = new byte[4096];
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
}
