using System.Text.Json;
using Bazaar.Contracts.Alerts;
using Bazaar.Server.Wire.Connection;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Alerts.Http;

/// <summary>
/// The client's alert routes (docs/design/96 sections 5 and 7, WP-A6): <c>GET /alerts</c> lists the live alerts, and
/// <c>POST /alerts/{id}/acknowledge</c>, <c>/snooze</c> and <c>/resolve</c> act on one. Only the owner may call them: the HTTP principal
/// carries no roles yet, so a person acting through an owning role is a later step. The routes only map the wire to
/// <see cref="IAlertActions"/>, which applies the life-cycle rules (an agent never clears the top tier or a hard-tainted alert). Every
/// payload is content-free: ids and tokens only.
/// </summary>
public static class AlertEndpoints
{
    private const int _maxBodyBytes = 1024;
    private const int _maxLive = 500;
    private const string _ownerKind = "owner";

    /// <summary>
    /// Maps the four routes behind the host's own guard (<c>HttpCallerGuard.Guarded</c>: plaintext refusal, bearer check, rate bucket),
    /// which runs the route with the signed-in principal. The module then lets only the owner through. Services are looked up per
    /// request, so a missing one answers 503.
    /// </summary>
    public static IEndpointRouteBuilder MapBazaarAlertRoutes(
        this IEndpointRouteBuilder routes,
        Func<HttpContext, Func<HttpContext, PrincipalRef, Task<IResult>>, Task<IResult>> guard)
    {
        ArgumentNullException.ThrowIfNull(routes);
        ArgumentNullException.ThrowIfNull(guard);
        routes.MapGet(AlertRoutes.List, Route(guard, ListAsync));
        routes.MapPost(AlertRoutes.AcknowledgeTemplate, Route(guard, (http, principal) => ActAsync(http, principal, Act.Acknowledge)));
        routes.MapPost(AlertRoutes.SnoozeTemplate, Route(guard, (http, principal) => ActAsync(http, principal, Act.Snooze)));
        routes.MapPost(AlertRoutes.ResolveTemplate, Route(guard, (http, principal) => ActAsync(http, principal, Act.Resolve)));
        return routes;
    }

    private enum Act
    {
        Acknowledge,
        Snooze,
        Resolve,
    }

    // A RequestDelegate keeps the routes free of reflection (the project is AOT compatible).
    private static RequestDelegate Route(
        Func<HttpContext, Func<HttpContext, PrincipalRef, Task<IResult>>, Task<IResult>> guard,
        Func<HttpContext, PrincipalRef, Task<IResult>> run) =>
        async http => await (await guard(http, (h, principal) =>
            string.Equals(principal.Kind, _ownerKind, StringComparison.Ordinal) ? run(h, principal) : Task.FromResult(Status(StatusCodes.Status403Forbidden))).ConfigureAwait(false)).ExecuteAsync(http).ConfigureAwait(false);

    private static async Task<IResult> ListAsync(HttpContext http, PrincipalRef principal)
    {
        if (Services(http) is not { } s)
        {
            return Status(StatusCodes.Status503ServiceUnavailable);
        }

        var actor = Actor(principal);
        var live = await s.Store.ListLiveAsync(_maxLive, http.RequestAborted).ConfigureAwait(false);
        var rows = live.Select(a => AlertDtoMapper.ToDto(a, s.Tiers, s.Lifecycle.MayAct(a, actor))).ToArray();
        return Results.Json(rows, AlertContractsJsonContext.Default.AlertDtoArray);
    }

    private static async Task<IResult> ActAsync(HttpContext http, PrincipalRef principal, Act act)
    {
        if (Services(http) is not { } s)
        {
            return Status(StatusCodes.Status503ServiceUnavailable);
        }

        if (!Guid.TryParse(http.Request.RouteValues["id"]?.ToString(), out var id))
        {
            return Status(StatusCodes.Status400BadRequest);
        }

        AlertSnoozeDto? snooze = null;
        if (act == Act.Snooze)
        {
            snooze = await ReadSnoozeAsync(http).ConfigureAwait(false);
            if (snooze is null)
            {
                return Status(StatusCodes.Status400BadRequest);
            }
        }

        var actor = Actor(principal);
        var alert = await s.Store.GetAsync(id, http.RequestAborted).ConfigureAwait(false);
        if (alert is null)
        {
            return Status(StatusCodes.Status404NotFound);
        }

        if (!s.Lifecycle.MayAct(alert, actor))
        {
            return Status(StatusCodes.Status403Forbidden);
        }

        try
        {
            var updated = act switch
            {
                Act.Acknowledge => await s.Actions.AcknowledgeAsync(id, actor, http.RequestAborted).ConfigureAwait(false),
                Act.Snooze => await s.Actions.SnoozeAsync(id, actor, snooze!.Until, http.RequestAborted).ConfigureAwait(false),
                _ => await s.Actions.ResolveAsync(id, actor, http.RequestAborted).ConfigureAwait(false),
            };
            return Results.Json(AlertDtoMapper.ToDto(updated, s.Tiers, s.Lifecycle.MayAct(updated, actor)), AlertContractsJsonContext.Default.AlertDto);
        }
        catch (AlertRuleException)
        {
            // Already closed, a snooze outside the cap, or the top tier snoozed before it was acknowledged.
            return Status(StatusCodes.Status409Conflict);
        }
    }

    private static AlertActor Actor(PrincipalRef principal) => AlertActor.Owner(principal.Id.ToString("N"));

    private sealed record Resolved(IAlertStore Store, IAlertActions Actions, AlertLifecycle Lifecycle, AlertTierRegistry Tiers);

    private static Resolved? Services(HttpContext http)
    {
        var sp = http.RequestServices;
        var store = sp.GetService<IAlertStore>();
        var actions = sp.GetService<IAlertActions>();
        var lifecycle = sp.GetService<AlertLifecycle>();
        var tiers = sp.GetService<AlertTierRegistry>();
        return store is null || actions is null || lifecycle is null || tiers is null ? null : new Resolved(store, actions, lifecycle, tiers);
    }

    private static async Task<AlertSnoozeDto?> ReadSnoozeAsync(HttpContext http)
    {
        if (http.Request.ContentLength is > _maxBodyBytes)
        {
            return null;
        }

        try
        {
            using var limited = new MemoryStream();
            var buffer = new byte[512];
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
            return await JsonSerializer.DeserializeAsync(limited, AlertContractsJsonContext.Default.AlertSnoozeDto, http.RequestAborted).ConfigureAwait(false);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static IResult Status(int status) => Results.StatusCode(status);
}

/// <summary>Maps a stored alert to the content-free wire row.</summary>
public static class AlertDtoMapper
{
    /// <summary>Builds the row. A tier the registry no longer knows (the operator removed it) keeps its key as name, rank 0 and the conventional token.</summary>
    public static AlertDto ToDto(AlertRecord a, AlertTierRegistry tiers, bool canAct)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(tiers);
        var known = tiers.TryGet(a.TierKey, out var tier);
        return new AlertDto(
            a.AlertId,
            a.Producer,
            a.Kind,
            a.TierKey,
            known ? tier.DisplayName : a.TierKey,
            known ? tier.Rank : 0,
            known ? tier.ThemeToken : "Bazaar.brush.alert." + a.TierKey,
            a.State.ToString().ToLowerInvariant(),
            a.SubjectRef,
            a.PayloadIds,
            a.SourceTrust.ToString().ToLowerInvariant(),
            a.OpenedAt,
            a.SnoozedUntil,
            a.ReminderCount,
            canAct);
    }
}
