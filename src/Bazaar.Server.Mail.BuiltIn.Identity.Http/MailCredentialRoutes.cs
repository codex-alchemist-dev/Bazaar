using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Bazaar.Server.Wire.Connection;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Mail.BuiltIn.Identity.Http;

/// <summary>The issue request. <c>LifetimeSeconds</c> null uses the configured default.</summary>
public sealed record IssueCredentialRequest(string Mailbox, string Label, long? LifetimeSeconds);

/// <summary>The issue response: the only place a secret is ever returned, once. <c>IdPrefix</c> is the non-secret name (first eight hex digits of the id).</summary>
public sealed record IssuedCredentialDto(Guid CredentialId, string IdPrefix, string Secret);

/// <summary>One active credential in a listing: metadata only, never a secret or a hash.</summary>
public sealed record CredentialSummaryDto(Guid CredentialId, string IdPrefix, string Label, DateTimeOffset CreatedAt, DateTimeOffset? ExpiresAt, bool Revoked);

/// <summary>An error body: a short code, plus a fixed reason for a refusal.</summary>
public sealed record CredentialErrorDto(string Error, string? Reason = null);

[JsonSerializable(typeof(IssueCredentialRequest))]
[JsonSerializable(typeof(IssuedCredentialDto))]
[JsonSerializable(typeof(CredentialSummaryDto[]))]
[JsonSerializable(typeof(CredentialErrorDto))]
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
internal sealed partial class MailCredentialJson : JsonSerializerContext;

/// <summary>
/// Owner-only mailbox credential routes for the built-in mail server (docs/design/22 WP9; PROPOSED, 2026-11-30). The host passes
/// <c>HttpSurfaceEndpoints.Guarded</c> (TLS rule, bearer check, rate bucket), which answers 401 without a valid bearer and runs the
/// route with the signed-in principal; only the owner passes, any other principal gets 403. The routes call
/// <see cref="IMailboxCredentialService"/> as <see cref="MailboxCredentialCaller.Owner"/> (which audits issue and revoke); mailbox-owner
/// self-service is not exposed here. Without the service every route answers 503.
/// <list type="bullet">
/// <item><c>POST /mail/builtin/credentials</c>: 201 with the secret (once, <c>Cache-Control: no-store</c>); 400 bad input; 422 refused (invalid mailbox or
/// label, or the mailbox is at its active-credential cap); 503 unavailable.</item>
/// <item><c>GET /mail/builtin/credentials?mailbox=</c>: 200 active credentials, metadata only.</item>
/// <item><c>DELETE /mail/builtin/credentials/{id}</c>: 204; 404 when unknown or already revoked.</item>
/// </list>
/// </summary>
public static class MailCredentialRoutes
{
    /// <summary>The collection path.</summary>
    public const string Path = "/mail/builtin/credentials";

    /// <summary>The single-credential path.</summary>
    public const string ItemPath = "/mail/builtin/credentials/{id}";

    /// <summary>Largest accepted issue body, in bytes.</summary>
    public const int MaxBodyBytes = 4 * 1024;

    private const string _ownerKind = "owner";

    /// <summary>Maps the three routes behind the host guard.</summary>
    public static IEndpointRouteBuilder MapBazaarMailCredentialRoutes(
        this IEndpointRouteBuilder routes,
        Func<HttpContext, Func<HttpContext, PrincipalRef, Task<IResult>>, Task<IResult>> guard)
    {
        ArgumentNullException.ThrowIfNull(routes);
        ArgumentNullException.ThrowIfNull(guard);
        routes.MapPost(Path, http => OwnerOnlyAsync(http, guard, IssueAsync));
        routes.MapGet(Path, http => OwnerOnlyAsync(http, guard, ListAsync));
        routes.MapDelete(ItemPath, http => OwnerOnlyAsync(http, guard, RevokeAsync));
        return routes;
    }

    private static async Task OwnerOnlyAsync(
        HttpContext http, Func<HttpContext, Func<HttpContext, PrincipalRef, Task<IResult>>, Task<IResult>> guard, Func<HttpContext, Task<IResult>> run)
    {
        var result = await guard(http, (h, principal) =>
            string.Equals(principal.Kind, _ownerKind, StringComparison.Ordinal)
                ? run(h)
                : Task.FromResult(Results.StatusCode(StatusCodes.Status403Forbidden))).ConfigureAwait(false);
        await result.ExecuteAsync(http).ConfigureAwait(false);
    }

    private static async Task<IResult> IssueAsync(HttpContext http)
    {
        if (http.RequestServices.GetService<IMailboxCredentialService>() is not { } service)
        {
            return Error(StatusCodes.Status503ServiceUnavailable, "unavailable");
        }

        IssueCredentialRequest? request;
        try
        {
            var buffer = new byte[MaxBodyBytes + 1];
            var read = 0;
            int n;
            while (read < buffer.Length && (n = await http.Request.Body.ReadAsync(buffer.AsMemory(read), http.RequestAborted).ConfigureAwait(false)) > 0)
            {
                read += n;
            }

            if (read is 0 or > MaxBodyBytes)
            {
                return Error(StatusCodes.Status400BadRequest, "bad_request");
            }

            request = JsonSerializer.Deserialize(buffer.AsSpan(0, read), MailCredentialJson.Default.IssueCredentialRequest);
        }
        catch (JsonException)
        {
            return Error(StatusCodes.Status400BadRequest, "bad_request");
        }

        if (request is null || request.Label is null || !TryParseMailbox(request.Mailbox, out var mailbox)
            || request.LifetimeSeconds is <= 0 or > 315_360_000)
        {
            return Error(StatusCodes.Status400BadRequest, "bad_request");
        }

        try
        {
            var lifetime = request.LifetimeSeconds is { } s ? TimeSpan.FromSeconds(s) : (TimeSpan?)null;
            var issue = await service.IssueAsync(MailboxCredentialCaller.Owner, mailbox, request.Label, lifetime, http.RequestAborted).ConfigureAwait(false);
            // The secret leaves the server only here, and no cache or proxy may keep it.
            http.Response.Headers.CacheControl = "no-store";
            http.Response.Headers.Pragma = "no-cache";
            return Results.Json(
                new IssuedCredentialDto(issue.CredentialId, Prefix(issue.CredentialId), issue.Secret),
                MailCredentialJson.Default.IssuedCredentialDto,
                statusCode: StatusCodes.Status201Created);
        }
        catch (MailboxCredentialRefusedException ex)
        {
            return Refused(ex);
        }
        catch (MailboxAuthenticatorUnavailableException)
        {
            return Error(StatusCodes.Status503ServiceUnavailable, "unavailable");
        }
    }

    private static async Task<IResult> ListAsync(HttpContext http)
    {
        if (http.RequestServices.GetService<IMailboxCredentialService>() is not { } service)
        {
            return Error(StatusCodes.Status503ServiceUnavailable, "unavailable");
        }

        if (!TryParseMailbox(http.Request.Query["mailbox"].ToString(), out var mailbox))
        {
            return Error(StatusCodes.Status400BadRequest, "bad_request");
        }

        try
        {
            var rows = await service.ListAsync(MailboxCredentialCaller.Owner, mailbox, http.RequestAborted).ConfigureAwait(false);
            // The service lists active credentials only, so none is revoked here.
            var dtos = rows.Select(r => new CredentialSummaryDto(r.CredentialId, Prefix(r.CredentialId), r.Label, r.CreatedAt, r.ExpiresAt, false)).ToArray();
            http.Response.Headers.CacheControl = "no-store";
            return Results.Json(dtos, MailCredentialJson.Default.CredentialSummaryDtoArray);
        }
        catch (MailboxCredentialRefusedException ex)
        {
            return Refused(ex);
        }
        catch (MailboxAuthenticatorUnavailableException)
        {
            return Error(StatusCodes.Status503ServiceUnavailable, "unavailable");
        }
    }

    private static async Task<IResult> RevokeAsync(HttpContext http)
    {
        if (http.RequestServices.GetService<IMailboxCredentialService>() is not { } service)
        {
            return Error(StatusCodes.Status503ServiceUnavailable, "unavailable");
        }

        if (!Guid.TryParse(http.Request.RouteValues["id"] as string, out var id))
        {
            return Error(StatusCodes.Status400BadRequest, "bad_request");
        }

        try
        {
            return await service.RevokeAsync(MailboxCredentialCaller.Owner, id, http.RequestAborted).ConfigureAwait(false)
                ? Results.NoContent()
                : Error(StatusCodes.Status404NotFound, "not_found");
        }
        catch (MailboxAuthenticatorUnavailableException)
        {
            return Error(StatusCodes.Status503ServiceUnavailable, "unavailable");
        }
    }

    // The service's refusal messages are fixed text (no secret, no mailbox), so they are safe to return.
    private static IResult Refused(MailboxCredentialRefusedException ex) =>
        Results.Json(new CredentialErrorDto("refused", ex.Message), MailCredentialJson.Default.CredentialErrorDto, statusCode: StatusCodes.Status422UnprocessableEntity);

    private static string Prefix(Guid id) => id.ToString("N", CultureInfo.InvariantCulture)[..8];

    private static bool TryParseMailbox(string? address, out MailboxRef mailbox)
    {
        mailbox = default;
        if (string.IsNullOrWhiteSpace(address) || address.Length > 320)
        {
            return false;
        }

        var at = address.IndexOf('@', StringComparison.Ordinal);
        if (at <= 0 || at == address.Length - 1 || address.IndexOf('@', at + 1) >= 0)
        {
            return false;
        }

        mailbox = new MailboxRef(address[(at + 1)..], address[..at]);
        return true;
    }

    private static IResult Error(int status, string code) =>
        Results.Json(new CredentialErrorDto(code), MailCredentialJson.Default.CredentialErrorDto, statusCode: status);
}
