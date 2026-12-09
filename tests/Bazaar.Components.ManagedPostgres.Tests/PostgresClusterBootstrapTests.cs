using Bazaar.Components.ManagedPostgres.Bundle;
using Bazaar.Components.ManagedPostgres.Secrets;
using Bazaar.Server.DataVolume;
using Microsoft.Extensions.Options;

namespace Bazaar.Components.ManagedPostgres.Tests;

public sealed class PostgresClusterBootstrapTests : IDisposable
{
    private const string _controlData =
        "pg_control version number:            1800\n" +
        "Catalog version number:               202509101\n" +
        "Database system identifier:           7512345678901234567\n" +
        "Database cluster state:               shut down\n";

    private readonly string _root = ProcessTestSupport.NewTempDirectory();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private ManagedPostgresOptions Options() => new()
    {
        Mode = DatabaseMode.Managed,
        BundleRoot = Path.Combine(_root, "bundle"),
        DataRoot = Path.Combine(_root, "unused"),
    };

    private static FakePostgresCommandRunner Runner(string identifierLine = "7512345678901234567") => new()
    {
        OnRun = (file, args) => Path.GetFileNameWithoutExtension(file) == "pg_controldata"
            ? new PostgresCommandResult(0, _controlData.Replace("7512345678901234567", identifierLine, StringComparison.Ordinal))
            : FakePostgresCommandRunner.SeedInitDb(file, args),
    };

    [Theory]
    [InlineData(_controlData, "7512345678901234567")]
    [InlineData("Database system identifier:7000\r\n", "7000")]
    public void The_identifier_line_is_parsed(string output, string expected)
    {
        Assert.True(PgControlData.TryParseSystemIdentifier(output, out var id));
        Assert.Equal(expected, id);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("pg_control version number: 1800\n")]
    [InlineData("Database system identifier:   \n")]
    [InlineData("Database system identifier: abc\n")]
    public void Output_without_a_numeric_identifier_does_not_parse(string? output) =>
        Assert.False(PgControlData.TryParseSystemIdentifier(output, out _));

    [Fact]
    public async Task A_missing_cluster_is_created_once_and_its_identifier_returned()
    {
        var runner = Runner();
        var store = new MemoryStore();
        var dataRoot = Path.Combine(_root, "data");
        var bootstrap = new PostgresClusterBootstrap(Options(), runner, store, ProcessTestSupport.Restrictor);

        var first = await bootstrap.EnsureClusterAsync(dataRoot, Ct);
        var second = await bootstrap.EnsureClusterAsync(dataRoot, Ct);

        Assert.Equal("7512345678901234567", first);
        Assert.Equal(first, second);
        Assert.Single(runner.Runs, run => Path.GetFileNameWithoutExtension(run.FileName) == "initdb");
        Assert.Equal(2, runner.Runs.Count(run => Path.GetFileNameWithoutExtension(run.FileName) == "pg_controldata"));
        Assert.NotNull(store.Password);
        var data = new BundleLayout(Options().BundleRoot, dataRoot).Resolve(Options().Major).DataDirectory;
        Assert.True(File.Exists(Path.Combine(data, "PG_VERSION")));
        Assert.Contains(runner.Runs, run => run.Arguments.Contains(data));
    }

    [Fact]
    public async Task A_failing_pg_controldata_is_an_error()
    {
        var runner = new FakePostgresCommandRunner
        {
            OnRun = (file, args) => Path.GetFileNameWithoutExtension(file) == "pg_controldata"
                ? new PostgresCommandResult(1, "boom")
                : FakePostgresCommandRunner.SeedInitDb(file, args),
        };

        await Assert.ThrowsAsync<PostgresProcessException>(() => new PostgresClusterBootstrap(Options(), runner, new MemoryStore(), ProcessTestSupport.Restrictor).EnsureClusterAsync(Path.Combine(_root, "data"), Ct));
    }

    [Fact]
    public async Task The_host_refuses_a_cluster_that_is_not_the_recorded_one()
    {
        var options = Options();
        options.DataRoot = Path.Combine(_root, "data");
        var data = new BundleLayout(options.BundleRoot, options.DataRoot).Resolve(options.Major).DataDirectory;
        Directory.CreateDirectory(data);
        ProcessTestSupport.MarkAsCluster(data);
        var runner = Runner(identifierLine: "7999999999999999999");
        var service = new ManagedPostgresHostedService(Microsoft.Extensions.Options.Options.Create(options), runner, [new MemoryStore()], new ManagedPostgresEndpoint(), [new Guard("7512345678901234567")]);

        var refused = await Assert.ThrowsAsync<DataVolumeRefusedException>(() => service.StartAsync(Ct));

        Assert.Equal(DataVolumeRefusal.IdentityMismatch, refused.Reason);
        Assert.Equal("data_volume_identity_mismatch", refused.Code);
        Assert.DoesNotContain(runner.Runs, run => Path.GetFileNameWithoutExtension(run.FileName) is "initdb" or "pg_ctl");
        Assert.Empty(runner.Children);
    }

    [Fact]
    public async Task A_marker_without_an_identifier_is_allowed_and_not_compared()
    {
        var options = Options();
        options.DataRoot = Path.Combine(_root, "data");
        var data = new BundleLayout(options.BundleRoot, options.DataRoot).Resolve(options.Major).DataDirectory;
        Directory.CreateDirectory(data);
        ProcessTestSupport.MarkAsCluster(data);
        var runner = Runner();
        var service = new ManagedPostgresHostedService(Microsoft.Extensions.Options.Options.Create(options), runner, [new MemoryStore()], new ManagedPostgresEndpoint(), [new Guard(null)]);

        // The cluster itself cannot start under the fake (no listener); only the identity check is under test.
        try
        {
            await service.StartAsync(Ct);
        }
        catch (Exception e) when (e is not DataVolumeRefusedException)
        {
        }

        Assert.DoesNotContain(runner.Runs, run => Path.GetFileNameWithoutExtension(run.FileName) == "pg_controldata");
    }

    private sealed class Guard(string? identifier) : IDataVolumeGuard
    {
        public ValueTask<DataVolumeVerification> VerifyAsync(CancellationToken cancellationToken)
        {
            var descriptor = new DataVolumeDescriptor(1, "install", "volume", "fake", "file", "container", DataVolumeCiphers.XtsAes256, InstanceClass.Production, "kek", [], [1], DateTimeOffset.UnixEpoch);
            return ValueTask.FromResult(new DataVolumeVerification(descriptor, new DataVolumeStatus(true, "volume", true, true, DataVolumeCiphers.XtsAes256), identifier));
        }

        public void EnsureInsideDataRoot(IEnumerable<string> paths)
        {
        }
    }

    private sealed class MemoryStore : IManagedPasswordStore
    {
        public string? Password { get; private set; }

        public Task<string?> LoadAsync(CancellationToken cancellationToken) => Task.FromResult(Password);

        public Task SaveAsync(string password, CancellationToken cancellationToken)
        {
            Password = password;
            return Task.CompletedTask;
        }
    }
}
