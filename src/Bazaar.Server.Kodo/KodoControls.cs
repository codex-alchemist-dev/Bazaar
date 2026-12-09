using System.Text.Json;
using Bazaar.Server.Security.Audit;
using Cdax.Kodo.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Kodo;

/// <summary>The default handler: no Responder is wired to action runners yet, so every control is refused and says so.</summary>
public sealed class UnwiredKodoControlHandler : IKodoControlHandler
{
    /// <inheritdoc />
    public ValueTask<KodoControlOutcome> HandleAsync(KodoControlRequest request, CancellationToken cancellationToken) =>
        ValueTask.FromResult(KodoControlOutcome.Refuse("responder_not_wired", "No Responder is wired to run this control on this server."));
}

/// <summary>The control route of the Kodo API: <c>POST /api/kodo/v1/controls/{control}</c> (doc 46 sections 14.5 and 15).</summary>
public static class KodoControlEndpoints
{
    /// <summary>The <see cref="HttpContext.Items"/> key under which the host's guard stores the <see cref="KodoCaller"/>.</summary>
    public const string CallerItem = "Bazaar.Kodo.Caller";

    /// <summary>The header that carries the idempotency key.</summary>
    public const string IdempotencyHeader = "Idempotency-Key";

    internal static readonly string[] Controls = ["restart", "isolate", "rollback", "incidentExit"];

    internal static void Map(IEndpointRouteBuilder app, Func<RouteHandlerBuilder, RouteHandlerBuilder> guard)
    {
        guard(app.MapPost(KodoEndpoints.Prefix + "/controls/{control}", async (
            IKodoStatusSource source, IKodoControlHandler handler, HttpContext http, string control, CancellationToken ct) =>
        {
            if (!source.Enabled)
            {
                return Error(http, StatusCodes.Status404NotFound, "kodo_disabled", "Kodo is switched off on this server.");
            }

            if (!http.Items.TryGetValue(CallerItem, out object? item) || item is not KodoCaller caller)
            {
                return Error(http, StatusCodes.Status401Unauthorized, "unauthorized", "No authenticated caller.");
            }

            if (!Controls.Contains(control, StringComparer.Ordinal))
            {
                return Error(http, StatusCodes.Status404NotFound, "unknown_control", "That control does not exist.");
            }

            string key = http.Request.Headers[IdempotencyHeader].ToString();
            if (key.Length is < 8 or > 128 || !key.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))
            {
                return Error(http, StatusCodes.Status400BadRequest, "bad_idempotency_key", "Send an Idempotency-Key of 8 to 128 letters, digits, dashes or underscores.");
            }

            // The server decides what is offered: a control the latest snapshot does not list as enabled is refused, whatever the client shows.
            KodoControlDto? offered = source.Latest?.Status.Controls.FirstOrDefault(c => string.Equals(c.Control, control, StringComparison.Ordinal));
            if (offered is not { Enabled: true })
            {
                await AuditAsync(http, caller, control, key, "refused", "control_not_offered", ct).ConfigureAwait(false);
                return Error(http, StatusCodes.Status409Conflict, "control_not_offered", offered?.DisabledReason ?? "The server does not offer this control right now.");
            }

            // A control never runs unrecorded: with no audit log the request is refused, and the request is on the log before the handler runs.
            if (http.RequestServices.GetService<IAuditLog>() is null)
            {
                return Error(http, StatusCodes.Status503ServiceUnavailable, "audit_unavailable", "Kodo controls need the audit log, which is not available on this server.");
            }

            await AuditAsync(http, caller, control, key, "requested", "requested", ct).ConfigureAwait(false);

            KodoControlOutcome outcome;
            try
            {
                outcome = await handler.HandleAsync(new KodoControlRequest(control, key, caller), ct).ConfigureAwait(false);
            }
            catch (Exception error) when (error is InvalidOperationException or IOException or TimeoutException)
            {
                outcome = KodoControlOutcome.Refuse("responder_failed", "The Responder could not take the request.");
            }

            await AuditAsync(http, caller, control, key, outcome.Accepted ? "accepted" : "refused", outcome.Code, ct).ConfigureAwait(false);
            return outcome.Accepted
                ? Json(StatusCodes.Status202Accepted, new { code = outcome.Code, message = outcome.Message })
                : outcome.Code == "responder_not_wired"
                    ? Error(http, StatusCodes.Status501NotImplemented, outcome.Code, outcome.Message)
                    : Error(http, StatusCodes.Status409Conflict, outcome.Code, outcome.Message);
        }));
    }

    private static async Task AuditAsync(HttpContext http, KodoCaller caller, string control, string key, string result, string code, CancellationToken ct)
    {
        IAuditLog? audit = http.RequestServices.GetService<IAuditLog>();
        if (audit is null)
        {
            return;
        }

        TimeProvider time = http.RequestServices.GetService<TimeProvider>() ?? TimeProvider.System;
        string payload = JsonSerializer.Serialize(new { control, idempotencyKey = key, result, code, actorKind = caller.Kind });
        await audit.AppendAsync(new AuditEntry(time.GetUtcNow(), caller.Id.ToString("N"), "kodo.control." + result, payload), ct).ConfigureAwait(false);
    }

    private static IResult Json(int status, object body) => Results.Text(JsonSerializer.Serialize(body), "application/json", statusCode: status);

    private static IResult Error(HttpContext http, int status, string code, string message) =>
        Json(status, new { code, message, retryable = false, correlationId = http.TraceIdentifier });
}
