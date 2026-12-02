using Bazaar.Server.Host.Startup;
using Bazaar.Testing.Postgres;
using Microsoft.Extensions.Configuration;

namespace Bazaar.Server.Host.Tests;

/// <summary>
/// A migrated test database for the tests that resolve the whole host graph. Resolving it reads the price table, the embedding
/// setting and similar rows, so a database name that does not exist (the old "Database=unused") fails with 3D000 as soon as a real
/// PostgreSQL answers on the default port. The database is created from <c>BAZAAR_TEST_PG</c> and migrated with the host's own
/// <c>migrate</c>; without a PostgreSQL the tests skip, like the other database tests in this project.
/// </summary>
public sealed class MigratedGraphDb : PgFixture, IAsyncLifetime
{
    private const string _envName = "BAZAAR_GRAPH_MIGRATE_DB";

    public static bool Unsupported => PgSource.IsUnsupportedHost;

    public override async ValueTask InitializeAsync()
    {
        if (PgSource.IsUnsupportedHost)
        {
            return;
        }

        await base.InitializeAsync();
        Environment.SetEnvironmentVariable(_envName, ConnectionString);
        try
        {
            var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Bazaar:Host:DataVolume:DevOptOut"] = "true",
                ["Bazaar:Host:DataRoot"] = Path.Combine(Path.GetTempPath(), "bazaar-graph-migrate-" + Guid.NewGuid().ToString("N")),
                ["Bazaar:Host:DatabaseConnectionReference"] = "env:" + _envName,
            }).Build();
            var output = new StringWriter();
            var code = await MigrateSubcommand.RunAsync([], output, configuration, TestContext.Current.CancellationToken);
            Assert.True(code == 0, "migrate failed: " + output);
        }
        finally
        {
            Environment.SetEnvironmentVariable(_envName, null);
        }
    }
}
