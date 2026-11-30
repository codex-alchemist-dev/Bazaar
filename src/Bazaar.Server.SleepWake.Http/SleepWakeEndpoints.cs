using System.Text.Json;
using System.Text.RegularExpressions;
using Bazaar.Contracts.Monitor;
using Bazaar.Roles.Abstractions;
using Bazaar.Server.Wire.Connection;
using Cdax.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.SleepWake.Http;

/// <summary>The capability the sleep-wake actions need (docs/design/75 section 5.3 and risks: a <c>kodo.control.restart</c> style grant; the role name is OPEN, question 8).</summary>
public static class SleepWakeCapabilities
{
    /// <summary>The capability name, checked at instance scope.</summary>
    public const string Control = "kodo.control.restart";
}

/// <summary>
/// The sleep-wake routes (docs/design/75 section 5.3). The host guard authenticates the caller (<c>HttpCallerGuard.Guarded</c>). The state
/// read is open to the owner and human members; agents are refused. The two actions, force-wake and sleep-now, are role-gated through
/// <see cref="IPermissionChecker"/> with <see cref="SleepWakeCapabilities.Control"/>: with no checker bound, or a checker that says no,
/// the answer is denied (default deny, because question 8 is open). Both need a reason, and both run as the signed-in principal, so the
/// coordinator's own audit entries (<c>sleepwake.force_wake</c>, <c>sleepwake.slept</c>) name that principal and carry the reason.
/// Refusals are <see cref="SleepActionReplyDto"/> bodies, not bare statuses.
/// </summary>
public static partial class SleepWakeEndpoints
{
    /// <summary>Longest accepted reason, in characters.</summary>
    public const int MaxReasonLength = 200;

    private const int _maxBodyBytes = 2 * 1024;
    private const string _ownerKind = "owner";
    private const string _humanKind = "human";

    /// <summary>Maps the three routes behind the host's guard. A missing module service answers 503.</summary>
    public static IEndpointRouteBuilder MapBazaarSleepWakeRoutes(
        this IEndpointRouteBuilder routes,
        Func<HttpContext, Func<HttpContext, PrincipalRef, Task<IResult>>, Task<IResult>> guard)
    {
        ArgumentNullException.ThrowIfNull(routes);
        ArgumentNullException.ThrowIfNull(guard);
        routes.MapGet(SleepWakeRoutes.State, Route(guard, StateAsync));
        routes.MapPost(SleepWakeRoutes.ForceWakeTemplate, Route(guard, (http, principal) => ActAsync(http, principal, wake: true)));
        routes.MapPost(SleepWakeRoutes.SleepNowTemplate, Route(guard, (http, principal) => ActAsync(http, principal, wake: false)));
        return routes;
    }

    [GeneratedRegex("^[a-z0-9][a-z0-9._-]{0,63}$", RegexOptions.CultureInvariant)]
    private static partial Regex ServiceIdPattern();

    // A RequestDelegate keeps the routes free of reflection (the project is AOT compatible).
    private static RequestDelegate Route(
        Func<HttpContext, Func<HttpContext, PrincipalRef, Task<IResult>>, Task<IResult>> guard,
        Func<HttpContext, PrincipalRef, Task<IResult>> run) =>
        async http => await (await guard(http, (h, principal) =>
            IsMember(principal) ? run(h, principal) : Task.FromResult(Action(StatusCodes.Status403Forbidden, MonitorOutcomes.Denied)))
            .ConfigureAwait(false)).ExecuteAsync(http).ConfigureAwait(false);

    private static bool IsMember(PrincipalRef principal) =>
        string.Equals(principal.Kind, _ownerKind, StringComparison.Ordinal) || string.Equals(principal.Kind, _humanKind, StringComparison.Ordinal);

    private static Principal Actor(PrincipalRef principal) => Principal.User(principal.Id.ToString("N"));

    // Default deny: no checker bound, a checker that refuses and a checker that throws all mean no.
    private static async Task<bool> MayControlAsync(HttpContext http, PrincipalRef principal)
    {
        if (http.RequestServices.GetService<IPermissionChecker>() is not { } checker)
        {
            return false;
        }

        try
        {
            return await checker.IsAllowedAsync(
                principal.Id, Bazaar.Roles.Abstractions.PrincipalKind.Human, new Capability(SleepWakeCapabilities.Control), Bazaar.Roles.Abstractions.Scope.Instance, http.RequestAborted)
                .ConfigureAwait(false);
        }
#pragma warning disable CA1031 // Fail closed: whatever went wrong, the answer is no.
        catch (Exception ex) when (ex is not OperationCanceledException)
#pragma warning restore CA1031
        {
            return false;
        }
    }

    private static async Task<IResult> StateAsync(HttpContext http, PrincipalRef principal)
    {
        if (http.RequestServices.GetService<ISleepStateReader>() is not { } reader)
        {
            return Results.Json(new MonitorErrorDto(MonitorErrors.Unavailable), MonitorJsonContext.Default.MonitorErrorDto, statusCode: StatusCodes.Status503ServiceUnavailable);
        }

        var rows = reader.All()
            .OrderBy(s => s.ServiceId, StringComparer.Ordinal)
            .Select(s => new SleepRowDto(s.ServiceId, Name(s.Policy), Name(s.State), s.LastActivityAt, s.NextWakeAt, s.WakesLastHour, s.Reason))
            .ToArray();
        var canForce = await MayControlAsync(http, principal).ConfigureAwait(false);
        var now = (http.RequestServices.GetService<TimeProvider>() ?? TimeProvider.System).GetUtcNow();
        return Results.Json(new SleepSnapshotDto(rows, canForce, now), MonitorJsonContext.Default.SleepSnapshotDto);
    }

    private static async Task<IResult> ActAsync(HttpContext http, PrincipalRef principal, bool wake)
    {
        if (http.RequestServices.GetService<ISleepCoordinator>() is not { } coordinator
            || http.RequestServices.GetService<ISleepStateReader>() is not { } reader)
        {
            return Action(StatusCodes.Status503ServiceUnavailable, MonitorOutcomes.Unavailable);
        }

        // The role gate comes first, so a caller without the grant learns nothing about services or the body.
        if (!await MayControlAsync(http, principal).ConfigureAwait(false))
        {
            return Action(StatusCodes.Status403Forbidden, MonitorOutcomes.Denied);
        }

        var serviceId = http.Request.RouteValues["serviceId"]?.ToString();
        if (serviceId is null || !ServiceIdPattern().IsMatch(serviceId) || reader.All().All(s => !string.Equals(s.ServiceId, serviceId, StringComparison.Ordinal)))
        {
            return Action(StatusCodes.Status404NotFound, MonitorOutcomes.Refused, "unknown_service");
        }

        var request = await ReadAsync(http).ConfigureAwait(false);
        var reason = request?.Reason?.Trim();
        if (string.IsNullOrEmpty(reason) || reason.Length > MaxReasonLength || reason.Any(char.IsControl))
        {
            return Action(StatusCodes.Status400BadRequest, MonitorOutcomes.Refused, "reason_required");
        }

        var actor = Actor(principal);
        try
        {
            if (wake)
            {
                await coordinator.ForceWakeAsync(serviceId, actor, reason, http.RequestAborted).ConfigureAwait(false);
            }
            else
            {
                await coordinator.SleepNowAsync(serviceId, actor, reason, http.RequestAborted).ConfigureAwait(false);
            }

            return Action(StatusCodes.Status200OK, MonitorOutcomes.Ok);
        }
        catch (SleepRefusedException refused)
        {
            return Action(StatusCodes.Status409Conflict, MonitorOutcomes.Refused, refused.Message);
        }
        catch (WakeFailedException failed)
        {
            return Action(StatusCodes.Status502BadGateway, MonitorOutcomes.Failed, failed.Message);
        }
    }

    private static async Task<SleepActionRequestDto?> ReadAsync(HttpContext http)
    {
        if (http.Request.ContentLength > _maxBodyBytes)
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
            return await JsonSerializer.DeserializeAsync(limited, MonitorJsonContext.Default.SleepActionRequestDto, http.RequestAborted).ConfigureAwait(false);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string Name<T>(T value)
        where T : struct, Enum => JsonNamingPolicy.SnakeCaseLower.ConvertName(value.ToString());

    private static IResult Action(int status, string outcome, string? reason = null) =>
        Results.Json(new SleepActionReplyDto(outcome, reason), MonitorJsonContext.Default.SleepActionReplyDto, statusCode: status);
}
