using Bazaar.Contracts.Monitor;
using Bazaar.Server.Wire.Connection;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Watchdog.Http;

/// <summary>
/// The watchdog read routes (docs/design/75 section 5.2, "Read API"). The host guard authenticates the caller
/// (<c>HttpCallerGuard.Guarded</c>); the owner and human members may read, agents are refused. Nothing here mutates, and nothing
/// writes an audit entry: a read is not a state change (doc 75 section 5.12 lists none). <c>/boot</c> answers 503 until the boot report
/// source exists (doc 75 section 5.1, WP1, a kernel change that waits for the owner's confirmation).
/// </summary>
public static class WatchdogEndpoints
{
    private const string _ownerKind = "owner";
    private const string _humanKind = "human";

    /// <summary>Maps the three routes behind the host's guard. A missing reader answers 503.</summary>
    public static IEndpointRouteBuilder MapBazaarWatchdogRoutes(
        this IEndpointRouteBuilder routes,
        Func<HttpContext, Func<HttpContext, PrincipalRef, Task<IResult>>, Task<IResult>> guard)
    {
        ArgumentNullException.ThrowIfNull(routes);
        ArgumentNullException.ThrowIfNull(guard);
        routes.MapGet(WatchdogRoutes.State, Route(guard, StateAsync));
        routes.MapGet(WatchdogRoutes.Versions, Route(guard, VersionsAsync));
        routes.MapGet(WatchdogRoutes.Boot, Route(guard, BootAsync));
        return routes;
    }

    // A RequestDelegate keeps the routes free of reflection (the project is AOT compatible).
    private static RequestDelegate Route(
        Func<HttpContext, Func<HttpContext, PrincipalRef, Task<IResult>>, Task<IResult>> guard,
        Func<HttpContext, Task<IResult>> run) =>
        async http => await (await guard(http, (h, principal) =>
            MayRead(principal) ? run(h) : Task.FromResult(Error(StatusCodes.Status403Forbidden, MonitorErrors.Denied)))
            .ConfigureAwait(false)).ExecuteAsync(http).ConfigureAwait(false);

    private static bool MayRead(PrincipalRef principal) =>
        string.Equals(principal.Kind, _ownerKind, StringComparison.Ordinal) || string.Equals(principal.Kind, _humanKind, StringComparison.Ordinal);

    private static Task<IResult> StateAsync(HttpContext http)
    {
        if (http.RequestServices.GetService<IWatchdogReader>() is not { } reader)
        {
            return Task.FromResult(Error(StatusCodes.Status503ServiceUnavailable, MonitorErrors.Unavailable));
        }

        var registry = http.RequestServices.GetService<WatchdogRegistry>();
        var report = reader.Check();
        var rows = report.States
            .Select(s => new WatchdogRowDto(
                s.ServiceId, s.InstanceId, s.Liveness.ToString().ToLowerInvariant(), s.LastKickAt, s.Version,
                s.SilentForSeconds, s.TimeoutSeconds, registry?.IsCritical(s.ServiceId) ?? false))
            .ToArray();
        return Task.FromResult(Results.Json(new WatchdogStateDto(rows, report.CheckedAt), MonitorJsonContext.Default.WatchdogStateDto));
    }

    private static Task<IResult> VersionsAsync(HttpContext http)
    {
        if (http.RequestServices.GetService<IWatchdogReader>() is not { } reader)
        {
            return Task.FromResult(Error(StatusCodes.Status503ServiceUnavailable, MonitorErrors.Unavailable));
        }

        var versions = reader.FleetVersions().ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);
        return Task.FromResult(Results.Json(new WatchdogVersionsDto(versions), MonitorJsonContext.Default.WatchdogVersionsDto));
    }

    private static Task<IResult> BootAsync(HttpContext http) =>
        // The boot report types and source (doc 75 section 5.1) are not built, so there is nothing to read.
        Task.FromResult(Error(StatusCodes.Status503ServiceUnavailable, MonitorErrors.Unavailable));

    private static IResult Error(int status, string code) =>
        Results.Json(new MonitorErrorDto(code), MonitorJsonContext.Default.MonitorErrorDto, statusCode: status);
}
