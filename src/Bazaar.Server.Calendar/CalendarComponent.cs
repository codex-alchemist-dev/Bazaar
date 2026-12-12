using Bazaar.Server.Modules.Health;
using Bazaar.Server.WorkLife;
using Bazaar.Server.WorkLife.Scheduler.Abstractions;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Calendar;

/// <summary>
/// The Company Calendar module (docs/design/24 section 4). Registers the writer, which depends on the event store and the GC
/// components. The store is the Postgres provider's (<c>AddBazaarCalendarPostgres</c>, Bazaar.Server.Calendar.Postgres). Host
/// composition maps <c>POST /company/calendar</c> with <see cref="CalendarReadRoute.MapCompanyCalendar"/>.
/// </summary>
public sealed class CalendarComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "calendar",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: ["gc"],
        Provides: ["feature:company-calendar"],
        Description: "Company calendar. Writes calendar events through the event store, backed by the group chat log.",
        Tags: ["calendar", "company"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);

        services.TryAddSingleton<ICalendarService, CalendarService>();
        // The shift scheduler reads vacation blocks through this port (doc 09 WP8). It needs the event store, which is the Postgres provider's.
        services.TryAddSingleton<IAgentCalendarEvents>(sp => sp.GetService<ICalendarEventStore>() is { } store
            ? new CalendarAgentEvents(store)
            : NoAgentCalendarEvents.Instance);
    }
}

/// <summary>The calendar of a host without an event store: no agent has an event.</summary>
internal sealed class NoAgentCalendarEvents : IAgentCalendarEvents
{
    public static NoAgentCalendarEvents Instance { get; } = new();

    public ValueTask<IReadOnlyDictionary<Guid, IReadOnlyList<CalendarEvent>>> ListForAsync(
        IReadOnlyCollection<Guid> agentIds, DateTimeOffset now, CancellationToken ct) =>
        ValueTask.FromResult<IReadOnlyDictionary<Guid, IReadOnlyList<CalendarEvent>>>(new Dictionary<Guid, IReadOnlyList<CalendarEvent>>());
}
