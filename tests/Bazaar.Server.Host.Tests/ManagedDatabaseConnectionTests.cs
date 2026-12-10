using Bazaar.Host.Database.Postgres;
using Bazaar.Server.DatabaseConnection;
using Bazaar.Server.Host.Startup;
using Bazaar.Server.Secrets;
using Npgsql;

namespace Bazaar.Server.Host.Tests;

public sealed class ManagedDatabaseConnectionTests
{
    [Fact]
    public async Task The_host_data_source_is_built_from_the_connection_source()
    {
        await using var database = new HostDatabaseConnection(
            new FixedSource("Host=127.0.0.1;Port=54320;Username=bazaar_admin;Password=x;Database=postgres"),
            new PostgresDatabaseComponent());

        var source = await database.GetAsync(TestContext.Current.CancellationToken);

        Assert.Equal(54320, new NpgsqlConnectionStringBuilder(source.ConnectionString).Port);
    }

    [Fact]
    public async Task The_data_source_is_built_once_and_its_lease_ends_with_the_connection()
    {
        var source = new FixedSource("Host=127.0.0.1;Port=54320;Username=u;Password=p;Database=d");
        await using (var database = new HostDatabaseConnection(source, new PostgresDatabaseComponent()))
        {
            var first = await database.GetAsync(TestContext.Current.CancellationToken);
            var second = await database.GetAsync(TestContext.Current.CancellationToken);
            Assert.Same(first, second);
        }

        Assert.Equal(1, source.Acquired);
        Assert.Equal(1, source.Released);
    }

    [Fact]
    public async Task The_external_source_resolves_the_secret_reference()
    {
        var resolver = new CountingResolver();
        await using var database = new HostDatabaseConnection(new ExternalHostConnectionSource("env:DB", resolver), new PostgresDatabaseComponent());

        await database.GetAsync(TestContext.Current.CancellationToken);

        Assert.Equal(1, resolver.Calls);
    }

    private sealed class FixedSource(string connectionString) : IHostConnectionSource
    {
        public int Acquired { get; private set; }

        public int Released { get; private set; }

        public ValueTask<HostConnectionLease> AcquireAsync(CancellationToken cancellationToken)
        {
            Acquired++;
            return ValueTask.FromResult(new HostConnectionLease(connectionString, () =>
            {
                Released++;
                return ValueTask.CompletedTask;
            }));
        }
    }

    private sealed class CountingResolver : ISecretResolver
    {
        public int Calls { get; private set; }

        public bool CanResolve(string reference) => true;

        public ValueTask<string> ResolveAsync(string reference, CancellationToken cancellationToken)
        {
            Calls++;
            return ValueTask.FromResult("Host=localhost;Port=5432;Username=u;Password=p;Database=d");
        }
    }
}
