using System.Text.Json;
using Bazaar.Server.Wire.Connection;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.CredentialBroker.Grants;

/// <summary>Paths of the grant routes.</summary>
public static class GrantRouteNames
{
    /// <summary>POST: file an owner approval for one grant.</summary>
    public const string Request = "/credential-broker/grants/request";

    /// <summary>POST: write the grant once its approval verifies.</summary>
    public const string Apply = "/credential-broker/grants/apply";

    /// <summary>POST: retire an agent's grant (audited, no approval).</summary>
    public const string Revoke = "/credential-broker/grants/revoke";
}

/// <summary>
/// The owner-only grant routes (doc 48 section 10, "Grant route", PROPOSED). Only the owner principal may call any of them; an agent, a
/// human member or a module is refused with 403 before anything runs. With no approvals store, owner key registry, grant writer or audit
/// log the service does not resolve and every route answers 503 (degraded, fail closed).
/// </summary>
public static class GrantRoutes
{
    private const int _maxBodyBytes = 16 * 1024;
    private const string _ownerKind = "owner";

    private delegate Task<IResult> OwnerRoute(HttpContext http, GrantApprovalService service, PrincipalRef owner);

    /// <summary>Maps the three routes behind the host's caller guard (authentication, rate bucket), then the owner check.</summary>
    public static IEndpointRouteBuilder MapBazaarCredentialGrantRoutes(
        this IEndpointRouteBuilder routes,
        Func<HttpContext, Func<HttpContext, PrincipalRef, Task<IResult>>, Task<IResult>> guard)
    {
        ArgumentNullException.ThrowIfNull(routes);
        ArgumentNullException.ThrowIfNull(guard);
        routes.MapPost(GrantRouteNames.Request, Route(guard, RequestAsync));
        routes.MapPost(GrantRouteNames.Apply, Route(guard, ApplyAsync));
        routes.MapPost(GrantRouteNames.Revoke, Route(guard, RevokeAsync));
        return routes;
    }

    private static RequestDelegate Route(Func<HttpContext, Func<HttpContext, PrincipalRef, Task<IResult>>, Task<IResult>> guard, OwnerRoute run) =>
        async http => await (await guard(http, (h, principal) =>
            string.Equals(principal.Kind, _ownerKind, StringComparison.Ordinal)
                ? WithServiceAsync(h, principal, run)
                : Task.FromResult(Error(StatusCodes.Status403Forbidden, "forbidden"))).ConfigureAwait(false)).ExecuteAsync(http).ConfigureAwait(false);

    private static async Task<IResult> WithServiceAsync(HttpContext http, PrincipalRef owner, OwnerRoute run)
    {
        var service = Resolve(http.RequestServices);
        return service is null ? Error(StatusCodes.Status503ServiceUnavailable, "degraded") : await run(http, service, owner).ConfigureAwait(false);
    }

    /// <summary>The service, or null when any of its seams is not registered.</summary>
    internal static GrantApprovalService? Resolve(IServiceProvider services)
    {
        try
        {
            return services.GetService<GrantApprovalService>();
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    private static async Task<IResult> RequestAsync(HttpContext http, GrantApprovalService service, PrincipalRef owner)
    {
        var request = (await ReadAsync(http, GrantJsonContext.Default.GrantRequestDto).ConfigureAwait(false))?.ToRequest();
        if (request is null)
        {
            return Error(StatusCodes.Status400BadRequest, "bad_request");
        }

        var result = await service.RequestAsync(request, http.RequestAborted).ConfigureAwait(false);
        return result.Outcome switch
        {
            GrantRequestOutcome.Filed => Results.Json(
                new GrantRequestedDto(result.ApprovalId!.Value, result.ExpiresAt!.Value), GrantJsonContext.Default.GrantRequestedDto, statusCode: StatusCodes.Status202Accepted),
            GrantRequestOutcome.Invalid => Error(StatusCodes.Status400BadRequest, "invalid_grant", result.Detail),
            GrantRequestOutcome.DetailUnsupported => Error(StatusCodes.Status422UnprocessableEntity, "detail_unsupported", result.Detail),
            _ => Error(StatusCodes.Status429TooManyRequests, "not_filed", result.Detail),
        };
    }

    private static async Task<IResult> ApplyAsync(HttpContext http, GrantApprovalService service, PrincipalRef owner)
    {
        var dto = await ReadAsync(http, GrantJsonContext.Default.ApplyGrantDto).ConfigureAwait(false);
        var request = dto?.Grant?.ToRequest();
        if (dto is null || request is null)
        {
            return Error(StatusCodes.Status400BadRequest, "bad_request");
        }

        try
        {
            return await service.ApplyAsync(dto.ApprovalId, request, http.RequestAborted).ConfigureAwait(false) switch
            {
                GrantApplyOutcome.Granted => Results.StatusCode(StatusCodes.Status204NoContent),
                GrantApplyOutcome.Invalid => Error(StatusCodes.Status400BadRequest, "invalid_grant"),
                GrantApplyOutcome.DetailUnsupported => Error(StatusCodes.Status422UnprocessableEntity, "detail_unsupported"),
                GrantApplyOutcome.NotFound => Error(StatusCodes.Status404NotFound, "approval_not_found"),
                GrantApplyOutcome.Expired => Error(StatusCodes.Status410Gone, "approval_expired"),
                GrantApplyOutcome.AlreadyUsed => Error(StatusCodes.Status409Conflict, "approval_used"),
                GrantApplyOutcome.ArgumentsMismatch => Error(StatusCodes.Status403Forbidden, "arguments_mismatch"),
                GrantApplyOutcome.SignatureInvalid => Error(StatusCodes.Status403Forbidden, "signature_invalid"),
                _ => Error(StatusCodes.Status403Forbidden, "not_approved"),
            };
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // The approval may already be consumed; the owner files a new request. No exception text is returned.
            return Error(StatusCodes.Status503ServiceUnavailable, "grant_write_failed");
        }
    }

    private static async Task<IResult> RevokeAsync(HttpContext http, GrantApprovalService service, PrincipalRef owner)
    {
        var dto = await ReadAsync(http, GrantJsonContext.Default.RevokeGrantDto).ConfigureAwait(false);
        if (dto is null || string.IsNullOrWhiteSpace(dto.AgentId) || string.IsNullOrWhiteSpace(dto.Service)
            || dto.AgentId.Length > GrantRequest.MaxIdentifierLength || dto.Service.Length > GrantRequest.MaxIdentifierLength)
        {
            return Error(StatusCodes.Status400BadRequest, "bad_request");
        }

        try
        {
            return await service.RevokeAsync(dto.AgentId, dto.Service, owner.Id, http.RequestAborted).ConfigureAwait(false)
                ? Results.StatusCode(StatusCodes.Status204NoContent)
                : Error(StatusCodes.Status404NotFound, "no_active_grant");
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return Error(StatusCodes.Status503ServiceUnavailable, "revoke_failed");
        }
    }

    private static async Task<T?> ReadAsync<T>(HttpContext http, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> info)
        where T : class
    {
        try
        {
            if (http.Request.ContentLength is > _maxBodyBytes)
            {
                return null;
            }

            using var limited = new MemoryStream();
            var buffer = new byte[4096];
            int read;
            while ((read = await http.Request.Body.ReadAsync(buffer, http.RequestAborted).ConfigureAwait(false)) > 0)
            {
                if (limited.Length + read > _maxBodyBytes)
                {
                    return null;
                }

                limited.Write(buffer, 0, read);
            }

            limited.Position = 0;
            return await JsonSerializer.DeserializeAsync(limited, info, http.RequestAborted).ConfigureAwait(false);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static IResult Error(int status, string code, string? detail = null) =>
        Results.Json(new GrantErrorDto(code, detail), GrantJsonContext.Default.GrantErrorDto, statusCode: status);
}
