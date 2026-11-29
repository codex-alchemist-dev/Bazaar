using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Bazaar.Server.Blobs;

/// <summary>Registration of the Postgres GC-links provider for the blob module (doc 04, SQL-backed module stores).</summary>
public static class BlobsPostgresServiceCollectionExtensions
{
    /// <summary>
    /// Replaces the GC links with <see cref="PgBlobGcLinks"/> when a <see cref="NpgsqlDataSource"/> is registered. Without one the
    /// neutral <see cref="NoBlobGcLinks"/> stays, so reads fail closed to the uploader. Replace makes the order of calls irrelevant.
    /// </summary>
    public static IServiceCollection AddBazaarBlobsPostgres(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.Replace(ServiceDescriptor.Singleton<IBlobGcLinks>(sp => sp.GetService<NpgsqlDataSource>() is { } data
            ? new PgBlobGcLinks(data)
            : new NoBlobGcLinks()));
        return services;
    }
}
