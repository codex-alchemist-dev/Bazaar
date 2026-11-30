using Bazaar.Server.Mail.Quarantine;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Mail.Postgres;

/// <summary>Registers the Postgres mail quarantine store.</summary>
public static class MailPostgresServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="PostgresMailQuarantineStore"/> as <see cref="IMailQuarantineStore"/> (TryAdd). It needs an
    /// <c>NpgsqlDataSource</c> in the container and the <c>mail</c> migration 0022.
    /// </summary>
    public static IServiceCollection AddBazaarMailPostgres(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IMailQuarantineStore, PostgresMailQuarantineStore>();
        return services;
    }
}
