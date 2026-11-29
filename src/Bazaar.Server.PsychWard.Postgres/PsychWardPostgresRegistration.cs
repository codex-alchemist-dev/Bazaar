using Bazaar.Server.PsychWard.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Bazaar.Server.PsychWard.Postgres;

/// <summary>Composition for the Postgres side of the Psych Ward: stores, the owner and agent directory, and the migrations.</summary>
public static class PsychWardPostgresRegistration
{
    /// <summary>
    /// Replaces the in-memory stores of <c>AddBazaarPsychWard</c> with the Postgres stores (<c>ward_stay</c>, <c>vent</c>,
    /// <c>human</c> and <c>agent</c>). The container must hold an <c>NpgsqlDataSource</c> (no silent in-memory fallback). Call it
    /// before or after <c>AddBazaarPsychWard</c>; the replacements win either way. Migrations are read from this assembly
    /// (<c>Sql/components/psych_ward</c>).
    /// </summary>
    public static IServiceCollection AddBazaarPsychWardPostgres(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.Replace(ServiceDescriptor.Singleton<IWardStayStore>(sp =>
            new PgWardStayStore(sp.GetRequiredService<NpgsqlDataSource>())));
        services.Replace(ServiceDescriptor.Singleton<IVentStore>(sp =>
            new PgVentStore(sp.GetRequiredService<NpgsqlDataSource>())));
        services.Replace(ServiceDescriptor.Singleton<IWardOwnerSource>(sp =>
            new PgWardOwnerSource(sp.GetRequiredService<NpgsqlDataSource>())));
        services.Replace(ServiceDescriptor.Singleton<IWardPrincipalDirectory>(sp =>
            new PgWardPrincipalDirectory(sp.GetRequiredService<NpgsqlDataSource>(), sp.GetRequiredService<IWardOwnerSource>())));
        return services;
    }
}
