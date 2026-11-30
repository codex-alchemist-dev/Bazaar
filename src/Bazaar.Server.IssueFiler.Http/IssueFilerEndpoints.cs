using Bazaar.Contracts.IssueFiler;
using Bazaar.Server.Wire.Connection;
using Cdax.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.IssueFiler.Http;

/// <summary>
/// The Issue Filer hold routes (docs/design/70 section 12, Holds view; sections 6.3 step 4 and 9.1). The host guard authenticates the caller
/// (<c>HttpCallerGuard.Guarded</c>) and runs the route with the signed-in principal; the module then lets the owner and human members through and
/// refuses agents. The actor of a decision is always that principal and never anything in the request: the decide routes read no body.
/// Listing shows the stored, already redacted draft and approves nothing. Every answer is an <see cref="IssueFilerReplyDto"/>, also a refusal.
/// </summary>
public static class IssueFilerEndpoints
{
    private const int _maxListed = 200;
    private const string _ownerKind = "owner";
    private const string _humanKind = "human";

    /// <summary>Maps the three routes behind the host's guard. A missing service answers 503.</summary>
    public static IEndpointRouteBuilder MapBazaarIssueFilerRoutes(
        this IEndpointRouteBuilder routes,
        Func<HttpContext, Func<HttpContext, PrincipalRef, Task<IResult>>, Task<IResult>> guard)
    {
        ArgumentNullException.ThrowIfNull(routes);
        ArgumentNullException.ThrowIfNull(guard);
        routes.MapGet(IssueFilerRoutes.Holds, Route(guard, ListAsync));
        routes.MapPost(IssueFilerRoutes.ApproveTemplate, Route(guard, (h, p) => DecideAsync(h, p, approve: true)));
        routes.MapPost(IssueFilerRoutes.RejectTemplate, Route(guard, (h, p) => DecideAsync(h, p, approve: false)));
        return routes;
    }

    // A RequestDelegate keeps the routes free of reflection (the project is AOT compatible).
    private static RequestDelegate Route(
        Func<HttpContext, Func<HttpContext, PrincipalRef, Task<IResult>>, Task<IResult>> guard,
        Func<HttpContext, PrincipalRef, Task<IResult>> run) =>
        async http => await (await guard(http, (h, principal) =>
            IsMember(principal) ? run(h, principal) : Task.FromResult(Reply(StatusCodes.Status403Forbidden, IssueFilerOutcomes.Denied)))
            .ConfigureAwait(false)).ExecuteAsync(http).ConfigureAwait(false);

    private static bool IsMember(PrincipalRef principal) =>
        string.Equals(principal.Kind, _ownerKind, StringComparison.Ordinal) || string.Equals(principal.Kind, _humanKind, StringComparison.Ordinal);

    private static Principal Actor(PrincipalRef principal) => Principal.User(principal.Id.ToString("N"));

    private static async Task<IResult> ListAsync(HttpContext http, PrincipalRef principal)
    {
        if (!TryResolve(http, out var service))
        {
            return Unavailable();
        }

        var now = (http.RequestServices.GetService<TimeProvider>() ?? TimeProvider.System).GetUtcNow();
        var pending = await service.Holds.ListPendingAsync(now, _maxListed, http.RequestAborted).ConfigureAwait(false);
        var listed = new List<IssueHoldDto>(pending.Count);
        foreach (var hold in pending)
        {
            var group = await service.Groups.GetAsync(hold.Fingerprint, http.RequestAborted).ConfigureAwait(false);
            listed.Add(IssueFilerMapping.ToDto(hold, group));
        }

        return Reply(StatusCodes.Status200OK, IssueFilerOutcomes.Ok, listed);
    }

    private static async Task<IResult> DecideAsync(HttpContext http, PrincipalRef principal, bool approve)
    {
        if (!TryResolve(http, out var service))
        {
            return Unavailable();
        }

        if (!Guid.TryParse(http.Request.RouteValues["holdId"]?.ToString(), out var holdId))
        {
            return Reply(StatusCodes.Status404NotFound, IssueFilerOutcomes.NotFound);
        }

        var outcome = await service.Decider.DecideAsync(holdId, Actor(principal), approve, http.RequestAborted).ConfigureAwait(false);
        return Reply(IssueFilerMapping.StatusOf(outcome), IssueFilerMapping.OutcomeName(outcome));
    }

    // The module registers the hold service with a factory that throws while its stores are missing; that reads as unavailable, not as a crash.
    private static bool TryResolve(HttpContext http, out Services service)
    {
        service = default;
        try
        {
            if (http.RequestServices.GetService<IssueHoldService>() is not { } decider
                || http.RequestServices.GetService<IIssueHoldStore>() is not { } holds
                || http.RequestServices.GetService<IIssueGroupStore>() is not { } groups)
            {
                return false;
            }

            service = new Services(decider, holds, groups);
            return true;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    private static IResult Unavailable() => Reply(StatusCodes.Status503ServiceUnavailable, IssueFilerOutcomes.Unavailable);

    private static IResult Reply(int status, string outcome, IReadOnlyList<IssueHoldDto>? holds = null, string? detail = null) =>
        Results.Json(new IssueFilerReplyDto(outcome, holds, detail), IssueFilerJsonContext.Default.IssueFilerReplyDto, statusCode: status);

    private readonly record struct Services(IssueHoldService Decider, IIssueHoldStore Holds, IIssueGroupStore Groups);
}
