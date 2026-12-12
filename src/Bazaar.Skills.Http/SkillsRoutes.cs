using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Bazaar.Approvals;
using Bazaar.Server.Wire.Connection;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Skills.Http;

/// <summary>One skill version as the owner's client reads it. No skill text.</summary>
public sealed record SkillVersionDto(string Name, string Digest, string State, string Source, string? Description, long SizeBytes, string? ApprovedBy);

/// <summary>Body of the register route.</summary>
public sealed record SkillRegisterRequestDto(string? Source);

/// <summary>The owner-signed approval as the owner's device sends it (hex and base64 text).</summary>
public sealed record SkillApprovalDto(
    string Action, Guid ApprovalId, string ArgsHashHex, Guid HumanId, string DeviceId, long IssuedAtUnixMs, long ExpiresAtUnixMs, string NonceHex, string SignatureBase64);

/// <summary>Result of a register call.</summary>
public sealed record SkillRegisterResponseDto(string Outcome, string? Digest, string? Reason);

internal sealed record SkillErrorDto(string Error);

/// <summary>Source-generated JSON for the routes.</summary>
[JsonSerializable(typeof(SkillVersionDto[]))]
[JsonSerializable(typeof(SkillRegisterRequestDto))]
[JsonSerializable(typeof(SkillApprovalDto))]
[JsonSerializable(typeof(SkillRegisterResponseDto))]
[JsonSerializable(typeof(SkillErrorDto))]
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
internal sealed partial class SkillsRoutesJson : JsonSerializerContext;

/// <summary>
/// The owner-only Skills routes (docs/design/99-skills-module.md section 3.7, PROPOSED). The caller must be the owner principal; the approve route also
/// needs an owner signature over the exact name and digest, so a bearer token alone approves nothing. There is no route an agent can call.
/// <list type="bullet">
/// <item><c>GET /skills</c>: every version with state and digest (no skill text).</item>
/// <item><c>POST /skills/{name}/register</c>: reads the Vault folder and records its digest in quarantine. Body <c>{"source":"external|owner|agent"}</c>, default external.</item>
/// <item><c>POST /skills/{name}/versions/{digest}/review</c>, <c>/approve</c> (signed), <c>/revoke</c>: 204, 404 unknown, 409 wrong state, 403 refused.</item>
/// <item><c>PUT</c> and <c>DELETE /skills/{name}/grants/{agentId}</c>: 204.</item>
/// </list>
/// </summary>
public static class SkillsRoutes
{
    private const int _maxBodyBytes = 4 * 1024;

    /// <summary>Maps the routes. <paramref name="guard"/> authenticates and passes the caller, as in the other module route mappers.</summary>
    public static IEndpointRouteBuilder MapBazaarSkills(
        this IEndpointRouteBuilder app, Func<HttpContext, Func<HttpContext, PrincipalRef, Task<IResult>>, Task<IResult>> guard)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(guard);
        app.MapGet("/skills", (Func<HttpContext, Task<IResult>>)(http => guard(http, ListAsync)));
        app.MapPost("/skills/{name}/register", (Func<HttpContext, Task<IResult>>)(http => guard(http, RegisterAsync)));
        app.MapPost("/skills/{name}/versions/{digest}/review", (Func<HttpContext, Task<IResult>>)(http => guard(http, ReviewAsync)));
        app.MapPost("/skills/{name}/versions/{digest}/approve", (Func<HttpContext, Task<IResult>>)(http => guard(http, ApproveAsync)));
        app.MapPost("/skills/{name}/versions/{digest}/revoke", (Func<HttpContext, Task<IResult>>)(http => guard(http, RevokeAsync)));
        app.MapPut("/skills/{name}/grants/{agentId}", (Func<HttpContext, Task<IResult>>)(http => guard(http, GrantAsync)));
        app.MapDelete("/skills/{name}/grants/{agentId}", (Func<HttpContext, Task<IResult>>)(http => guard(http, UngrantAsync)));
        return app;
    }

    private static bool IsOwner(PrincipalRef principal) => string.Equals(principal.Kind, "owner", StringComparison.Ordinal);

    private static (SkillService? Service, ISkillStore? Store) Services(HttpContext http) =>
        (http.RequestServices.GetService<SkillService>(), http.RequestServices.GetService<ISkillStore>());

    internal static async Task<IResult> ListAsync(HttpContext http, PrincipalRef principal)
    {
        if (!IsOwner(principal))
        {
            return Error(StatusCodes.Status403Forbidden, "forbidden");
        }

        if (Services(http).Store is not { } store)
        {
            return Error(StatusCodes.Status503ServiceUnavailable, "unavailable");
        }

        var list = (await store.ListAsync(null, http.RequestAborted).ConfigureAwait(false))
            .Select(v => new SkillVersionDto(v.Name, v.Digest, v.State.ToString().ToLowerInvariant(), v.SourceTrust.ToString().ToLowerInvariant(), v.Description, v.SizeBytes, v.ApprovedBy))
            .ToArray();
        return Results.Json(list, SkillsRoutesJson.Default.SkillVersionDtoArray);
    }

    internal static async Task<IResult> RegisterAsync(HttpContext http, PrincipalRef principal)
    {
        if (!IsOwner(principal))
        {
            return Error(StatusCodes.Status403Forbidden, "forbidden");
        }

        if (Services(http).Service is not { } service)
        {
            return Error(StatusCodes.Status503ServiceUnavailable, "unavailable");
        }

        var trust = SkillSourceTrust.External;
        if (http.Request.ContentLength is > 0)
        {
            var body = await ReadAsync(http, SkillsRoutesJson.Default.SkillRegisterRequestDto).ConfigureAwait(false);
            if (body is null)
            {
                return Error(StatusCodes.Status400BadRequest, "bad_request");
            }

            SkillSourceTrust? parsed = body.Source switch
            {
                null or "external" => SkillSourceTrust.External,
                "owner" => SkillSourceTrust.Owner,
                "agent" => SkillSourceTrust.Agent,
                _ => null,
            };
            if (parsed is null)
            {
                return Error(StatusCodes.Status400BadRequest, "bad_request");
            }

            trust = parsed.Value;
        }

        SkillRegisterResult result;
        try
        {
            result = await service.RegisterAsync((string)http.Request.RouteValues["name"]!, trust, principal.Id.ToString("D"), http.RequestAborted).ConfigureAwait(false);
        }
        catch (Bazaar.Degradation.PartUnavailableException)
        {
            return Error(StatusCodes.Status503ServiceUnavailable, "unavailable");
        }

        var response = new SkillRegisterResponseDto(result.Outcome.ToString(), result.Digest, result.Reason);
        return result.Outcome switch
        {
            SkillRegisterOutcome.Added or SkillRegisterOutcome.Unchanged => Results.Json(response, SkillsRoutesJson.Default.SkillRegisterResponseDto),
            SkillRegisterOutcome.NotFound => Error(StatusCodes.Status404NotFound, "not_found"),
            SkillRegisterOutcome.Disabled => Error(StatusCodes.Status503ServiceUnavailable, "unavailable"),
            _ => Error(StatusCodes.Status400BadRequest, "bad_request"),
        };
    }

    internal static async Task<IResult> ReviewAsync(HttpContext http, PrincipalRef principal) =>
        await Simple(http, principal, (s, name, digest, ct) => s.ReviewAsync(name, digest, principal.Id.ToString("D"), ct)).ConfigureAwait(false);

    internal static async Task<IResult> RevokeAsync(HttpContext http, PrincipalRef principal) =>
        await Simple(http, principal, (s, name, digest, ct) => s.RevokeAsync(name, digest, principal.Id.ToString("D"), ct)).ConfigureAwait(false);

    internal static async Task<IResult> ApproveAsync(HttpContext http, PrincipalRef principal)
    {
        var dto = await ReadAsync(http, SkillsRoutesJson.Default.SkillApprovalDto).ConfigureAwait(false);
        if (dto is null || !TryBuild(dto, out var payload, out var signature))
        {
            return Error(StatusCodes.Status400BadRequest, "bad_request");
        }

        // The signature must come from the signed-in owner.
        if (payload.HumanId != principal.Id)
        {
            return Error(StatusCodes.Status403Forbidden, "forbidden");
        }

        return await Simple(http, principal, (s, name, digest, ct) => s.ApproveAsync(name, digest, payload, signature, ct)).ConfigureAwait(false);
    }

    private static async Task<IResult> Simple(
        HttpContext http, PrincipalRef principal, Func<SkillService, string, string, CancellationToken, Task<SkillActionOutcome>> run)
    {
        if (!IsOwner(principal))
        {
            return Error(StatusCodes.Status403Forbidden, "forbidden");
        }

        if (Services(http).Service is not { } service)
        {
            return Error(StatusCodes.Status503ServiceUnavailable, "unavailable");
        }

        var name = (string)http.Request.RouteValues["name"]!;
        var digest = (string)http.Request.RouteValues["digest"]!;
        if (!SkillDigest.IsValidName(name) || digest.Length != 64)
        {
            return Error(StatusCodes.Status400BadRequest, "bad_request");
        }

        try
        {
            return await run(service, name, digest, http.RequestAborted).ConfigureAwait(false) switch
            {
                SkillActionOutcome.Done => Results.NoContent(),
                SkillActionOutcome.NotFound => Error(StatusCodes.Status404NotFound, "not_found"),
                SkillActionOutcome.WrongState => Error(StatusCodes.Status409Conflict, "wrong_state"),
                SkillActionOutcome.PayloadMismatch => Error(StatusCodes.Status400BadRequest, "bad_request"),
                SkillActionOutcome.AgentAuthoredNotAllowed => Error(StatusCodes.Status403Forbidden, "agent_authored_not_allowed"),
                _ => Error(StatusCodes.Status403Forbidden, "not_approved"),
            };
        }
        catch (Bazaar.Degradation.PartUnavailableException)
        {
            return Error(StatusCodes.Status503ServiceUnavailable, "unavailable");
        }
        catch (ArgumentException)
        {
            // The payload has a field the signed layout does not allow, so nothing was verified.
            return Error(StatusCodes.Status400BadRequest, "bad_request");
        }
    }

    internal static Task<IResult> GrantAsync(HttpContext http, PrincipalRef principal) => GrantCoreAsync(http, principal, grant: true);

    internal static Task<IResult> UngrantAsync(HttpContext http, PrincipalRef principal) => GrantCoreAsync(http, principal, grant: false);

    private static async Task<IResult> GrantCoreAsync(HttpContext http, PrincipalRef principal, bool grant)
    {
        if (!IsOwner(principal))
        {
            return Error(StatusCodes.Status403Forbidden, "forbidden");
        }

        if (Services(http).Service is not { } service)
        {
            return Error(StatusCodes.Status503ServiceUnavailable, "unavailable");
        }

        var name = (string)http.Request.RouteValues["name"]!;
        if (!SkillDigest.IsValidName(name) || !Guid.TryParse((string?)http.Request.RouteValues["agentId"], out var agent))
        {
            return Error(StatusCodes.Status400BadRequest, "bad_request");
        }

        try
        {
            await (grant
                ? service.GrantAsync(agent, name, principal.Id.ToString("D"), http.RequestAborted)
                : service.UngrantAsync(agent, name, principal.Id.ToString("D"), http.RequestAborted)).ConfigureAwait(false);
            return Results.NoContent();
        }
        catch (Bazaar.Degradation.PartUnavailableException)
        {
            return Error(StatusCodes.Status503ServiceUnavailable, "unavailable");
        }
    }

    private static async Task<T?> ReadAsync<T>(HttpContext http, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> info)
        where T : class
    {
        var buffer = new byte[_maxBodyBytes + 1];
        var read = 0;
        int n;
        while (read < buffer.Length && (n = await http.Request.Body.ReadAsync(buffer.AsMemory(read), http.RequestAborted).ConfigureAwait(false)) > 0)
        {
            read += n;
        }

        if (read is 0 or > _maxBodyBytes)
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize(buffer.AsSpan(0, read), info);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static bool TryBuild(SkillApprovalDto dto, out OwnerPayload payload, out byte[] signature)
    {
        payload = null!;
        signature = [];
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
                dto.Action, dto.ApprovalId, hash, null, dto.HumanId, dto.DeviceId,
                DateTimeOffset.FromUnixTimeMilliseconds(dto.IssuedAtUnixMs), DateTimeOffset.FromUnixTimeMilliseconds(dto.ExpiresAtUnixMs), nonce);
            return true;
        }
        catch (Exception ex) when (ex is FormatException or ArgumentOutOfRangeException)
        {
            return false;
        }
    }

    private static IResult Error(int status, string code) => Results.Json(new SkillErrorDto(code), SkillsRoutesJson.Default.SkillErrorDto, statusCode: status);
}
