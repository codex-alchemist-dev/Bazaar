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

/// <summary>One file of a version for the owner's review view. <c>Text</c> is null for a file that is not valid UTF-8.</summary>
public sealed record SkillFileDto(string Path, long SizeBytes, string Sha256, string? Text);

/// <summary>The files of one version, served only when the Vault files hash to <c>Digest</c> (doc 99 section 3.8, PROPOSED).</summary>
public sealed record SkillFilesDto(string Name, string Digest, string Source, SkillFileDto[] Files);

/// <summary>Source-generated JSON for the routes.</summary>
[JsonSerializable(typeof(SkillVersionDto[]))]
[JsonSerializable(typeof(SkillRegisterRequestDto))]
[JsonSerializable(typeof(SkillApprovalDto))]
[JsonSerializable(typeof(SkillRegisterResponseDto))]
[JsonSerializable(typeof(SkillErrorDto))]
[JsonSerializable(typeof(SkillFilesDto))]
[JsonSerializable(typeof(string[]))]
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
internal sealed partial class SkillsRoutesJson : JsonSerializerContext;

/// <summary>
/// The owner-only Skills routes (docs/design/99-skills-module.md section 3.7, PROPOSED). The caller must be the owner principal; the approve route also
/// needs an owner signature over the exact name and digest, so a bearer token alone approves nothing. There is no route an agent can call.
/// <list type="bullet">
/// <item><c>GET /skills</c>: every version with state and digest (no skill text).</item>
/// <item><c>GET /skills/folders</c>: skill folder names in the Vault (no text). <c>GET /skills/agents/{agentId}/grants</c>: names granted to one agent.</item>
/// <item><c>GET /skills/{name}/versions/{digest}/files</c>: the files for the owner's review view, only when they hash to the digest (409 <c>text_changed</c> otherwise).</item>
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
        app.MapGet("/skills/folders", (Func<HttpContext, Task<IResult>>)(http => guard(http, FoldersAsync)));
        app.MapGet("/skills/agents/{agentId}/grants", (Func<HttpContext, Task<IResult>>)(http => guard(http, AgentGrantsAsync)));
        app.MapGet("/skills/{name}/versions/{digest}/files", (Func<HttpContext, Task<IResult>>)(http => guard(http, FilesAsync)));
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

    internal static async Task<IResult> FoldersAsync(HttpContext http, PrincipalRef principal)
    {
        if (!IsOwner(principal))
        {
            return Error(StatusCodes.Status403Forbidden, "forbidden");
        }

        if (Services(http).Service is not { } service)
        {
            return Error(StatusCodes.Status503ServiceUnavailable, "unavailable");
        }

        var names = await service.ListFolderNamesAsync(http.RequestAborted).ConfigureAwait(false);
        return Results.Json(names.ToArray(), SkillsRoutesJson.Default.StringArray);
    }

    internal static async Task<IResult> AgentGrantsAsync(HttpContext http, PrincipalRef principal)
    {
        if (!IsOwner(principal))
        {
            return Error(StatusCodes.Status403Forbidden, "forbidden");
        }

        if (Services(http).Service is not { } service)
        {
            return Error(StatusCodes.Status503ServiceUnavailable, "unavailable");
        }

        if (!Guid.TryParse((string?)http.Request.RouteValues["agentId"], out var agent))
        {
            return Error(StatusCodes.Status400BadRequest, "bad_request");
        }

        try
        {
            var names = await service.ListGrantsAsync(agent, http.RequestAborted).ConfigureAwait(false);
            return Results.Json(names.ToArray(), SkillsRoutesJson.Default.StringArray);
        }
        catch (Bazaar.Degradation.PartUnavailableException)
        {
            return Error(StatusCodes.Status503ServiceUnavailable, "unavailable");
        }
    }

    internal static async Task<IResult> FilesAsync(HttpContext http, PrincipalRef principal)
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

        SkillFilesResult result;
        try
        {
            result = await service.ReadVersionFilesAsync(name, digest, http.RequestAborted).ConfigureAwait(false);
        }
        catch (Bazaar.Degradation.PartUnavailableException)
        {
            return Error(StatusCodes.Status503ServiceUnavailable, "unavailable");
        }

        return result.Outcome switch
        {
            SkillFilesOutcome.Found => Results.Json(
                new SkillFilesDto(
                    name,
                    result.Version!.Digest,
                    result.Version.SourceTrust.ToString().ToLowerInvariant(),
                    [.. result.Files!.Select(f => new SkillFileDto(f.Path, f.Content.LongLength, Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(f.Content)), Utf8OrNull(f.Content)))]),
                SkillsRoutesJson.Default.SkillFilesDto),
            SkillFilesOutcome.TextChanged => Error(StatusCodes.Status409Conflict, "text_changed"),
            SkillFilesOutcome.TooLarge => Error(StatusCodes.Status409Conflict, "too_large"),
            SkillFilesOutcome.Disabled => Error(StatusCodes.Status503ServiceUnavailable, "unavailable"),
            _ => Error(StatusCodes.Status404NotFound, "not_found"),
        };
    }

    private static readonly System.Text.UTF8Encoding _strictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private static string? Utf8OrNull(byte[] content)
    {
        try
        {
            _ = _strictUtf8.GetString(content);
            return SkillText.Decode(content);
        }
        catch (ArgumentException)
        {
            return null;
        }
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

        // A body may come without a Content-Length (chunked, as System.Net.Http.Json sends it), so the body itself decides: empty means the default.
        var raw = http.Request.ContentLength is 0 ? [] : await ReadBodyAsync(http).ConfigureAwait(false);
        if (raw is null)
        {
            return Error(StatusCodes.Status400BadRequest, "bad_request");
        }

        if (raw.Length > 0)
        {
            var body = Parse(raw, SkillsRoutesJson.Default.SkillRegisterRequestDto);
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
        where T : class =>
        await ReadBodyAsync(http).ConfigureAwait(false) is { Length: > 0 } raw ? Parse(raw, info) : null;

    /// <summary>The body, at most 4 KiB. Empty for no body; null for a body over the limit, which no route accepts.</summary>
    private static async Task<byte[]?> ReadBodyAsync(HttpContext http)
    {
        var buffer = new byte[_maxBodyBytes + 1];
        var read = 0;
        int n;
        while (read < buffer.Length && (n = await http.Request.Body.ReadAsync(buffer.AsMemory(read), http.RequestAborted).ConfigureAwait(false)) > 0)
        {
            read += n;
        }

        return read > _maxBodyBytes ? null : buffer[..read];
    }

    private static T? Parse<T>(byte[] raw, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> info)
        where T : class
    {
        try
        {
            return JsonSerializer.Deserialize(raw, info);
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
