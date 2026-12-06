using System.Text.Json;
using Bazaar.Server.DataVolume;
using Bazaar.Server.Identity.Kek;
using Cdax.Setup;
using Microsoft.Extensions.Configuration;

namespace Bazaar.Server.Setup.Storage.Tests;

public sealed class StorageVolumeBootstrapTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "bazaar-setup-storage-" + Guid.NewGuid().ToString("N"));

    private string BootRoot => Path.Combine(_root, "boot");

    private string DataRoot => Path.Combine(_root, "data");

    private string DescriptorPath => Path.Combine(BootRoot, "volume", "descriptor.json");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    private IConfiguration Config(bool withBootRoot = true) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(withBootRoot ? new Dictionary<string, string?> { [DataVolumeOptions.BootRootKey] = BootRoot } : [])
            .Build();

    private SetupPlan Plan(string provider = "dev-plain", string instanceClass = "development", string? dataRoot = null, string? identityKek = "file") => new()
    {
        Database = new SetupDatabaseSection { DataRoot = dataRoot ?? DataRoot },
        Custody = new SetupCustodySection { IdentityKek = identityKek },
        Storage = new SetupStorageSection { InstanceClass = instanceClass, Volume = new SetupStorageVolumeSection { Provider = provider } },
    };

    /// <summary>The bootstrap over the real storage init with the dev-plain provider and a file KEK under the boot root.</summary>
    private StorageVolumeBootstrap Real(TextWriter? output = null) =>
        StorageVolumeBootstrap.Create(
            Config(),
            [],
            [new DevPlainDataVolumeProvider()],
            () => FileKekProvider.Open(Path.Combine(BootRoot, "keys", "kek.bin"), KekOpenMode.CreateIfMissing),
            output ?? TextWriter.Null);

    private static Dictionary<string, string> ReadHostFile(string bootRoot)
    {
        using var document = JsonDocument.Parse(File.ReadAllText(VolumeHostConfigFile.PathFor(bootRoot)));
        var bazaar = document.RootElement.GetProperty("Bazaar");
        var values = bazaar.GetProperty("Host").EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString()!);
        if (bazaar.TryGetProperty("Identity", out var identity)) values["KekProvider"] = identity.GetProperty("KekProvider").GetString()!;
        return values;
    }

    private static DataVolumeDescriptor Descriptor(InstanceClass instanceClass) =>
        new(1, "install", "volume", "luks", "file", "/c", DataVolumeCiphers.XtsAes256, instanceClass, "kek", [1], [2], DateTimeOffset.UnixEpoch);

    [Theory]
    [InlineData(InstanceClass.Production, true)]
    [InlineData(InstanceClass.Development, false)]
    public async Task The_host_file_enables_the_sealed_vault_on_production_installs_only(InstanceClass instanceClass, bool expected)
    {
        await VolumeHostConfigFile.WriteAsync(BootRoot, Path.Combine(_root, "data"), Descriptor(instanceClass), null, null, Ct);

        using var document = JsonDocument.Parse(File.ReadAllText(VolumeHostConfigFile.PathFor(BootRoot)));
        var found = document.RootElement.GetProperty("Bazaar").TryGetProperty("SealedVault", out var sealedVault);
        Assert.Equal(expected, found);
        if (expected)
        {
            Assert.True(sealedVault.GetProperty("Enabled").GetBoolean());
            Assert.Equal("company", sealedVault.GetProperty("Name").GetString());
            Assert.Equal(Path.Combine(_root, "data", "vault-mount"), sealedVault.GetProperty("MountRoot").GetString());
            var tempRoot = document.RootElement.GetProperty("Bazaar").GetProperty("SealedGit").GetProperty("TempRoot").GetString();
            Assert.Equal(Path.Combine(_root, "data", "vault-mount", "tmp"), tempRoot);
            var signIn = document.RootElement.GetProperty("signin");
            Assert.True(signIn.GetProperty("enabled").GetBoolean());
            Assert.Equal("localhost", signIn.GetProperty("rpId").GetString());
            Assert.Equal("http://localhost:7390", signIn.GetProperty("webauthn").GetProperty("origins").GetString());
        }
        else
        {
            Assert.False(document.RootElement.GetProperty("Bazaar").TryGetProperty("SealedGit", out _));
            Assert.False(document.RootElement.TryGetProperty("signin", out _));
        }
    }

    [Fact]
    public async Task The_host_file_writes_the_plans_sign_in_section_on_production_installs()
    {
        var signIn = new SetupSignInSection { RpId = "bazaar.example", Origins = ["https://app.bazaar.example", "https://bazaar.example"] };

        await VolumeHostConfigFile.WriteAsync(BootRoot, Path.Combine(_root, "data"), Descriptor(InstanceClass.Production), null, signIn, Ct);

        using var document = JsonDocument.Parse(File.ReadAllText(VolumeHostConfigFile.PathFor(BootRoot)));
        var written = document.RootElement.GetProperty("signin");
        Assert.True(written.GetProperty("enabled").GetBoolean());
        Assert.Equal("bazaar.example", written.GetProperty("rpId").GetString());
        Assert.Equal("https://app.bazaar.example,https://bazaar.example", written.GetProperty("webauthn").GetProperty("origins").GetString());
    }

    [Fact]
    public async Task A_plan_without_a_provider_asks_for_no_volume_and_touches_nothing()
    {
        var calls = 0;
        var bootstrap = new StorageVolumeBootstrap(Config(), (_, _, _, _) => { calls++; return Task.FromResult(0); }, TextWriter.Null);

        var result = await bootstrap.EnsureAsync(Plan(provider: ""), Ct);

        Assert.Equal(StorageBootstrapOutcome.NotRequested, result.Outcome);
        Assert.True(result.MayStart);
        Assert.Equal(0, calls);
        Assert.False(Directory.Exists(_root));
    }

    [Fact]
    public async Task A_missing_boot_root_is_refused_with_exit_code_78()
    {
        var bootstrap = new StorageVolumeBootstrap(Config(withBootRoot: false), (_, _, _, _) => Task.FromResult(0), TextWriter.Null);

        var result = await bootstrap.EnsureAsync(Plan(), Ct);

        Assert.Equal(StorageBootstrapOutcome.Refused, result.Outcome);
        Assert.Equal(78, result.ExitCode);
        Assert.Equal("data_volume_not_initialised", result.Reason);
        Assert.False(result.MayStart);
    }

    [Fact]
    public async Task A_relative_data_root_is_refused()
    {
        var result = await Real().EnsureAsync(Plan(dataRoot: "data"), Ct);

        Assert.Equal(StorageBootstrapOutcome.Refused, result.Outcome);
        Assert.False(File.Exists(DescriptorPath));
    }

    [Theory]
    [InlineData("openbao")]
    [InlineData("tpm")]
    public async Task An_identity_kek_kind_that_cannot_be_created_on_disk_is_refused(string identityKek)
    {
        var result = await Real().EnsureAsync(Plan(identityKek: identityKek), Ct);

        Assert.Equal(StorageBootstrapOutcome.Refused, result.Outcome);
        Assert.False(Directory.Exists(BootRoot));
    }

    [Fact]
    public async Task The_volume_is_created_and_the_host_config_file_names_it()
    {
        var result = await Real().EnsureAsync(Plan(), Ct);

        Assert.Equal(StorageBootstrapOutcome.Created, result.Outcome);
        Assert.Equal(0, result.ExitCode);
        var descriptor = await DescriptorStore.ReadAsync(DescriptorPath, Ct);
        Assert.NotNull(descriptor);
        Assert.Equal("dev-plain", descriptor.ProviderKind);
        Assert.Equal(InstanceClass.Development, descriptor.InstanceClass);

        var host = ReadHostFile(BootRoot);
        Assert.Equal(DataRoot, host["DataRoot"]);
        Assert.Equal(descriptor.InstallId, host["InstallId"]);
        Assert.Equal(descriptor.VolumeId, host["VolumeId"]);
        Assert.Equal("Development", host["InstanceClass"]);
        Assert.Equal("file", host["KekProvider"]);
    }

    [Fact]
    public async Task A_plan_without_an_identity_kek_kind_leaves_the_server_default()
    {
        IConfiguration? seen = null;
        var bootstrap = new StorageVolumeBootstrap(
            Config(),
            (_, config, _, _) =>
            {
                seen = config;
                return Task.FromResult(1);
            },
            TextWriter.Null);

        await bootstrap.EnsureAsync(Plan(identityKek: null), Ct);

        Assert.Null(seen![StorageVolumeBootstrap.KekProviderKey]);
    }

    [Fact]
    public async Task The_written_host_config_makes_the_start_guard_pass()
    {
        await Real().EnsureAsync(Plan(), Ct);

        var config = new ConfigurationBuilder()
            .AddConfiguration(Config())
            .AddJsonFile(VolumeHostConfigFile.PathFor(BootRoot))
            // The installer chooses the bundled database (doc 45); an external one needs an attestation (doc 63 section 5).
            .AddInMemoryCollection(new Dictionary<string, string?> { [DataVolumeOptions.DatabaseModeKey] = "Managed" })
            .Build();
        var options = DataVolumeComponent.ReadOptions(config);
        options.IsDevelopmentEnvironment = true;
        using var kek = FileKekProvider.Open(Path.Combine(BootRoot, "keys", "kek.bin"), KekOpenMode.OpenExisting);

        var verified = await new DataVolumeGuard(options, kek, [new DevPlainDataVolumeProvider()]).VerifyAsync(Ct);

        Assert.Equal(options.VolumeId, verified.Descriptor.VolumeId);
    }

    [Fact]
    public async Task A_second_run_changes_nothing_and_never_calls_init_again()
    {
        await Real().EnsureAsync(Plan(), Ct);
        var before = await File.ReadAllBytesAsync(DescriptorPath, Ct);
        File.Delete(VolumeHostConfigFile.PathFor(BootRoot));
        var calls = 0;
        var bootstrap = new StorageVolumeBootstrap(Config(), (_, _, _, _) => { calls++; return Task.FromResult(0); }, TextWriter.Null);

        var result = await bootstrap.EnsureAsync(Plan(), Ct);

        Assert.Equal(StorageBootstrapOutcome.Unchanged, result.Outcome);
        Assert.Equal(0, calls);
        Assert.Equal(before, await File.ReadAllBytesAsync(DescriptorPath, Ct));
        Assert.Equal(DataRoot, ReadHostFile(BootRoot)["DataRoot"]);
    }

    [Theory]
    [InlineData("luks2", "development")]
    [InlineData("dev-plain", "production")]
    public async Task An_existing_volume_that_differs_from_the_plan_is_refused_and_left_alone(string provider, string instanceClass)
    {
        await Real().EnsureAsync(Plan(), Ct);
        var before = await File.ReadAllBytesAsync(DescriptorPath, Ct);
        var calls = 0;
        var bootstrap = new StorageVolumeBootstrap(Config(), (_, _, _, _) => { calls++; return Task.FromResult(0); }, TextWriter.Null);

        var result = await bootstrap.EnsureAsync(Plan(provider, instanceClass), Ct);

        Assert.Equal(StorageBootstrapOutcome.Refused, result.Outcome);
        Assert.Equal("data_volume_already_initialised", result.Reason);
        Assert.Equal(78, result.ExitCode);
        Assert.Equal(0, calls);
        Assert.Equal(before, await File.ReadAllBytesAsync(DescriptorPath, Ct));
    }

    [Fact]
    public async Task A_data_root_that_already_holds_files_is_refused_by_init()
    {
        Directory.CreateDirectory(DataRoot);
        await File.WriteAllTextAsync(Path.Combine(DataRoot, "PG_VERSION"), "18", Ct);
        var output = new StringWriter();

        var result = await Real(output).EnsureAsync(Plan(), Ct);

        Assert.Equal(StorageBootstrapOutcome.Refused, result.Outcome);
        Assert.Equal(78, result.ExitCode);
        Assert.Contains("data_volume_already_initialised", output.ToString(), StringComparison.Ordinal);
        Assert.False(File.Exists(DescriptorPath));
        Assert.False(File.Exists(VolumeHostConfigFile.PathFor(BootRoot)));
    }

    [Fact]
    public async Task Init_gets_the_plans_data_root_and_instance_class()
    {
        IConfiguration? seen = null;
        string[]? seenArgs = null;
        var bootstrap = new StorageVolumeBootstrap(
            Config(),
            (args, config, _, _) =>
            {
                seen = config;
                seenArgs = args;
                return Task.FromResult(1);
            },
            TextWriter.Null);

        var result = await bootstrap.EnsureAsync(Plan(), Ct);

        Assert.Equal(StorageBootstrapOutcome.Refused, result.Outcome);
        Assert.Equal(1, result.ExitCode);
        Assert.Equal("storage_init_failed", result.Reason);
        Assert.Equal(DataRoot, seen![DataVolumeOptions.DataRootKey]);
        Assert.Equal("Development", seen[DataVolumeOptions.InstanceClassKey]);
        Assert.Equal(BootRoot, seen[DataVolumeOptions.BootRootKey]);
        Assert.Equal("file", seen[StorageVolumeBootstrap.KekProviderKey]);
        Assert.Equal(["init", "--provider", "dev-plain"], seenArgs!);
    }

    [Fact]
    public void An_encrypting_provider_passes_its_container_options_to_init()
    {
        var args = StorageVolumeBootstrap.BuildArguments(new SetupStorageVolumeSection
        {
            Provider = "luks2",
            ContainerKind = "file",
            MaxGb = 64,
            ServiceAccount = "bazaar",
        });

        Assert.Equal(["init", "--provider", "luks2", "--container-kind", "file", "--max-gb", "64", "--service-account", "bazaar"], args);
    }
}
