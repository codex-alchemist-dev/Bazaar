using Cdax.Blob;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Blobs;

/// <summary>Registration of the filesystem blob store provider (DECISIONS-LOG round 40).</summary>
public static class BlobsFileSystemServiceCollectionExtensions
{
    /// <summary>
    /// Adds the filesystem <see cref="IBlobStore"/>, bound from the <c>Bazaar:Http</c> keys (<c>BlobRoot</c>,
    /// <c>MaxActiveUploadsPerPrincipal</c>, <c>UploadTtlHours</c>). Every registration is TryAdd, so a host or test may replace one.
    /// </summary>
    public static IServiceCollection AddBazaarBlobFileSystem(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        var section = configuration.GetSection(BlobStoreOptions.SectionName);
        var options = new BlobStoreOptions { BlobRoot = section["BlobRoot"] };
        if (int.TryParse(section["MaxActiveUploadsPerPrincipal"], out var active)) options.MaxActiveUploadsPerPrincipal = active;
        if (int.TryParse(section["UploadTtlHours"], out var ttl)) options.UploadTtlHours = ttl;
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton(options);
        services.TryAddSingleton<IBlobStore>(sp => new FileBlobStore(
            new Cdax.Blob.BlobStoreOptions
            {
                RootDirectory = sp.GetRequiredService<BlobStoreOptions>().ResolveBlobRoot(),
                MaxActiveUploadsPerPrincipal = options.MaxActiveUploadsPerPrincipal,
                UploadTtlHours = options.UploadTtlHours,
            },
            sp.GetRequiredService<TimeProvider>()));
        return services;
    }
}
