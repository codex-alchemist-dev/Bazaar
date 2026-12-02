using System.Text.Json;
using Bazaar.Contracts.Reimport;
using Bazaar.Server.Wire.Connection;
using Cdax.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Reimport.Http;

/// <summary>
/// The re-import routes (docs/design/76 sections 6.7 and 7). The host guard authenticates the caller (<c>HttpCallerGuard.Guarded</c>) and
/// runs the route with the signed-in principal; the module then lets the owner and human members through and refuses agents. The actor of
/// a decision is always that principal and never anything in the body. A session is visible to the member who submitted it and to the
/// owner; for anyone else it does not exist. Every answer is a <see cref="ReimportReplyDto"/>, also a refusal, so an error is data.
/// The service audits decisions and commits with the actor as <see cref="Principal"/> (doc 76 section 6.9).
/// </summary>
public static class ReimportEndpoints
{
    private const int _maxDecideBytes = 256 * 1024;
    private const int _maxGroupBytes = 1024 * 1024;
    private const string _ownerKind = "owner";
    private const string _humanKind = "human";

    /// <summary>Maps the five routes behind the host's guard. A missing service answers 503.</summary>
    public static IEndpointRouteBuilder MapBazaarReimportRoutes(
        this IEndpointRouteBuilder routes,
        Func<HttpContext, Func<HttpContext, PrincipalRef, Task<IResult>>, Task<IResult>> guard)
    {
        ArgumentNullException.ThrowIfNull(routes);
        ArgumentNullException.ThrowIfNull(guard);
        routes.MapGet(ReimportRoutes.Sessions, Route(guard, ListAsync));
        routes.MapGet(ReimportRoutes.SessionTemplate, Route(guard, GetAsync));
        routes.MapPost(ReimportRoutes.DecideTemplate, Route(guard, DecideAsync));
        routes.MapPost(ReimportRoutes.DecideGroupTemplate, Route(guard, DecideGroupAsync));
        routes.MapPost(ReimportRoutes.CommitTemplate, Route(guard, CommitAsync));
        return routes;
    }

    // A RequestDelegate keeps the routes free of reflection (the project is AOT compatible).
    private static RequestDelegate Route(
        Func<HttpContext, Func<HttpContext, PrincipalRef, Task<IResult>>, Task<IResult>> guard,
        Func<HttpContext, PrincipalRef, Task<IResult>> run) =>
        async http => await (await guard(http, (h, principal) =>
            IsMember(principal) ? run(h, principal) : Task.FromResult(Reply(StatusCodes.Status403Forbidden, ReimportOutcomes.Denied)))
            .ConfigureAwait(false)).ExecuteAsync(http).ConfigureAwait(false);

    private static bool IsMember(PrincipalRef principal) =>
        string.Equals(principal.Kind, _ownerKind, StringComparison.Ordinal) || string.Equals(principal.Kind, _humanKind, StringComparison.Ordinal);

    private static Principal Actor(PrincipalRef principal) => Principal.User(principal.Id.ToString("N"));

    private static bool CanSee(ReimportSession session, PrincipalRef principal) =>
        string.Equals(principal.Kind, _ownerKind, StringComparison.Ordinal) || session.SubmittedBy == Actor(principal);

    private static async Task<IResult> ListAsync(HttpContext http, PrincipalRef principal)
    {
        if (http.RequestServices.GetService<IReimportService>() is not { } service)
        {
            return Unavailable();
        }

        var open = await service.ListOpenAsync(Actor(principal), http.RequestAborted).ConfigureAwait(false);
        return Reply(StatusCodes.Status200OK, ReimportOutcomes.Ok, sessions: [.. open.Select(ReimportMapping.ToDto)]);
    }

    private static async Task<IResult> GetAsync(HttpContext http, PrincipalRef principal)
    {
        if (http.RequestServices.GetService<IReimportService>() is not { } service)
        {
            return Unavailable();
        }

        return await LoadAsync(http, service, principal).ConfigureAwait(false) is { } session
            ? Reply(StatusCodes.Status200OK, ReimportOutcomes.Ok, ReimportMapping.ToView(session))
            : NotFound();
    }

    private static async Task<IResult> DecideAsync(HttpContext http, PrincipalRef principal)
    {
        if (http.RequestServices.GetService<IReimportService>() is not { } service)
        {
            return Unavailable();
        }

        if (!Guid.TryParse(http.Request.RouteValues["conflictId"]?.ToString(), out var conflictId))
        {
            return NotFound();
        }

        if (await LoadAsync(http, service, principal).ConfigureAwait(false) is not { } session
            || session.Conflicts.FirstOrDefault(c => c.ConflictId == conflictId) is not { } conflict)
        {
            return NotFound();
        }

        var body = await ReadAsync(http, ReimportJsonContext.Default.DecideRequestDto, _maxDecideBytes).ConfigureAwait(false);
        if (body is null || !ReimportMapping.TryParseChoice(body.Choice, out var choice) || !TryParseOnBehalfOf(body.OnBehalfOf, out var onBehalfOf))
        {
            return Reply(StatusCodes.Status400BadRequest, ReimportOutcomes.Refused, detail: "bad_request");
        }

        // Never apply a decision against an ours the person did not see: a changed ours answers stale with the fresh view, nothing written.
        if (!string.Equals(body.ObservedOurs, conflict.Ours, StringComparison.Ordinal))
        {
            return Reply(StatusCodes.Status409Conflict, ReimportOutcomes.Stale, ReimportMapping.ToView(session), detail: "ours_changed");
        }

        var result = await service.DecideAsync(conflictId, new ConflictDecision(choice, body.ManualValue), Actor(principal), onBehalfOf, http.RequestAborted).ConfigureAwait(false);
        return await AnswerAsync(http, service, session.SessionId, result.Outcome, result.Detail).ConfigureAwait(false);
    }

    private static async Task<IResult> DecideGroupAsync(HttpContext http, PrincipalRef principal)
    {
        if (http.RequestServices.GetService<IReimportService>() is not { } service)
        {
            return Unavailable();
        }

        if (await LoadAsync(http, service, principal).ConfigureAwait(false) is not { } session)
        {
            return NotFound();
        }

        var body = await ReadAsync(http, ReimportJsonContext.Default.GroupDecideRequestDto, _maxGroupBytes).ConfigureAwait(false);
        if (body is null || !ReimportMapping.TryParseChoice(body.Choice, out var choice) || !TryParseOnBehalfOf(body.OnBehalfOf, out var onBehalfOf)
            || string.IsNullOrEmpty(body.GroupKey))
        {
            return Reply(StatusCodes.Status400BadRequest, ReimportOutcomes.Refused, detail: "bad_request");
        }

        // One explicit confirmation covers exactly the group the person reviewed: the reviewed set must equal the group's open conflicts now.
        var open = session.Conflicts
            .Where(c => c.State != ConflictState.Resolved && string.Equals(c.GroupKey, body.GroupKey, StringComparison.Ordinal))
            .Select(c => c.ConflictId)
            .ToHashSet();
        if (open.Count == 0 || !open.SetEquals(body.ReviewedConflictIds))
        {
            return Reply(StatusCodes.Status409Conflict, ReimportOutcomes.Refused, ReimportMapping.ToView(session), detail: "group_not_confirmed");
        }

        var results = await service.DecideGroupAsync(
            session.SessionId, body.GroupKey, choice, body.ConfirmedGroupKey, Actor(principal), onBehalfOf, http.RequestAborted).ConfigureAwait(false);
        var first = results.FirstOrDefault(r => r.Outcome != ConflictDecisionOutcome.Applied);
        return await AnswerAsync(http, service, session.SessionId, first?.Outcome ?? ConflictDecisionOutcome.Applied, first?.Detail).ConfigureAwait(false);
    }

    private static async Task<IResult> CommitAsync(HttpContext http, PrincipalRef principal)
    {
        if (http.RequestServices.GetService<IReimportService>() is not { } service)
        {
            return Unavailable();
        }

        if (await LoadAsync(http, service, principal).ConfigureAwait(false) is not { } session)
        {
            return NotFound();
        }

        // Commit is refused while any conflict is undecided: there is no accept-all and no code path that decides without a person.
        if (session.Conflicts.Any(c => c.State != ConflictState.Resolved))
        {
            return Reply(StatusCodes.Status409Conflict, ReimportOutcomes.Refused, ReimportMapping.ToView(session), detail: "conflicts_undecided");
        }

        var committed = await service.CommitAsync(session.SessionId, Actor(principal), http.RequestAborted).ConfigureAwait(false);
        var fresh = await service.GetAsync(session.SessionId, http.RequestAborted).ConfigureAwait(false) ?? committed;
        return committed.State == ReimportSessionState.Failed
            ? Reply(StatusCodes.Status409Conflict, ReimportOutcomes.Refused, ReimportMapping.ToView(fresh), detail: committed.Error ?? "failed")
            : Reply(StatusCodes.Status200OK, ReimportOutcomes.Ok, ReimportMapping.ToView(fresh));
    }

    private static async Task<IResult> AnswerAsync(HttpContext http, IReimportService service, Guid sessionId, ConflictDecisionOutcome outcome, string? detail)
    {
        var fresh = await service.GetAsync(sessionId, http.RequestAborted).ConfigureAwait(false);
        var view = fresh is null ? null : ReimportMapping.ToView(fresh);
        return outcome switch
        {
            ConflictDecisionOutcome.Applied => Reply(StatusCodes.Status200OK, ReimportOutcomes.Ok, view),
            ConflictDecisionOutcome.Stale => Reply(StatusCodes.Status409Conflict, ReimportOutcomes.Stale, view, detail: detail),
            ConflictDecisionOutcome.NotFound => NotFound(),
            ConflictDecisionOutcome.OnBehalfOfRefused => Reply(StatusCodes.Status403Forbidden, ReimportOutcomes.Denied, view, detail: "on_behalf_of_refused"),
            ConflictDecisionOutcome.InvalidDecision => Reply(StatusCodes.Status400BadRequest, ReimportOutcomes.Refused, view, detail: detail ?? "invalid_decision"),
            _ => Reply(StatusCodes.Status409Conflict, ReimportOutcomes.Refused, view, detail: detail ?? CodeOf(outcome)),
        };
    }

    private static string CodeOf(ConflictDecisionOutcome outcome) => outcome switch
    {
        ConflictDecisionOutcome.AlreadyDecided => "already_decided",
        ConflictDecisionOutcome.ChoiceNotOffered => "choice_not_offered",
        ConflictDecisionOutcome.TargetRefused => "target_refused",
        ConflictDecisionOutcome.GroupNotConfirmed => "group_not_confirmed",
        ConflictDecisionOutcome.SessionNotOpen => "session_not_open",
        _ => "refused",
    };

    private static async Task<ReimportSession?> LoadAsync(HttpContext http, IReimportService service, PrincipalRef principal)
    {
        if (!Guid.TryParse(http.Request.RouteValues["sessionId"]?.ToString(), out var sessionId))
        {
            return null;
        }

        var session = await service.GetAsync(sessionId, http.RequestAborted).ConfigureAwait(false);
        return session is not null && CanSee(session, principal) ? session : null;
    }

    private static bool TryParseOnBehalfOf(string? text, out Principal? principal)
    {
        principal = null;
        return string.IsNullOrEmpty(text) || Principal.TryParse(text, out principal);
    }

    private static async Task<T?> ReadAsync<T>(HttpContext http, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> info, int maxBytes)
        where T : class
    {
        if (http.Request.ContentLength > maxBytes)
        {
            return null;
        }

        try
        {
            using var limited = new MemoryStream();
            var buffer = new byte[4096];
            int read;
            while ((read = await http.Request.Body.ReadAsync(buffer, http.RequestAborted).ConfigureAwait(false)) > 0)
            {
                if (limited.Length + read > maxBytes)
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

    private static IResult Unavailable() => Reply(StatusCodes.Status503ServiceUnavailable, ReimportOutcomes.Unavailable);

    private static IResult NotFound() => Reply(StatusCodes.Status404NotFound, ReimportOutcomes.NotFound);

    private static IResult Reply(
        int status, string outcome, ReimportSessionViewDto? view = null, IReadOnlyList<ReimportSessionDto>? sessions = null, string? detail = null) =>
        Results.Json(new ReimportReplyDto(outcome, view, sessions, detail), ReimportJsonContext.Default.ReimportReplyDto, statusCode: status);
}
