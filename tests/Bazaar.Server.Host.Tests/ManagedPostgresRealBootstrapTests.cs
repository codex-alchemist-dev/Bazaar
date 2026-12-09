using System.Text.Json;
using Bazaar.Components.ManagedPostgres;
using Bazaar.Components.ManagedPostgres.Secrets;
using Bazaar.Server.DataVolume;
using Bazaar.Server.Host.Startup;
using Bazaar.Server.Setup.Host;
using Bazaar.Server.Identity.Kek;
using Bazaar.Server.Setup.Storage;
using Cdax.Setup;
using Microsoft.Extensions.Configuration;

namespace Bazaar.Server.Host.Tests;

/// <summary>
/// The cluster bootstrap against a real PostgreSQL 18 (doc 63 section 10, cluster bootstrap): real <c>initdb</c>,
/// <c>pg_controldata</c>, <c>postgres</c>, <c>psql</c> and <c>pg_ctl</c> from BAZAAR_TEST_PG_BIN. Skipped when that variable
/// is not set, and when the process is privileged, because PostgreSQL refuses to run as root or as an administrator: run the
/// test process as an ordinary user (on Linux, for example, <c>sudo -u postgres</c> with the test output readable by it).
/// Each test owns a temp folder, a free loopback port and its own data directory; it never touches another server.
/// </summary>
public sealed class ManagedPostgresRealBootstrapTests : IDisposable
{
    private const string _binVariable = "BAZAAR_TEST_PG_BIN";

    private readonly string _root = Path.Combine(Path.GetTempPath(), "bazaar-pg-real-" + Guid.NewGuid().ToString("N")[..12]);

    private string BootRoot => Path.Combine(_root, "boot");

    private string DataRoot => Path.Combine(_root, "data");

    private string BundleRoot => Path.Combine(_root, "bundle");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public ManagedPostgresRealBootstrapTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    /// <summary>The PostgreSQL bin directory, or a skip when the test cannot run. The skip names its reason: it is never silent.</summary>
    private static string RequireBin()
    {
        var bin = Environment.GetEnvironmentVariable(_binVariable);
        if (string.IsNullOrWhiteSpace(bin))
            Assert.Skip($"Set {_binVariable} to a PostgreSQL 18 bin directory to run this test.");
        if (Environment.IsPrivilegedProcess)
            Assert.Skip($"{_binVariable} is set, but PostgreSQL refuses to run as root or as an administrator. Run this test process as an ordinary user.");
        return bin;
    }

    /// <summary>The bundle layout is <c>{root}/18/bin</c>: link the install's PostgreSQL folder (the parent of bin) in as major 18.</summary>
    private void PrepareBundle(string bin)
    {
        var installFolder = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(bin))!;
        Directory.CreateDirectory(BundleRoot);
        Directory.CreateSymbolicLink(Path.Combine(BundleRoot, "18"), installFolder);
    }

    private ManagedPostgresOptions Options(string bin)
    {
        PrepareBundle(bin);
        return new ManagedPostgresOptions
        {
            Mode = DatabaseMode.Managed,
            BundleRoot = BundleRoot,
            DataRoot = DataRoot,
            Port = FreePort(),
            ListenAddress = "127.0.0.1",
            PasswordStorePath = Path.Combine(_root, "pg-password.bin"),
        };
    }

    private static int FreePort()
    {
        var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        var port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private static async Task<string> ControlDataIdentifierAsync(string bin, string dataDirectory)
    {
        var tool = Path.Combine(bin, OperatingSystem.IsWindows() ? "pg_controldata.exe" : "pg_controldata");
        var result = await new ProcessPostgresCommandRunner().RunAsync(
            tool, ["-D", dataDirectory], Ct, new Dictionary<string, string> { ["LC_ALL"] = "C" });
        Assert.Equal(0, result.ExitCode);
        var line = result.Output.Split('\n').Single(l => l.StartsWith("Database system identifier:", StringComparison.Ordinal));
        return line[(line.IndexOf(':', StringComparison.Ordinal) + 1)..].Trim();
    }

    private string DataDirectory => Path.Combine(DataRoot, "pg", "18", "data");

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

    [Fact]
    public async Task The_real_bootstrap_creates_one_cluster_and_returns_the_pg_controldata_identifier()
    {
        var bin = RequireBin();
        var store = new MemoryStore();
        var bootstrap = new PostgresClusterBootstrap(Options(bin), new ProcessPostgresCommandRunner(), store);

        var first = await bootstrap.EnsureClusterAsync(DataRoot, Ct);
        var versionStamp = File.GetLastWriteTimeUtc(Path.Combine(DataDirectory, "PG_VERSION"));
        var second = await bootstrap.EnsureClusterAsync(DataRoot, Ct);

        Assert.Equal(await ControlDataIdentifierAsync(bin, DataDirectory), first);
        Assert.Equal(first, second);
        Assert.Matches("^[0-9]+$", first);
        Assert.StartsWith("18", File.ReadAllText(Path.Combine(DataDirectory, "PG_VERSION")), StringComparison.Ordinal);
        Assert.Equal(versionStamp, File.GetLastWriteTimeUtc(Path.Combine(DataDirectory, "PG_VERSION")));
        Assert.NotNull(store.Password);
        Assert.False(File.Exists(DataDirectory + ".bootstrap-pending"), "no bootstrap-pending marker may remain");
    }

    private IConfiguration StorageConfig(string bin, ManagedPostgresOptions options) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                [DataVolumeOptions.BootRootKey] = BootRoot,
                [DataVolumeOptions.DatabaseModeKey] = "Managed",
                [$"{ManagedPostgresOptions.SectionName}:BundleRoot"] = options.BundleRoot,
                [$"{ManagedPostgresOptions.SectionName}:Port"] = options.Port.ToString(System.Globalization.CultureInfo.InvariantCulture),
                [$"{ManagedPostgresOptions.SectionName}:PasswordStorePath"] = options.PasswordStorePath,
                [SetupPlanStartOptionsKey] = PlanPath,
            })
            .Build();

    private const string SetupPlanStartOptionsKey = SetupPlanStartOptions.PlanKey;

    private string PlanPath => Path.Combine(_root, "plan.json");

    private void WriteDevPlainPlan() => File.WriteAllText(PlanPath, $$"""
        {
          "schemaVersion": 1,
          "install": {
            "companyName": "Example Studio",
            "companySlug": "example-studio",
            "locale": "en",
            "timezone": "Europe/London",
            "releaseChannel": "beta",
            "updatePolicy": { "security": "automatic", "other": "manual" }
          },
          "database": { "postgresMajor": 18, "dataRoot": {{JsonSerializer.Serialize(DataRoot)}} },
          "storage": { "instanceClass": "development", "volume": { "provider": "dev-plain" } },
          "custody": {
            "kekProvider": "dpapi",
            "kekRef": "dpapi:kek.bin",
            "identityKek": "file",
            "auditAnchorTarget": "https://anchor.example.invalid/bazaar-audit",
            "mergeCredential": { "kind": "owner_app", "appIdRef": "secret://bazaar/owner/app-id" }
          },
          "owner": {
            "displayName": "Owner",
            "requireSecondFactor": true,
            "recovery": { "printedCodes": false, "backupOwners": [] }
          },
          "privacy": { "profile": "private" },
          "backups": { "target": "file:/mnt/backup/bazaar", "drillIntervalDays": 30, "acknowledgeNoTarget": false },
          "models": { "sources": [], "defaultPreset": "free-lane" },
          "email": { "enabled": false },
          "scamMailProtocol": { "enabled": false },
          "company": { "source": "template:starter@1.0.0" },
          "modules": [],
          "network": { "statusBind": "loopback", "statusPort": 8443 },
          "settings": {}
        }
        """);

    private async Task<string?> RecordedIdentifierAsync()
    {
        var descriptor = (await DescriptorStore.ReadAsync(Path.Combine(BootRoot, "volume", "descriptor.json"), Ct))!;
        var kek = FileKekProvider.Open(Path.Combine(BootRoot, "keys", "kek.bin"), KekOpenMode.OpenExisting);
        var key = await VolumeKeyCustody.UnwrapMarkerKeyAsync(kek, descriptor, Ct);
        var marker = await VolumeMarker.ReadVerifiedAsync(new DataVolumeOptions { DataRoot = DataRoot }.MarkerPath, key, Ct);
        return marker!.PostgresSystemIdentifier;
    }

    [Fact]
    public async Task A_dev_plain_volume_records_the_real_identifier_stays_unchanged_and_refuses_a_swapped_cluster()
    {
        var bin = RequireBin();
        var options = Options(bin);
        var config = StorageConfig(bin, options);
        var plan = BazaarSetupPlans.Load(await File.ReadAllTextAsync(WritePlanAndReturnPath(), Ct)).Plan!;

        StorageVolumeBootstrap Create() => StorageVolumeBootstrap.Create(
            config,
            [],
            [new DevPlainDataVolumeProvider()],
            () => FileKekProvider.Open(Path.Combine(BootRoot, "keys", "kek.bin"), KekOpenMode.CreateIfMissing),
            TextWriter.Null,
            new PostgresClusterBootstrap(options, new ProcessPostgresCommandRunner(), new MemoryStore()));

        var created = await Create().EnsureAsync(plan, Ct);

        Assert.Equal(StorageBootstrapOutcome.Created, created.Outcome);
        var onDisk = await ControlDataIdentifierAsync(bin, DataDirectory);
        Assert.Equal(onDisk, await RecordedIdentifierAsync());

        var again = await Create().EnsureAsync(plan, Ct);

        Assert.Equal(StorageBootstrapOutcome.Unchanged, again.Outcome);
        Assert.True(again.MayStart);
        Assert.Equal(onDisk, await RecordedIdentifierAsync());

        // Swap the cluster for a fresh one (a restored-over or replaced data directory): a new system identifier.
        Directory.Delete(Path.Combine(DataRoot, "pg"), recursive: true);
        var swapped = await Create().EnsureAsync(plan, Ct);

        Assert.Equal(StorageBootstrapOutcome.Refused, swapped.Outcome);
        Assert.Equal(78, swapped.ExitCode);
        Assert.Equal("data_volume_identity_mismatch", swapped.Reason);
        Assert.NotEqual(onDisk, await ControlDataIdentifierAsync(bin, DataDirectory));
        Assert.Equal(onDisk, await RecordedIdentifierAsync());
    }

    private string WritePlanAndReturnPath()
    {
        WriteDevPlainPlan();
        return PlanPath;
    }

    [Fact]
    public async Task The_storage_bootstrap_command_creates_the_cluster_through_its_default_wiring()
    {
        var bin = RequireBin();
        var options = Options(bin);
        WriteDevPlainPlan();
        var output = new StringWriter();

        var first = await StorageBootstrapSubcommand.RunAsync([], output, StorageConfig(bin, options), Ct);

        Assert.Equal(0, first);
        Assert.True(File.Exists(Path.Combine(BootRoot, "volume", "descriptor.json")));
        var onDisk = await ControlDataIdentifierAsync(bin, DataDirectory);
        Assert.Equal(onDisk, await RecordedIdentifierAsync());
        Assert.Contains($"cluster {onDisk} recorded", output.ToString(), StringComparison.Ordinal);

        var second = await StorageBootstrapSubcommand.RunAsync([], output, StorageConfig(bin, options), Ct);

        Assert.Equal(0, second);
        Assert.Equal(onDisk, await RecordedIdentifierAsync());
        Assert.Equal(onDisk, await ControlDataIdentifierAsync(bin, DataDirectory));
        Assert.Contains("already recorded", output.ToString(), StringComparison.Ordinal);
    }
}
