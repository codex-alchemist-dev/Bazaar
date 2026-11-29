using Bazaar.Server.WebAdmin;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.MemberRoster;

public static class MemberRosterRegistration
{
    /// <summary>
    /// Registers <see cref="IAdminMemberRoster"/> over <see cref="IMemberRowSource"/>. The row source comes from a provider (AddBazaarMemberRosterPostgres in
    /// Bazaar.Server.MemberRoster.Postgres), resolved on first use, so a missing provider fails only when the members list is read.
    /// </summary>
    public static IServiceCollection AddBazaarMemberRoster(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IAdminMemberRoster>(sp => new AdminMemberRoster(sp.GetRequiredService<IMemberRowSource>()));
        return services;
    }
}
