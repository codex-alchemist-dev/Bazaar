using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Matching;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Observatory;

/// <summary>
/// Observatory read routes (doc 23, Client views): the dashboard card and the GC cost chip, both <c>POST</c>.
/// <list type="bullet">
/// <item><c>POST /company/observatory</c> with <c>{}</c> (an empty body counts the same) answers the <see cref="ObservatoryCard"/>:
/// <c>{ sections: [{ title, items: [{ label, value }] }], costBasis, costBasisReason }</c>.</item>
/// <item><c>POST /company/observatory/chip</c> with <c>{ "turnId": "..." }</c> answers the <see cref="CostChip"/>:
/// <c>{ turnId, calls, totalTokens, costUsd|null, isEstimate, longPrompt, costBasis, costBasisReason|null }</c>
/// (<c>costBasis</c> is <c>verified</c> or <c>estimate</c>, doc 23 price provenance; <c>isEstimate</c> stays about token counts). An unknown turn answers 404.</item>
/// </list>
/// A body that is not an object, a chip body without a non-blank string <c>turnId</c>, or a body over 4 KB answers 400.
/// </summary>
/// <remarks>
/// The guard runs first, and a non-null guard result is returned as it is: the host passes its guarded HTTP surface check
/// (bearer, rate bucket) here, so this module never references Bazaar.Server. Agent activity is visible to the owner in v1, and the
/// dashboard lists the same agents to every authenticated caller; no DM content is read or sent (doc 23). A cost of unknown
/// price is <c>null</c>, never zero. The JSON is written by hand with <see cref="Utf8JsonWriter"/>, so the module stays AOT-safe.
/// </remarks>
public static class ObservatoryReadRoute
{
    /// <summary>Route path of the dashboard card.</summary>
    public const string CardPath = "/company/observatory";

    /// <summary>Route path of the GC cost chip.</summary>
    public const string ChipPath = "/company/observatory/chip";

    private const int _maxBodyBytes = 4096;

    /// <summary>Maps both routes onto <paramref name="routes"/>. Host composition calls it next to the other HTTP routes.</summary>
    public static IEndpointRouteBuilder MapCompanyObservatory(this IEndpointRouteBuilder routes, Func<HttpContext, ValueTask<IResult?>> guard)
    {
        ArgumentNullException.ThrowIfNull(routes);
        ArgumentNullException.ThrowIfNull(guard);

        // A RequestDelegate with the POST method metadata keeps the routes free of reflection, so the module stays AOT-safe.
        routes.Map(CardPath, Handler(guard, HandleCardAsync)).WithMetadata(new HttpMethodMetadata(["POST"]));
        routes.Map(ChipPath, Handler(guard, HandleChipAsync)).WithMetadata(new HttpMethodMetadata(["POST"]));
        return routes;
    }

    private static RequestDelegate Handler(Func<HttpContext, ValueTask<IResult?>> guard, Func<HttpContext, Task<IResult>> handle) =>
        async http =>
        {
            var refused = await guard(http);
            var result = refused ?? await handle(http);
            await result.ExecuteAsync(http);
        };

    private static async Task<IResult> HandleCardAsync(HttpContext http)
    {
        var bytes = await ReadBodyAsync(http.Request, http.RequestAborted);
        if (bytes is null || !IsEmptyOrObject(bytes))
        {
            return BadRequest();
        }

        var card = await http.RequestServices.GetRequiredService<IObservatoryService>().CardAsync(http.RequestAborted);
        return Results.Bytes(WriteCard(card), "application/json");
    }

    private static async Task<IResult> HandleChipAsync(HttpContext http)
    {
        var bytes = await ReadBodyAsync(http.Request, http.RequestAborted);
        if (bytes is null)
        {
            return BadRequest();
        }

        using var document = TryParseObject(bytes);
        if (document is null || !TryReadTurnId(document.RootElement, out var turnId))
        {
            return BadRequest();
        }

        var chip = await http.RequestServices.GetRequiredService<IObservatoryService>().ChipAsync(turnId, http.RequestAborted);
        if (chip is null)
        {
            return Results.Text("""{"error":"not_found"}""", "application/json", statusCode: StatusCodes.Status404NotFound);
        }

        return Results.Bytes(WriteChip(chip), "application/json");
    }

    private static byte[] WriteCard(ObservatoryCard card)
    {
        using var stream = new MemoryStream();
        using (var json = new Utf8JsonWriter(stream))
        {
            json.WriteStartObject();
            json.WriteStartArray("sections");
            foreach (var section in card.Sections)
            {
                json.WriteStartObject();
                json.WriteString("title", section.Title);
                json.WriteStartArray("items");
                foreach (var item in section.Items)
                {
                    json.WriteStartObject();
                    json.WriteString("label", item.Label);
                    json.WriteString("value", item.Value);
                    json.WriteEndObject();
                }

                json.WriteEndArray();
                json.WriteEndObject();
            }

            json.WriteEndArray();
            WriteBasis(json, card.CostBasis, card.CostBasisReason);
            json.WriteEndObject();
        }

        return stream.ToArray();
    }

    private static void WriteBasis(Utf8JsonWriter json, string basis, string? reason)
    {
        json.WriteString("costBasis", basis);
        if (reason is null)
        {
            json.WriteNull("costBasisReason");
        }
        else
        {
            json.WriteString("costBasisReason", reason);
        }
    }

    private static byte[] WriteChip(CostChip chip)
    {
        using var stream = new MemoryStream();
        using (var json = new Utf8JsonWriter(stream))
        {
            json.WriteStartObject();
            json.WriteString("turnId", chip.TurnId);
            json.WriteNumber("calls", chip.Calls);
            json.WriteNumber("totalTokens", chip.TotalTokens);
            if (chip.CostUsd is { } cost)
            {
                json.WriteNumber("costUsd", cost);
            }
            else
            {
                json.WriteNull("costUsd");
            }

            json.WriteBoolean("isEstimate", chip.IsEstimate);
            json.WriteBoolean("longPrompt", chip.LongPrompt);
            WriteBasis(json, chip.CostBasis, chip.CostBasisReason);
            json.WriteEndObject();
        }

        return stream.ToArray();
    }

    private static bool TryReadTurnId(JsonElement root, out string turnId)
    {
        turnId = string.Empty;
        if (!root.TryGetProperty("turnId", out var element) || element.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        var text = element.GetString();
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        turnId = text;
        return true;
    }

    /// <summary>True for an empty body or a JSON object; anything else is refused.</summary>
    private static bool IsEmptyOrObject(byte[] bytes)
    {
        if (bytes.Length == 0)
        {
            return true;
        }

        using var document = TryParseObject(bytes);
        return document is not null;
    }

    /// <summary>The parsed document when the bytes are one JSON object; null for anything else. The caller disposes it.</summary>
    private static JsonDocument? TryParseObject(byte[] bytes)
    {
        try
        {
            var document = JsonDocument.Parse(bytes);
            if (document.RootElement.ValueKind == JsonValueKind.Object)
            {
                return document;
            }

            document.Dispose();
            return null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>The whole body, or null when it is longer than <see cref="_maxBodyBytes"/>.</summary>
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
