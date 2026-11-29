using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Bazaar.Server.Blobs;

/// <summary>
/// Fails host startup when no <see cref="Bazaar.Server.Blobs.Abstractions.IBlobStore"/> provider is composed. The read-access check is
/// resolved lazily, so without this a missing provider would only show on the first blob request (DECISIONS-LOG round 40).
/// </summary>
public sealed class BlobStoreProviderCheck(IServiceProvider services) : IHostedService
{
    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (services.GetService<IBlobStore>() is null)
        {
            throw new InvalidOperationException(
                "No blob store provider is installed. Compose Bazaar.Server.Blobs.FileSystem (AddBazaarBlobFileSystem) or another IBlobStore provider.");
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
