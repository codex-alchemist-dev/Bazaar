using System.Text.Json;
using System.Text.Json.Serialization;
using Bazaar.Approvals;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.PsychWard.Http;

/// <summary>The owner-signed ward action as the owner's device sends it (hex and base64 text).</summary>
public sealed record WardOwnerActionDto(
    string Action,
    Guid ApprovalId,
    string ArgsHashHex,
    Guid HumanId,
    string DeviceId,
    long IssuedAtUnixMs,
    long ExpiresAtUnixMs,
    string NonceHex,
    string SignatureBase64);

internal sealed record WardErrorBody(string Error, string? Reason = null);

[JsonSerializable(typeof(WardOwnerActionDto))]
[JsonSerializable(typeof(WardErrorBody))]
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
internal sealed partial class WardRoutesJson : JsonSerializerContext;

/// <summary>
/// Owner admit and discharge routes (docs/design/26-fun-systems.md section 1; routes PROPOSED). The host passes the HTTP surface guard
/// as <c>guard</c>. Both POSTs also need an owner signature over the action and agent (<see cref="WardOwnerActions"/>), so a bearer
/// token alone changes nothing.
/// <list type="bullet">
/// <item><c>POST /ward/agents/{agentId}/admit</c>: 204 admitted; 400 bad input; 403 signature refused (no detail); 409 the ward refused (body names why).</item>
/// <item><c>POST /ward/agents/{agentId}/discharge</c>: 204 discharged; same errors.</item>
/// </list>
/// </summary>
public static class WardOwnerRoutes
{
    private const int _maxBodyBytes = 4 * 1024;

    /// <summary>Maps both routes.</summary>
    public static IEndpointRouteBuilder MapBazaarWardOwnerRoutes(this IEndpointRouteBuilder app, Func<RouteHandlerBuilder, RouteHandlerBuilder> guard)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(guard);
        guard(app.MapPost("/ward/agents/{agentId}/admit", (Func<string, HttpContext, Task<IResult>>)AdmitAsync));
        guard(app.MapPost("/ward/agents/{agentId}/discharge", (Func<string, HttpContext, Task<IResult>>)DischargeAsync));
        return app;
    }

    internal static Task<IResult> AdmitAsync(string agentId, HttpContext http) => HandleAsync(agentId, http, admit: true);

    internal static Task<IResult> DischargeAsync(string agentId, HttpContext http) => HandleAsync(agentId, http, admit: false);

    private static async Task<IResult> HandleAsync(string agentId, HttpContext http, bool admit)
    {
        var actions = http.RequestServices.GetService<WardOwnerActions>();
        if (actions is null)
        {
            return Error(StatusCodes.Status503ServiceUnavailable, "unavailable");
        }

        if (!Guid.TryParse(agentId, out var agent))
        {
            return Error(StatusCodes.Status400BadRequest, "bad_request");
        }

        var buffer = new byte[_maxBodyBytes + 1];
        var read = 0;
        int n;
        while (read < buffer.Length && (n = await http.Request.Body.ReadAsync(buffer.AsMemory(read), http.RequestAborted).ConfigureAwait(false)) > 0)
        {
            read += n;
        }

        if (read is 0 or > _maxBodyBytes)
        {
            return Error(StatusCodes.Status400BadRequest, "bad_request");
        }

        WardOwnerActionDto? dto;
        try
        {
            dto = JsonSerializer.Deserialize(buffer.AsSpan(0, read), WardRoutesJson.Default.WardOwnerActionDto);
        }
        catch (JsonException)
        {
            return Error(StatusCodes.Status400BadRequest, "bad_request");
        }

        if (dto is null || !TryBuild(dto, out var payload, out var signature))
        {
            return Error(StatusCodes.Status400BadRequest, "bad_request");
        }

        try
        {
            var outcome = admit
                ? await actions.AdmitAsync(agent, payload, signature, http.RequestAborted).ConfigureAwait(false)
                : await actions.DischargeAsync(agent, payload, signature, http.RequestAborted).ConfigureAwait(false);
            return outcome.Result switch
            {
                WardOwnerActionResult.Done => Results.NoContent(),
                WardOwnerActionResult.PayloadMismatch => Error(StatusCodes.Status400BadRequest, "bad_request"),
                WardOwnerActionResult.Refused => Error(StatusCodes.Status409Conflict, "ward_refused", outcome.Reason),
                _ => Error(StatusCodes.Status403Forbidden, "not_approved"),
            };
        }
        catch (ArgumentException)
        {
            return Error(StatusCodes.Status400BadRequest, "bad_request");
        }
    }

    private static bool TryBuild(WardOwnerActionDto dto, out OwnerPayload payload, out byte[] signature)
    {
        payload = null!;
        signature = [];
        if (string.IsNullOrEmpty(dto.ArgsHashHex) || string.IsNullOrEmpty(dto.NonceHex) || string.IsNullOrEmpty(dto.SignatureBase64))
        {
            return false;
        }

        try
        {
            var hash = Convert.FromHexString(dto.ArgsHashHex);
            var nonce = Convert.FromHexString(dto.NonceHex);
            signature = Convert.FromBase64String(dto.SignatureBase64);
            if (nonce.Length != OwnerSignedPayload.NonceLength || signature.Length is 0 or > 128 || string.IsNullOrEmpty(dto.Action) || string.IsNullOrEmpty(dto.DeviceId))
            {
                return false;
            }

            payload = new OwnerPayload(
                dto.Action,
                dto.ApprovalId,
                hash,
                null,
                dto.HumanId,
                dto.DeviceId,
                DateTimeOffset.FromUnixTimeMilliseconds(dto.IssuedAtUnixMs),
                DateTimeOffset.FromUnixTimeMilliseconds(dto.ExpiresAtUnixMs),
                nonce);
            return true;
        }
        catch (Exception ex) when (ex is FormatException or ArgumentOutOfRangeException)
        {
            return false;
        }
    }

    private static IResult Error(int status, string code, string? reason = null) =>
        Results.Json(new WardErrorBody(code, reason), WardRoutesJson.Default.WardErrorBody, statusCode: status);
}
