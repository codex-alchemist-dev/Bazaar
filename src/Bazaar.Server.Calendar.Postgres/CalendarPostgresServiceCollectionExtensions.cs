using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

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
        return services;
    }
}
