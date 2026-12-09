using Bazaar.Server.Portability.Personal;
using Bazaar.Server.Identity.Kek;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Bazaar.Server.Mirror.Postgres;

/// <summary>Registers the Postgres Mirror store and the person-key cipher over the unavailable defaults.</summary>
public static class MirrorPostgresServiceCollectionExtensions
{
    /// <summary>
    /// Replaces the Mirror defaults with the Postgres store (doc 26 section 5). With a database the cipher is the owner's person key under the
    /// KEK (doc 04, doc 26 C01). Without the KEK there is no cipher and the store refuses to run (fail closed). With no database at all, the
    /// fail-closed Unavailable store is used and health names the gap (owner, 2026-12-06). Needs an <c>NpgsqlDataSource</c> and, for the cipher, an <see cref="IKekProvider"/> in the container.
    /// </summary>
    public static IServiceCollection AddBazaarMirrorPostgres(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.Replace(ServiceDescriptor.Singleton<IMirrorCipher>(sp =>
            sp.GetService<NpgsqlDataSource>() is { } ds && sp.GetService<IKekProvider>() is { } kek
                ? new PersonKeyMirrorCipher(ds, kek)
                : new UnavailableMirrorCipher()));
        services.Replace(ServiceDescriptor.Singleton<IMirrorStore>(sp =>
            sp.GetService<NpgsqlDataSource>() is { } ds
                ? new PostgresMirrorStore(ds, sp.GetRequiredService<IMirrorCipher>())
                : new UnavailableMirrorStore(MirrorDegradation.Report(sp, "store"))));
        // The personal-field export reads the sealed rows through this contributor (doc 14); with no database there is nothing to read.
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IPersonalFieldContributor, MirrorPersonalFieldContributor>(sp =>
            new MirrorPersonalFieldContributor(sp.GetRequiredService<NpgsqlDataSource>(), sp.GetRequiredService<IMirrorCipher>())));
        return services;
    }
}
