using Bazaar.Server.Gc.Read;
using Cdax.Blob;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace Bazaar.Server.Blobs;

/// <summary>
/// Registration of the neutral blob module (doc 02 blob surface, doc 01 viewer rules). It registers no store: the host composes a
/// store provider (<c>AddBazaarBlobFileSystem</c>) and the read-access check resolves it lazily.
/// </summary>
public static class BlobsServiceCollectionExtensions
{
    /// <summary>
    /// Adds the read-access check. GC links default to none; the Postgres provider (<c>AddBazaarBlobsPostgres</c>) replaces them. <see cref="IGcReadAccess"/>
    /// is optional and its absence fails closed (uploader-only reads). Every registration is TryAdd, so a host or test may replace one.
    /// </summary>
    public static IServiceCollection AddBazaarBlobs(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IBlobGcLinks, NoBlobGcLinks>();
        services.AddHostedService<BlobStoreProviderCheck>();
        services.TryAddSingleton<IBlobReadAccess>(sp => new BlobReadAccess(sp.GetRequiredService<IBlobStore>(), sp.GetRequiredService<IBlobGcLinks>(), sp.GetService<IGcReadAccess>()));
        // The snapshot of a blob attachment on gc.send (doc 01, snapshot resolvers); the GC module never references this project.
        services.TryAddEnumerable(ServiceDescriptor.Singleton<Bazaar.Server.Gc.Refs.IEntryRefSnapshotResolver, BlobRefSnapshotResolver>());
        return services;
    }
}
