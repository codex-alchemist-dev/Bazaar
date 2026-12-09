using Bazaar.Server.DataVolume;
using Bazaar.Server.Identity.Kek;
using Cdax.Setup;
using Microsoft.Extensions.Configuration;

namespace Bazaar.Server.Setup.Storage.Tests;

public sealed class StorageClusterBootstrapTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "bazaar-setup-cluster-" + Guid.NewGuid().ToString("N"));

    private string BootRoot => Path.Combine(_root, "boot");

    private string DataRoot => Path.Combine(_root, "data");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    private IConfiguration Config(string? mode = "Managed") =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                [DataVolumeOptions.BootRootKey] = BootRoot,
                [DataVolumeOptions.DatabaseModeKey] = mode,
            })
            .Build();

    private static SetupPlan Plan(string dataRoot) => new()
    {
        Database = new SetupDatabaseSection { DataRoot = dataRoot },
        Custody = new SetupCustodySection { IdentityKek = "file" },
        Storage = new SetupStorageSection { InstanceClass = "development", Volume = new SetupStorageVolumeSection { Provider = "dev-plain" } },
    };

    private StorageVolumeBootstrap Create(FakeCluster cluster, string? mode = "Managed") =>
        StorageVolumeBootstrap.Create(
            Config(mode),
            [],
            [new DevPlainDataVolumeProvider()],
            () => FileKekProvider.Open(Path.Combine(BootRoot, "keys", "kek.bin"), KekOpenMode.CreateIfMissing),
            TextWriter.Null,
            cluster);

    private async Task<string?> RecordedIdentifierAsync()
    {
        var descriptor = (await DescriptorStore.ReadAsync(Path.Combine(BootRoot, "volume", "descriptor.json"), Ct))!;
        var kek = FileKekProvider.Open(Path.Combine(BootRoot, "keys", "kek.bin"), KekOpenMode.OpenExisting);
        var key = await VolumeKeyCustody.UnwrapMarkerKeyAsync(kek, descriptor, Ct);
        var marker = await VolumeMarker.ReadVerifiedAsync(new DataVolumeOptions { DataRoot = DataRoot }.MarkerPath, key, Ct);
        return marker!.PostgresSystemIdentifier;
    }

    [Fact]
    public async Task A_new_volume_gets_its_cluster_once_and_the_identifier_is_recorded()
    {
        var cluster = new FakeCluster("7000000000000000001");

        var result = await Create(cluster).EnsureAsync(Plan(DataRoot), Ct);

        Assert.Equal(StorageBootstrapOutcome.Created, result.Outcome);
        Assert.Equal(1, cluster.Calls);
        Assert.Equal(DataRoot, cluster.DataRoots.Single());
        Assert.Equal("7000000000000000001", await RecordedIdentifierAsync());
    }

    [Fact]
    public async Task A_second_run_with_the_same_cluster_changes_nothing()
    {
        var cluster = new FakeCluster("7000000000000000001");
        await Create(cluster).EnsureAsync(Plan(DataRoot), Ct);

        var second = await Create(cluster).EnsureAsync(Plan(DataRoot), Ct);

        Assert.Equal(StorageBootstrapOutcome.Unchanged, second.Outcome);
        Assert.True(second.MayStart);
        Assert.Equal("7000000000000000001", await RecordedIdentifierAsync());
    }

    [Fact]
    public async Task A_different_cluster_identifier_is_refused_and_never_overwrites_the_marker()
    {
        var cluster = new FakeCluster("7000000000000000001");
        await Create(cluster).EnsureAsync(Plan(DataRoot), Ct);
        cluster.SystemIdentifier = "7000000000000000002";

        var result = await Create(cluster).EnsureAsync(Plan(DataRoot), Ct);

        Assert.Equal(StorageBootstrapOutcome.Refused, result.Outcome);
        Assert.Equal(78, result.ExitCode);
        Assert.Equal("data_volume_identity_mismatch", result.Reason);
        Assert.Equal("7000000000000000001", await RecordedIdentifierAsync());
    }

    [Fact]
    public async Task External_mode_skips_the_cluster_step()
    {
        var cluster = new FakeCluster("7000000000000000001");

        var result = await Create(cluster, mode: "External").EnsureAsync(Plan(DataRoot), Ct);

        Assert.Equal(StorageBootstrapOutcome.Created, result.Outcome);
        Assert.Equal(0, cluster.Calls);
        Assert.Null(await RecordedIdentifierAsync());
    }

    [Fact]
    public async Task A_cluster_failure_is_a_refusal_with_a_reason_and_no_secret()
    {
        var cluster = new FakeCluster("1") { Failure = new InvalidOperationException("initdb failed") };

        var result = await Create(cluster).EnsureAsync(Plan(DataRoot), Ct);

        Assert.Equal(StorageBootstrapOutcome.Refused, result.Outcome);
        Assert.Equal("postgres_cluster_failed", result.Reason);
        Assert.False(result.MayStart);
    }

    private sealed class FakeCluster(string systemIdentifier) : IPostgresClusterBootstrap
    {
        public string SystemIdentifier { get; set; } = systemIdentifier;

        public Exception? Failure { get; init; }

        public int Calls { get; private set; }

        public List<string> DataRoots { get; } = [];

        public Task<string> EnsureClusterAsync(string dataRoot, CancellationToken cancellationToken)
        {
            Calls++;
            DataRoots.Add(dataRoot);
            return Failure is null ? Task.FromResult(SystemIdentifier) : Task.FromException<string>(Failure);
        }
    }
}
