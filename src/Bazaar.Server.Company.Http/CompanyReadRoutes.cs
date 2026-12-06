using Bazaar.Contracts.Gc;
using Bazaar.Server.Agents.Data;
using Bazaar.Server.Calendar;
using Bazaar.Server.Health;
using Bazaar.Server.Http.Auth;
using Bazaar.Server.Interrupts;
using Bazaar.Server.Observatory;
using Bazaar.Server.Org;
using Bazaar.Server.Settings;
using Cdax.Settings;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Company.Http;

/// <summary>
/// Maps the Company pane read routes (doc 24 section 5) behind the HTTP surface guard (bearer, rate bucket).
/// The Org directory lists agent names from the Agents module; no project registry exists yet, so no project names are listed.
/// </summary>
public static class CompanyReadRoutes
{
    private const string _timezoneItem = "bazaar.calendar.display_timezone";
    private const string _viewerItem = "bazaar.calendar.viewer";
    private const string _interruptViewerItem = "bazaar.interrupts.viewer";

    public static IEndpointRouteBuilder MapBazaarCompanyReadRoutes(this IEndpointRouteBuilder routes)
    {
        routes.MapCompanyOrg(HttpCallerGuard.GuardAsync);
        // Org writes change who reports to whom and who is on loan, so only the company owner may write (doc 24 section 2).
        routes.MapCompanyOrgWrites(GuardOrgWriteAsync);
        routes.MapCompanyCalendar(GuardCalendarAsync);
        // Owner writes: the guard runs the owner check and registers the owner as the calendar viewer, so the module can name the actor.
        routes.MapCompanyCalendarWrites(GuardCalendarOwnerAsync);
        // The dashboard card and the GC cost chip (doc 23, Client views). Agent activity is visible to every surface caller in v1.
        routes.MapCompanyObservatory(HttpCallerGuard.GuardAsync);
        routes.MapBazaarProjectHealth(HttpCallerGuard.GuardAsync);
        // Pushing raw reports changes the numbers the panel shows, so only the company owner's token may do it.
        routes.MapBazaarProjectHealthReports(GuardOwnerAsync);
        routes.MapCompanyInterrupts(GuardInterruptsAsync);
        // Owner producer: the guard registers the viewer, and the module refuses anyone who is not the company owner with 403.
        routes.MapCompanyInterruptsWrite(GuardInterruptsAsync);
        return routes;
    }

    /// <summary>Registers the per-request calendar options; the setting is read after the guard passes, so a refusal costs nothing.</summary>
    public static IServiceCollection AddBazaarCompanyReadOptions(this IServiceCollection services)
    {
        services.AddHttpContextAccessor();
        // The retention sweep reads metrics.raw_retention_days; the last registration wins over the module's configuration default.
        services.AddSingleton<IRawRetentionSource>(sp => sp.GetService<ISettingStore>() is { } store
            ? new SettingRawRetentionSource(store)
            : new FixedRawRetentionSource(RawRetention.DefaultDays));
        // Without the Agents module the org directory lists nobody instead of failing.
        services.TryAddSingleton<IAgentDirectoryReader>(sp => sp.GetService<IAgentStore>() is { } store ? store : new EmptyAgentDirectory());
        services.AddScoped(sp =>
            sp.GetRequiredService<IHttpContextAccessor>().HttpContext?.Items[_timezoneItem] as CalendarReadOptions ?? new CalendarReadOptions());
        services.AddScoped(sp =>
            sp.GetRequiredService<IHttpContextAccessor>().HttpContext?.Items[_viewerItem] as CalendarViewer ?? CalendarViewer.Anonymous);
        services.AddScoped(sp =>
            sp.GetRequiredService<IHttpContextAccessor>().HttpContext?.Items[_interruptViewerItem] as InterruptViewer ?? InterruptViewer.Anonymous);
        return services;
    }

    private static async ValueTask<IResult?> GuardOwnerAsync(HttpContext http)
    {
        var (principal, failure) = await HttpCallerGuard.AuthenticateAsync(http);
        if (failure is not null)
        {
            return failure;
        }

        return principal is { Kind: "owner" }
            ? null
            : Results.Json(new { error = "owner_only" }, statusCode: StatusCodes.Status403Forbidden);
    }

    /// <summary>The owner guard, plus the owner's Org actor for the module. A principal that does not resolve gets no actor, so the module refuses it.</summary>
    private static async ValueTask<IResult?> GuardOrgWriteAsync(HttpContext http)
    {
        var (principal, failure) = await HttpCallerGuard.AuthenticateAsync(http);
        if (failure is not null)
        {
            return failure;
        }

        if (principal is not { Kind: "owner" } owner)
        {
            return Results.Json(new { error = "owner_only" }, statusCode: StatusCodes.Status403Forbidden);
        }

        http.Items[OrgWriteRoutes.ActorItem] = new OrgActor(AuthorKind.Owner, owner.Id);
        return null;
    }

    private static async ValueTask<IResult?> GuardInterruptsAsync(HttpContext http)
    {
        var (principal, failure) = await HttpCallerGuard.AuthenticateAsync(http);
        if (failure is not null)
        {
            return failure;
        }

        http.Items[_interruptViewerItem] = principal is { } p ? new InterruptViewer(p.Id, p.Kind == "owner") : InterruptViewer.Anonymous;
        return null;
    }

    private static async ValueTask<IResult?> GuardCalendarOwnerAsync(HttpContext http)
    {
        var (principal, failure) = await HttpCallerGuard.AuthenticateAsync(http);
        if (failure is not null)
        {
            return failure;
        }

        if (principal is not { Kind: "owner" } owner)
        {
            return Results.Json(new { error = "owner_only" }, statusCode: StatusCodes.Status403Forbidden);
        }

        http.Items[_viewerItem] = new CalendarViewer(owner.Id, true);
        return null;
    }

    private static async ValueTask<IResult?> GuardCalendarAsync(HttpContext http)
    {
        var (principal, failure) = await HttpCallerGuard.AuthenticateAsync(http);
        if (failure is not null)
        {
            return failure;
        }

        var mode = await http.RequestServices.GetRequiredService<ISettingStore>()
            .GetAsync(CalendarSettings.DisplayTimezoneKey, cancellationToken: http.RequestAborted);
        http.Items[_timezoneItem] = new CalendarReadOptions(mode);
        // The calendar viewer comes from the authenticated principal; anything else is the anonymous viewer, which sees public titles only.
        http.Items[_viewerItem] = principal is { } p ? new CalendarViewer(p.Id, p.Kind == "owner") : CalendarViewer.Anonymous;
        return null;
    }

    private sealed class EmptyAgentDirectory : IAgentDirectoryReader
    {
        public Task<IReadOnlyList<AgentListing>> ListActiveAgentsAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<AgentListing>>([]);
    }
}
