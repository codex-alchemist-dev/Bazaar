using System.Text.Json;
using Bazaar.Contracts.Gc;
using Bazaar.Server.Gc.Members;
using Bazaar.Server.Wire.Connection;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.GcMetadata;

/// <summary>
/// The DM access routes [PROPOSED] (docs/design/01-gc-data-model.md, DM owner-read flow), all over <see cref="IDmAccessService"/>:
/// <c>POST /gc/{gcId}/dm-access/requests</c> files a request, <c>GET</c> on the same path lists the pending ones for an approver, and
/// <c>POST .../{requestId}/approve|deny|revoke</c> decide. The host's guard supplies the signed-in principal, and its kind comes from
/// the session, never from the request, so a caller cannot claim to be the owner. A refusal answers 403 and a DM or request that does
/// not exist answers 404. The request body is never read.
/// </summary>
public static class DmAccessEndpoints
{
    /// <summary>Maps the DM access routes behind the host's guard. Services are looked up per request, so a missing one answers 503.</summary>
    public static IEndpointRouteBuilder MapBazaarDmAccessRoutes(
        this IEndpointRouteBuilder routes,
        Func<HttpContext, Func<HttpContext, PrincipalRef, Task<IResult>>, Task<IResult>> guard)
    {
        ArgumentNullException.ThrowIfNull(routes);
        ArgumentNullException.ThrowIfNull(guard);

        routes.MapPost(DmAccessRoutes.RequestsTemplate, Route(guard, RequestAsync));
        routes.MapGet(DmAccessRoutes.RequestsTemplate, Route(guard, ListAsync));
        routes.MapPost(DmAccessRoutes.RequestsTemplate + "/{requestId}/approve", Route(guard, (h, p) => DecideAsync(h, p, Decision.Approve)));
        routes.MapPost(DmAccessRoutes.RequestsTemplate + "/{requestId}/deny", Route(guard, (h, p) => DecideAsync(h, p, Decision.Deny)));
        routes.MapPost(DmAccessRoutes.RequestsTemplate + "/{requestId}/revoke", Route(guard, (h, p) => DecideAsync(h, p, Decision.Revoke)));
        return routes;
    }

    private enum Decision
    {
        Approve,
        Deny,
        Revoke,
    }

    // A RequestDelegate keeps the route free of reflection (the project is AOT compatible).
    private static RequestDelegate Route(
        Func<HttpContext, Func<HttpContext, PrincipalRef, Task<IResult>>, Task<IResult>> guard,
        Func<HttpContext, PrincipalRef, Task<IResult>> run) =>
        async http => await (await guard(http, run).ConfigureAwait(false)).ExecuteAsync(http).ConfigureAwait(false);

    private static async Task<IResult> RequestAsync(HttpContext http, PrincipalRef principal)
    {
        if (!TryGuid(http, "gcId", out var gcId))
            return Error(StatusCodes.Status400BadRequest, "bad_request");
        if (http.RequestServices.GetService<IDmAccessService>() is not { } service)
            return Error(StatusCodes.Status503ServiceUnavailable, "unavailable");

        var result = await service.RequestAsync(ToActor(principal), gcId, http.RequestAborted).ConfigureAwait(false);
        return result.Outcome switch
        {
            DmAccessOutcome.Requested => Reply(StatusCodes.Status201Created, result),
            DmAccessOutcome.AlreadyPending or DmAccessOutcome.AlreadyAllowed => Reply(StatusCodes.Status200OK, result),
            DmAccessOutcome.NotADm => Error(StatusCodes.Status404NotFound, "not_found"),
            _ => Error(StatusCodes.Status403Forbidden, "forbidden"),
        };
    }

    private static async Task<IResult> ListAsync(HttpContext http, PrincipalRef principal)
    {
        if (!TryGuid(http, "gcId", out var gcId))
            return Error(StatusCodes.Status400BadRequest, "bad_request");
        if (http.RequestServices.GetService<IDmAccessService>() is not { } service)
            return Error(StatusCodes.Status503ServiceUnavailable, "unavailable");

        var result = await service.ListPendingAsync(ToActor(principal), gcId, http.RequestAborted).ConfigureAwait(false);
        return result.Outcome switch
        {
            DmAccessOutcome.Requested => Json(StatusCodes.Status200OK, new DmAccessReply("pending", [.. result.Requests.Select(ToCard)])),
            DmAccessOutcome.NotADm => Error(StatusCodes.Status404NotFound, "not_found"),
            _ => Error(StatusCodes.Status403Forbidden, "forbidden"),
        };
    }

    private static async Task<IResult> DecideAsync(HttpContext http, PrincipalRef principal, Decision decision)
    {
        if (!TryGuid(http, "gcId", out var gcId) || !TryGuid(http, "requestId", out var requestId))
            return Error(StatusCodes.Status400BadRequest, "bad_request");
        if (http.RequestServices.GetService<IDmAccessService>() is not { } service
            || http.RequestServices.GetService<IGcAccessRequestStore>() is not { } store)
            return Error(StatusCodes.Status503ServiceUnavailable, "unavailable");

        // A request id from another GC looks like one that does not exist, so a caller cannot probe other DMs.
        if (await store.GetAsync(requestId, http.RequestAborted).ConfigureAwait(false) is not { } existing || existing.GcId != gcId)
            return Error(StatusCodes.Status404NotFound, "not_found");

        var actor = ToActor(principal);
        var result = decision switch
        {
            Decision.Approve => await service.DecideAsync(actor, requestId, approve: true, http.RequestAborted).ConfigureAwait(false),
            Decision.Deny => await service.DecideAsync(actor, requestId, approve: false, http.RequestAborted).ConfigureAwait(false),
            _ => await service.RevokeAsync(actor, requestId, http.RequestAborted).ConfigureAwait(false),
        };
        return result.Outcome switch
        {
            DmAccessOutcome.Granted or DmAccessOutcome.Denied or DmAccessOutcome.Revoked => Reply(StatusCodes.Status200OK, result),
            DmAccessOutcome.NotPending => Error(StatusCodes.Status409Conflict, "not_pending"),
            DmAccessOutcome.NotADm => Error(StatusCodes.Status404NotFound, "not_found"),
            _ => Error(StatusCodes.Status403Forbidden, "forbidden"),
        };
    }

    private static DmActor ToActor(PrincipalRef principal) => new(
        principal.Id,
        principal.Kind switch
        {
            "owner" => PrincipalKind.Owner,
            "agent" => PrincipalKind.Agent,
            _ => PrincipalKind.Human,
        });

    private static bool TryGuid(HttpContext http, string name, out Guid value)
    {
        value = Guid.Empty;
        return http.Request.RouteValues[name] is string text && Guid.TryParse(text, out value) && value != Guid.Empty;
    }

    private static DmAccessRequestCard ToCard(GcAccessRequestRecord r) => new(r.Id, r.GcId, r.Requester, r.Status, r.CreatedAt, r.DecidedBy, r.DecidedSeq);

    private static IResult Reply(int status, DmAccessResult result) =>
        Json(status, new DmAccessReply(OutcomeName(result.Outcome), result.Request is null ? [] : [ToCard(result.Request)]));

    private static string OutcomeName(DmAccessOutcome outcome) => outcome switch
    {
        DmAccessOutcome.Requested => "requested",
        DmAccessOutcome.AlreadyPending => "already_pending",
        DmAccessOutcome.AlreadyAllowed => "already_allowed",
        DmAccessOutcome.Granted => "granted",
        DmAccessOutcome.Denied => "denied",
        DmAccessOutcome.Revoked => "revoked",
        _ => "refused",
    };

    private static IResult Json(int status, DmAccessReply reply) =>
        Results.Text(JsonSerializer.Serialize(reply, DmAccessJsonContext.Default.DmAccessReply), "application/json", statusCode: status);

    // Errors never carry internal detail.
    private static IResult Error(int status, string code) => Results.Text($$"""{"error":"{{code}}"}""", "application/json", statusCode: status);
}
