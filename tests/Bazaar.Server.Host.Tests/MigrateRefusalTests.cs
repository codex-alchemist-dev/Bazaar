using Bazaar.Server.Host.Startup;
using Microsoft.Extensions.Configuration;

namespace Bazaar.Server.Host.Tests;

/// <summary>Chaos finding A4 for the migrate subcommand; needs no database, since the point is a database that is not there.</summary>
public sealed class MigrateRefusalTests
{
    private const string _envName = "BAZAAR_HOST_TEST_DEAD_DB";

    private static IConfiguration Config() => new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
    {
        ["Bazaar:Host:DataVolume:DevOptOut"] = "true",
        ["Bazaar:Host:DataRoot"] = Path.Combine(Path.GetTempPath(), "bazaar-host-test-" + Guid.NewGuid().ToString("N")),
        ["Bazaar:Host:DatabaseConnectionReference"] = "env:" + _envName,
    }).Build();

    [Fact]
    public async Task An_unreachable_database_is_refused_with_one_safe_line()
    {
        // Chaos finding A4: taking the lock against a dead database used to escape as an unhandled exception.
        var previous = Environment.GetEnvironmentVariable(_envName);
        Environment.SetEnvironmentVariable(_envName, "Host=127.0.0.1;Port=1;Username=u;Password=secretpw;Database=d;Timeout=2;Pooling=false");
        try
        {
            var output = new StringWriter();
            var code = await MigrateSubcommand.RunAsync([], output, Config(), TestContext.Current.CancellationToken);

            Assert.Equal(1, code);
            Assert.Contains("migrate refused:", output.ToString(), StringComparison.Ordinal);
            Assert.DoesNotContain("secretpw", output.ToString(), StringComparison.Ordinal);
        }
        finally
        {
            Environment.SetEnvironmentVariable(_envName, previous);
        }
    }
}
