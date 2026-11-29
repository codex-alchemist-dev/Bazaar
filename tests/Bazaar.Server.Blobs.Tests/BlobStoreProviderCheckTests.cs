using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Bazaar.Server.Blobs.Tests;

/// <summary>Host startup refuses to run blobs without a store provider (DECISIONS-LOG round 40).</summary>
public class BlobStoreProviderCheckTests
{
    private static IConfiguration Config() => new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?> { ["Bazaar:Http:BlobRoot"] = Path.Combine(Path.GetTempPath(), "bazaar-blob-check-" + Guid.NewGuid().ToString("N")) })
        .Build();

    [Fact]
    public async Task Startup_fails_with_a_clear_message_when_no_store_provider_is_composed()
    {
        var services = new ServiceCollection();
        services.AddBazaarBlobs();
        using var sp = services.BuildServiceProvider();

        var check = sp.GetServices<IHostedService>().OfType<BlobStoreProviderCheck>().Single();
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => check.StartAsync(CancellationToken.None));
        Assert.Contains("AddBazaarBlobFileSystem", ex.Message);
    }

    [Fact]
    public async Task Startup_succeeds_when_the_filesystem_provider_is_composed()
    {
        var services = new ServiceCollection();
        services.AddBazaarBlobs();
        services.AddBazaarBlobFileSystem(Config());
        using var sp = services.BuildServiceProvider();

        var check = sp.GetServices<IHostedService>().OfType<BlobStoreProviderCheck>().Single();
        await check.StartAsync(CancellationToken.None);
    }
}
