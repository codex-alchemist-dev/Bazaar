using Bazaar.Server.WebAdmin;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.AuditReader;

public static class AuditReaderRegistration
{
    /// <summary>
    /// Registers <see cref="IAdminAuditReader"/> over <see cref="IAuditRowSource"/>. The row source is the Postgres provider's
    /// (<c>AddBazaarAuditReaderPostgres</c>, Bazaar.Server.AuditReader.Postgres).
    /// </summary>
    public static IServiceCollection AddBazaarAuditReader(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IAdminAuditReader>(sp => new AdminAuditReader(sp.GetRequiredService<IAuditRowSource>()));
        return services;
    }
}
