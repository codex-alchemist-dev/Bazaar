using Bazaar.Server.Modules.Health;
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
    }
}
