using System.Text.Json;
using Bazaar.Server.DataVolume;
using Bazaar.Server.Host.Composition;
using Bazaar.Server.Host.Startup;
using Bazaar.Server.Hosting;
using Bazaar.Server.Setup.Host;
using Bazaar.Server.Setup.Storage;
using Cdax.Setup;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Host.Tests;

/// <summary>The host side of the plan's storage section (doc 63 section 10): the volume is created by the explicit storage bootstrap command, never at host start, and the guard is on only with a boot root.</summary>
public sealed class StorageBootstrapSubcommandTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "bazaar-volume-start-" + Guid.NewGuid().ToString("N"));

    public StorageBootstrapSubcommandTests() => Directory.CreateDirectory(_root);

    private string BootRoot => Path.Combine(_root, "boot");

    private string DataRoot => Path.Combine(_root, "data");

    private string PlanPath => Path.Combine(_root, "plan.json");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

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

    private IConfigurationBuilder Config(bool withBootRoot = true, bool withPlan = true)
    {
        var values = new Dictionary<string, string?>();
        if (withBootRoot) values[DataVolumeOptions.BootRootKey] = BootRoot;
        if (withPlan) values[SetupPlanStartOptions.PlanKey] = PlanPath;
        return new ConfigurationBuilder().AddInMemoryCollection(values);
    }

    private void WritePlan(string storage) => File.WriteAllText(PlanPath, $$"""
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
          {{storage}}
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

    private const string _devPlain = "\"storage\": { \"instanceClass\": \"development\", \"volume\": { \"provider\": \"dev-plain\" } },";

    [Fact]
    public async Task No_plan_asks_for_nothing_and_the_host_may_start()
    {
        var result = await StorageBootstrapSubcommand.ExecuteAsync(Config(withPlan: false).Build(), TextWriter.Null, (_, _) => throw new InvalidOperationException("not expected"), Ct);

        Assert.Equal(StorageBootstrapOutcome.NotRequested, result.Outcome);
        Assert.True(result.MayStart);
    }

    [Fact]
    public async Task A_plan_that_cannot_be_read_or_is_not_valid_is_left_to_the_apply()
    {
        var missing = await StorageBootstrapSubcommand.ExecuteAsync(Config().Build(), TextWriter.Null, (_, _) => throw new InvalidOperationException("not expected"), Ct);
        File.WriteAllText(PlanPath, "{ not json");
        var broken = await StorageBootstrapSubcommand.ExecuteAsync(Config().Build(), TextWriter.Null, (_, _) => throw new InvalidOperationException("not expected"), Ct);

        Assert.Equal(StorageBootstrapOutcome.NotRequested, missing.Outcome);
        Assert.Equal(StorageBootstrapOutcome.NotRequested, broken.Outcome);
        Assert.False(Directory.Exists(BootRoot));
    }

    [Fact]
    public async Task The_command_without_a_plan_prints_usage_and_creates_nothing()
    {
        var output = new StringWriter();

        var code = await StorageBootstrapSubcommand.RunAsync([], output, new ConfigurationBuilder().AddInMemoryCollection().Build(), Ct);

        Assert.Equal(64, code);
        Assert.Contains("usage: storage bootstrap", output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_command_creates_the_volume_from_the_plan_and_returns_zero()
    {
        WritePlan(_devPlain);

        var code = await StorageBootstrapSubcommand.RunAsync([], TextWriter.Null, Config().Build(), Ct);

        Assert.Equal(0, code);
        Assert.True(File.Exists(Path.Combine(BootRoot, "volume", "descriptor.json")));
    }

    [Fact]
    public void The_serving_host_never_runs_the_bootstrap_at_start()
    {
        // Doc 63 sections 3 and 5: the host never creates keys, volumes or clusters at start.
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Bazaar.slnx")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        var program = File.ReadAllText(Path.Combine(dir!.FullName, "src", "Bazaar.Server.Host", "Program.cs"));
        var beforeServing = program[..program.IndexOf("WebApplication.CreateBuilder", StringComparison.Ordinal)];
        var afterServing = program[beforeServing.Length..];

        Assert.DoesNotContain("StorageBootstrap", afterServing, StringComparison.Ordinal);
        Assert.DoesNotContain("OpenOrCreate", afterServing, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_plan_without_a_storage_section_creates_nothing()
    {
        WritePlan("");

        var result = await StorageBootstrapSubcommand.ExecuteAsync(Config().Build(), TextWriter.Null, cancellationToken: Ct);

        Assert.Equal(StorageBootstrapOutcome.NotRequested, result.Outcome);
        Assert.False(Directory.Exists(BootRoot));
    }

    [Fact]
    public async Task A_refusal_is_printed_and_stops_the_start_with_its_exit_code()
    {
        WritePlan(_devPlain);
        var output = new StringWriter();
        var refused = new StorageBootstrapResult(StorageBootstrapOutcome.Refused, 78, "data_volume_already_initialised", "A volume exists.");

        var result = await StorageBootstrapSubcommand.ExecuteAsync(Config().Build(), output, (_, _) => new FixedBootstrap(refused), Ct);

        Assert.False(result.MayStart);
        Assert.Equal(78, result.ExitCode);
        Assert.Contains("setup storage refused: data_volume_already_initialised: A volume exists.", output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_storage_section_without_a_boot_root_is_refused()
    {
        WritePlan(_devPlain);

        var result = await StorageBootstrapSubcommand.ExecuteAsync(Config(withBootRoot: false).Build(), TextWriter.Null, cancellationToken: Ct);

        Assert.Equal(StorageBootstrapOutcome.Refused, result.Outcome);
        Assert.Equal(78, result.ExitCode);
    }

    [Fact]
    public async Task A_dev_plain_plan_creates_the_volume_and_the_host_config_supplies_its_values()
    {
        WritePlan(_devPlain);
        var builder = Config();

        var first = await StorageBootstrapSubcommand.ExecuteAsync(builder.Build(), TextWriter.Null, cancellationToken: Ct);
        var second = await StorageBootstrapSubcommand.ExecuteAsync(builder.Build(), TextWriter.Null, cancellationToken: Ct);
        var configuration = builder.AddVolumeHostConfig().Build();

        Assert.Equal(StorageBootstrapOutcome.Created, first.Outcome);
        Assert.Equal(StorageBootstrapOutcome.Unchanged, second.Outcome);
        Assert.True(File.Exists(Path.Combine(BootRoot, "volume", "descriptor.json")));
        Assert.Equal(DataRoot, configuration[$"{BazaarHostOptions.SectionName}:DataRoot"]);
        Assert.False(string.IsNullOrWhiteSpace(configuration[DataVolumeOptions.InstallIdKey]));
        Assert.False(string.IsNullOrWhiteSpace(configuration[DataVolumeOptions.VolumeIdKey]));
        Assert.Equal("Development", configuration[DataVolumeOptions.InstanceClassKey]);
        Assert.Equal("file", configuration["Bazaar:Identity:KekProvider"]);
    }

    [Fact]
    public void Without_a_boot_root_the_volume_host_file_is_not_added()
    {
        var builder = Config(withBootRoot: false, withPlan: false);
        var before = builder.Sources.Count;

        builder.AddVolumeHostConfig();

        Assert.Equal(before, builder.Sources.Count);
    }

    [Fact]
    public void The_guard_and_the_setup_step_are_registered_with_a_boot_root()
    {
        var with = new ServiceCollection();
        with.AddBazaarDataVolume(Config(withPlan: false).Build());

        Assert.Contains(with, d => d.ServiceType == typeof(IDataVolumeGuard));
        Assert.Contains(with, d => d.ServiceType == typeof(ISetupStep));
        Assert.Contains(with, d => d.ServiceType == typeof(IDataVolumeProvider));
    }

    [Fact]
    public void A_host_without_a_boot_root_is_refused()
    {
        var ex = Assert.Throws<DataVolumeRefusedException>(() =>
            new ServiceCollection().AddBazaarDataVolume(Config(withBootRoot: false, withPlan: false).Build()));

        Assert.Equal(DataVolumeRefusal.NotInitialised, ex.Reason);
    }

    [Fact]
    public void The_dev_opt_out_alone_is_refused_outside_Development()
    {
        var configuration = Config(withBootRoot: false, withPlan: false).AddInMemoryCollection(new Dictionary<string, string?> { [DataVolumeDevOptOut.Key] = "true" }).Build();
        var previous = Environment.GetEnvironmentVariable("DOTNET_ENVIRONMENT");
        try
        {
            Environment.SetEnvironmentVariable("DOTNET_ENVIRONMENT", "Production");
            Assert.Throws<DataVolumeRefusedException>(() => new ServiceCollection().AddBazaarDataVolume(configuration));
            Assert.Equal(78, new DataVolumePreflight().Run(configuration, TextWriter.Null));
        }
        finally
        {
            Environment.SetEnvironmentVariable("DOTNET_ENVIRONMENT", previous);
        }
    }

    [Fact]
    public void The_dev_opt_out_in_Development_registers_the_audit_and_no_guard()
    {
        var configuration = Config(withBootRoot: false, withPlan: false).AddInMemoryCollection(new Dictionary<string, string?> { [DataVolumeDevOptOut.Key] = "true" }).Build();
        var previous = Environment.GetEnvironmentVariable("DOTNET_ENVIRONMENT");
        try
        {
            Environment.SetEnvironmentVariable("DOTNET_ENVIRONMENT", "Development");
            var services = new ServiceCollection();
            services.AddBazaarDataVolume(configuration);

            Assert.Equal(0, new DataVolumePreflight().Run(configuration, TextWriter.Null));
            Assert.Contains(services, d => d.ImplementationType == typeof(DataVolumeDevOptOutAudit));
            Assert.DoesNotContain(services, d => d.ServiceType == typeof(IDataVolumeGuard));

            // The apply step is still registered (doc 63 section 10), so a plan with a storage section is not held as unapplied on this host.
            Assert.Contains(services, d => d.ServiceType == typeof(StorageVolumeStep));
            Assert.Contains(services, d => d.ServiceType == typeof(ISetupStep));
        }
        finally
        {
            Environment.SetEnvironmentVariable("DOTNET_ENVIRONMENT", previous);
        }
    }

    private sealed class FixedBootstrap(StorageBootstrapResult result) : IStorageVolumeBootstrap
    {
        public Task<StorageBootstrapResult> EnsureAsync(SetupPlan plan, CancellationToken cancellationToken) => Task.FromResult(result);
    }
}
