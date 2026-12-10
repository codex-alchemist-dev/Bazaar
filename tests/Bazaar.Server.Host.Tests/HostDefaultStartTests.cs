using Bazaar.Server.Host.Composition;
using Bazaar.Server.Host.Startup;
using Bazaar.Server.Secrets;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Bazaar.Server.Host.Tests;

/// <summary>
/// A default start (no installed-modules.json, no component settings) builds the real host graph and resolves the database connection
/// with its secret resolver, and <c>migrate</c> reads the same configuration sources as the host (BAZAAR-COMPONENTS section 3.1, doc 03).
/// </summary>
public sealed class HostDefaultStartTests
{
    private const string _dbEnv = "BAZAAR_HOST_NOSECRETS_TEST_DB";

    private static ServiceProvider Build(string? secretsEnabled)
    {
        Environment.SetEnvironmentVariable(_dbEnv, "Host=localhost;Database=unused");
        var builder = Microsoft.Extensions.Hosting.Host.CreateApplicationBuilder();
        var values = new Dictionary<string, string?>
        {
            ["Bazaar:Host:DataVolume:DevOptOut"] = "true",
            ["Bazaar:Host:DataRoot"] = Path.Combine(Path.GetTempPath(), "bazaar-host-nosecrets-" + Guid.NewGuid().ToString("N")),
            ["Bazaar:Host:DatabaseConnectionReference"] = "env:" + _dbEnv,
        };
        if (secretsEnabled is not null)
        {
            values["Cdax:Modules:secrets:Enabled"] = secretsEnabled;
        }

        builder.Configuration.AddInMemoryCollection(values);
        builder.Services.AddBazaarHostApplication(builder.Configuration);
        return builder.Services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
    }

    [Fact]
    public async Task The_database_connection_and_secret_resolver_resolve_with_defaults()
    {
        await using var sp = Build(null);
        Assert.NotNull(sp.GetRequiredService<ISecretResolver>());
        Assert.NotNull(sp.GetRequiredService<HostDatabaseConnection>());
    }

    [Fact]
    public void Migrate_reads_the_same_unprefixed_environment_variables_as_the_host()
    {
        const string name = "Bazaar__Host__DatabaseConnectionReference";
        Environment.SetEnvironmentVariable(name, "env:SOME_REFERENCE");
        try
        {
            var configuration = HostConfigurationSetup.Build([]);
            Assert.Equal("env:SOME_REFERENCE", configuration["Bazaar:Host:DatabaseConnectionReference"]);
        }
        finally
        {
            Environment.SetEnvironmentVariable(name, null);
        }
    }

    [Fact]
    public void Migrate_reads_the_install_set_file_like_the_host()
    {
        var dir = Path.Combine(Path.GetTempPath(), "bazaar-migrate-cfg-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        const string name = "Bazaar__Ops__DataDirectory";
        Environment.SetEnvironmentVariable(name, dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "installed-modules.json"), "{\"revision\":1,\"modules\":{\"some-module\":false}}");
            var configuration = HostConfigurationSetup.Build([]);
            Assert.Equal("False", configuration["Cdax:Modules:some-module:Enabled"], ignoreCase: true);
        }
        finally
        {
            Environment.SetEnvironmentVariable(name, null);
            Directory.Delete(dir, recursive: true);
        }
    }
}
