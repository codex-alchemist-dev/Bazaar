using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Bazaar.Server.Identity;
using Bazaar.Server.Wire.Connection;
using Cdax.Settings;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Mail.Delivery.Http;

/// <summary>One exhausted held message in a listing: metadata only, never a body, subject or sender.</summary>
public sealed record HeldMailDto(Guid MailId, string Mailbox, DateTimeOffset ReceivedAt, int Attempts, DateTimeOffset? LastAttemptAt);

/// <summary>One failed outbound message in a listing: metadata only, never a body or a recipient. <c>LastError</c> is the fixed reason code.</summary>
public sealed record FailedOutboundDto(Guid Id, string Mailbox, DateTimeOffset CreatedAt, int Attempts, string? LastError, DateTimeOffset? NextAttemptAt);

/// <summary>An error body: a short code.</summary>
public sealed record RequeueErrorDto(string Error);

[JsonSerializable(typeof(HeldMailDto[]))]
[JsonSerializable(typeof(FailedOutboundDto[]))]
[JsonSerializable(typeof(RequeueErrorDto))]
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
internal sealed partial class MailDeliveryRequeueJson : JsonSerializerContext;

/// <summary>
/// Owner-only list and manual re-queue routes for mail that gave up (docs/design/22, "Owner re-queue routes"; PROPOSED, 2026-11-30). The host
/// passes <c>HttpCallerGuard.Guarded</c> (TLS rule, bearer check, rate bucket), which answers 401 without a valid bearer; only the owner principal
/// passes, any other principal gets 403. Without the re-queue store or the audit seam every route answers 503, and so does a store that throws.
/// A re-queue is audited first (<c>mail.held.requeued</c>, <c>mail.outbound.requeued</c>; message id only, never content) and is not attempted
/// when the audit append fails. Nothing is released, deleted or sent from here: a re-queue only makes the row due again for the sweeper or the
/// outbound worker.
/// <list type="bullet">
/// <item><c>GET /mail/delivery/held</c>: 200 held messages with the sweeper's attempts used up, oldest first.</item>
/// <item><c>POST /mail/delivery/held/{id}/requeue</c>: 204; 400 bad id; 404 no such held mail; 409 not exhausted.</item>
/// <item><c>GET /mail/delivery/outbound/failed</c>: 200 failed outbound messages, oldest first.</item>
/// <item><c>POST /mail/delivery/outbound/{id}/requeue</c>: 204; 400 bad id; 404 no such outbound message; 409 not failed.</item>
/// </list>
/// </summary>
public static class MailDeliveryRequeueRoutes
{
    /// <summary>The held list path.</summary>
    public const string HeldPath = "/mail/delivery/held";

    /// <summary>The held re-queue path.</summary>
    public const string HeldRequeuePath = "/mail/delivery/held/{id}/requeue";

    /// <summary>The failed outbound list path.</summary>
    public const string FailedPath = "/mail/delivery/outbound/failed";

    /// <summary>The failed outbound re-queue path.</summary>
    public const string FailedRequeuePath = "/mail/delivery/outbound/{id}/requeue";

    /// <summary>The audit kind of a held re-queue.</summary>
    public const string HeldAuditKind = "mail.held.requeued";

    /// <summary>The audit kind of an outbound re-queue.</summary>
    public const string OutboundAuditKind = "mail.outbound.requeued";

    /// <summary>The most rows one listing returns.</summary>
    public const int ListLimit = 200;

    private const string _ownerKind = "owner";

    /// <summary>Maps the four routes behind the host guard.</summary>
    public static IEndpointRouteBuilder MapBazaarMailDeliveryRequeueRoutes(
        this IEndpointRouteBuilder routes,
        Func<HttpContext, Func<HttpContext, PrincipalRef, Task<IResult>>, Task<IResult>> guard)
    {
        ArgumentNullException.ThrowIfNull(routes);
        ArgumentNullException.ThrowIfNull(guard);
        routes.MapGet(HeldPath, http => OwnerOnlyAsync(http, guard, ListHeldAsync));
        routes.MapPost(HeldRequeuePath, http => OwnerOnlyAsync(http, guard, RequeueHeldAsync));
        routes.MapGet(FailedPath, http => OwnerOnlyAsync(http, guard, ListFailedAsync));
        routes.MapPost(FailedRequeuePath, http => OwnerOnlyAsync(http, guard, RequeueOutboundAsync));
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

    private static async Task<IResult> ListHeldAsync(HttpContext http)
    {
        if (http.RequestServices.GetService<IMailRequeueStore>() is not { } store)
        {
            return Unavailable();
        }

        try
        {
            var max = await MaxAttemptsAsync(http).ConfigureAwait(false);
            var rows = await store.ListExhaustedHeldAsync(max, ListLimit, http.RequestAborted).ConfigureAwait(false);
            http.Response.Headers.CacheControl = "no-store";
            return Results.Json(
                rows.Select(r => new HeldMailDto(r.MessageId, r.Mailbox.Address, r.ReceivedAt, r.Attempts, r.LastAttemptAt)).ToArray(),
                MailDeliveryRequeueJson.Default.HeldMailDtoArray);
        }
        catch (Exception ex) when (IsStoreFailure(ex, http))
        {
            return Unavailable();
        }
    }

    private static async Task<IResult> ListFailedAsync(HttpContext http)
    {
        if (http.RequestServices.GetService<IMailRequeueStore>() is not { } store)
        {
            return Unavailable();
        }

        try
        {
            var rows = await store.ListFailedOutboundAsync(ListLimit, http.RequestAborted).ConfigureAwait(false);
            http.Response.Headers.CacheControl = "no-store";
            return Results.Json(
                rows.Select(r => new FailedOutboundDto(r.MessageId, r.Mailbox.Address, r.CreatedAt, r.Attempts, r.LastError, r.NextAttemptAt)).ToArray(),
                MailDeliveryRequeueJson.Default.FailedOutboundDtoArray);
        }
        catch (Exception ex) when (IsStoreFailure(ex, http))
        {
            return Unavailable();
        }
    }

    private static Task<IResult> RequeueHeldAsync(HttpContext http) =>
        RequeueAsync(http, HeldAuditKind, async (store, id, ct) =>
            await store.RequeueHeldAsync(id, await MaxAttemptsAsync(http).ConfigureAwait(false), ct).ConfigureAwait(false));

    private static Task<IResult> RequeueOutboundAsync(HttpContext http) =>
        RequeueAsync(http, OutboundAuditKind, (store, id, ct) =>
            store.RequeueOutboundAsync(id, (http.RequestServices.GetService<TimeProvider>() ?? TimeProvider.System).GetUtcNow(), ct));

    private static async Task<IResult> RequeueAsync(HttpContext http, string auditKind, Func<IMailRequeueStore, Guid, CancellationToken, Task<RequeueOutcome>> requeue)
    {
        if (http.RequestServices.GetService<IMailRequeueStore>() is not { } store
            || http.RequestServices.GetService<IIdentityAudit>() is not { } audit)
        {
            return Unavailable();
        }

        if (!Guid.TryParse(http.Request.RouteValues["id"] as string, out var id))
        {
            return Error(StatusCodes.Status400BadRequest, "bad_request");
        }

        try
        {
            // Audit first (doc 14): with no audit row nothing is re-queued. The row carries the message id and the actor, never content.
            await audit.AppendAsync(auditKind, string.Create(CultureInfo.InvariantCulture, $"{{\"message_id\":\"{id:D}\",\"by\":\"owner\"}}"), http.RequestAborted).ConfigureAwait(false);
            return await requeue(store, id, http.RequestAborted).ConfigureAwait(false) switch
            {
                RequeueOutcome.Requeued => Results.NoContent(),
                RequeueOutcome.NotFound => Error(StatusCodes.Status404NotFound, "not_found"),
                _ => Error(StatusCodes.Status409Conflict, "not_eligible"),
            };
        }
        catch (Exception ex) when (IsStoreFailure(ex, http))
        {
            return Unavailable();
        }
    }

    // The sweeper's own cap, so "exhausted" means the same here as in the sweeper and in health.
    private static async Task<int> MaxAttemptsAsync(HttpContext http) =>
        (await HeldMailSweepOptions.LoadAsync(http.RequestServices.GetService<ISettingStore>(), http.RequestAborted).ConfigureAwait(false)).MaxAttempts;

    // A store or audit failure is a 503 whatever its type (the message may hold content-adjacent text and is never returned); a cancelled request is not.
    private static bool IsStoreFailure(Exception ex, HttpContext http) => !(ex is OperationCanceledException && http.RequestAborted.IsCancellationRequested);

    private static IResult Unavailable() => Error(StatusCodes.Status503ServiceUnavailable, "unavailable");

    private static IResult Error(int status, string code) =>
        Results.Json(new RequeueErrorDto(code), MailDeliveryRequeueJson.Default.RequeueErrorDto, statusCode: status);
}
