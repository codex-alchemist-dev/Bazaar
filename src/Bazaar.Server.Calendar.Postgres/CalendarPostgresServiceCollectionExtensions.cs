using Bazaar.Server.Gc.Body;
using Bazaar.Server.Portability.Personal;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Bazaar.Server.Calendar.Postgres;

/// <summary>Registers the Postgres calendar store.</summary>
public static class CalendarPostgresServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="CalendarRepository"/> as <see cref="ICalendarEventStore"/> (TryAdd). The Company Calendar service needs this
    /// store; it needs an <c>NpgsqlDataSource</c> in the container.
    /// </summary>
    public static IServiceCollection AddBazaarCalendarPostgres(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<CalendarRepository>();
        services.TryAddSingleton<ICalendarEventStore>(sp => sp.GetRequiredService<CalendarRepository>());
        // The personal-field export reads the sealed titles through this contributor (doc 14); it opens through the host's body codec.
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IPersonalFieldContributor, CalendarPersonalFieldContributor>(sp =>
            new CalendarPersonalFieldContributor(sp.GetRequiredService<NpgsqlDataSource>(), sp.GetRequiredService<IGcBodyCodec>())));
        return services;
    }
}
