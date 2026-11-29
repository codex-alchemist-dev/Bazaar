using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Bazaar.Server.Blobs.Tests;

/// <summary>The Postgres GC-links provider replaces the neutral default only when a data source is composed.</summary>
public class BlobGcLinksProviderTests
{
    [Fact]
    public void Without_a_data_source_the_links_stay_neutral_and_fail_closed()
    {
        var services = new ServiceCollection();
        services.AddBazaarBlobs();
        services.AddBazaarBlobsPostgres();
        using var sp = services.BuildServiceProvider();
        Assert.IsType<NoBlobGcLinks>(sp.GetRequiredService<IBlobGcLinks>());
    }

    [Fact]
    public void With_a_data_source_the_postgres_provider_is_used_regardless_of_call_order()
    {
        var services = new ServiceCollection();
        services.AddBazaarBlobsPostgres();
        services.AddBazaarBlobs();
        services.AddSingleton(NpgsqlDataSource.Create("Host=localhost;Database=unused"));
        using var sp = services.BuildServiceProvider();
        Assert.IsType<PgBlobGcLinks>(sp.GetRequiredService<IBlobGcLinks>());
    }
}
