using Cdax.Notifications;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Notifications.Postgres;

public static class NotificationsPostgresRegistration
{
    /// <summary>
    /// Registers the durable receipt store over <c>notification_receipt</c>. The host must register an <c>NpgsqlDataSource</c> first.
    /// The registration is TryAdd, so a test can substitute a store before this call.
    /// </summary>
    public static IServiceCollection AddNotificationsPostgres(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IReceiptStore, PostgresReceiptStore>();
        return services;
    }
}
