using Bazaar.Server.Gc.Read;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Npgsql;

namespace Bazaar.Server.Blobs;

/// <summary>
/// Registration of the neutral blob module (doc 02 blob surface, doc 01 viewer rules). It registers no store: the host composes a
/// store provider (<c>AddBazaarBlobFileSystem</c>) and the read-access check resolves it lazily.
/// </summary>
public static class BlobsServiceCollectionExtensions
{
    /// <summary>
    /// Adds the read-access check and the GC links. <see cref="IGcReadAccess"/> and <see cref="NpgsqlDataSource"/> are optional and their
    /// absence fails closed (uploader-only reads). Every registration is TryAdd, so a host or test may replace one.
    /// </summary>
    public static IServiceCollection AddBazaarBlobs(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IBlobGcLinks>(sp => sp.GetService<NpgsqlDataSource>() is { } data ? new PgBlobGcLinks(data) : new NoBlobGcLinks());
        services.AddHostedService<BlobStoreProviderCheck>();
        services.TryAddSingleton<IBlobReadAccess>(sp => new BlobReadAccess(sp.GetRequiredService<IBlobStore>(), sp.GetRequiredService<IBlobGcLinks>(), sp.GetService<IGcReadAccess>()));
        return services;
    }
}
