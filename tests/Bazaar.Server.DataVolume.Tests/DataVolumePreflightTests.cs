using Bazaar.Server.Identity.Kek;
using Bazaar.Server.Modules.Startup;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.DataVolume.Tests;

/// <summary>
/// The early data volume refusal (doc 63 sections 5 and 8): fail closed, one line, exit code 78, nothing created. The same rule is in
/// <see cref="DataVolumeComponent.AddServices"/>, so a host that skips the preflight still cannot register a guard-less volume.
/// </summary>
public sealed class DataVolumePreflightTests : IDisposable
{
    private readonly string _bootRoot = Path.Combine(Path.GetTempPath(), "bazaar-preflight-" + Guid.NewGuid().ToString("N"));
    private readonly string? _environment = Environment.GetEnvironmentVariable("DOTNET_ENVIRONMENT");

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("DOTNET_ENVIRONMENT", _environment);
        if (Directory.Exists(_bootRoot)) Directory.Delete(_bootRoot, recursive: true);
    }

    private IConfiguration Config(bool withBootRoot = true, bool optOut = false) => new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?>
        {
            [DataVolumeOptions.BootRootKey] = withBootRoot ? _bootRoot : null,
            [DataVolumeDevOptOut.Key] = optOut ? "true" : null,
            ["Bazaar:Identity:KekProvider"] = "file",
        })
        .Build();

    private static DataVolumePreflight WithKek() =>
        new(c => KekComponent.OpenExisting(c, []) as IDisposable);

    [Fact]
    public void No_boot_root_without_the_opt_out_is_refused_with_exit_code_78()
    {
        Environment.SetEnvironmentVariable("DOTNET_ENVIRONMENT", "Development");
        var output = new StringWriter();

        Assert.Equal(78, new DataVolumePreflight().Run(Config(withBootRoot: false), output));
        var text = output.ToString();
        Assert.Contains("data_volume_not_initialised", text, StringComparison.Ordinal);
        Assert.Contains(DataVolumeOptions.BootRootKey, text, StringComparison.Ordinal);
        Assert.Contains("hard install requirement", text, StringComparison.Ordinal);
    }

    [Fact]
    public void The_opt_out_outside_Development_is_refused_and_says_why()
    {
        Environment.SetEnvironmentVariable("DOTNET_ENVIRONMENT", "Production");
        var output = new StringWriter();

        Assert.Equal(78, new DataVolumePreflight().Run(Config(withBootRoot: false, optOut: true), output));
        Assert.Contains("honoured only with DOTNET_ENVIRONMENT=Development", output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void The_opt_out_in_Development_lets_the_start_go_on()
    {
        Environment.SetEnvironmentVariable("DOTNET_ENVIRONMENT", "Development");

        Assert.Equal(0, new DataVolumePreflight().Run(Config(withBootRoot: false, optOut: true), TextWriter.Null));
    }

    [Fact]
    public void The_opt_out_never_weakens_an_install_that_has_a_boot_root()
    {
        Environment.SetEnvironmentVariable("DOTNET_ENVIRONMENT", "Development");
        var output = new StringWriter();

        Assert.Equal(78, WithKek().Run(Config(optOut: true), output));
        Assert.Contains("data_volume_not_initialised", output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void A_missing_KEK_is_refused_and_nothing_is_created()
    {
        var output = new StringWriter();

        Assert.Equal(78, WithKek().Run(Config(), output));
        Assert.Contains("data_volume_not_initialised", output.ToString(), StringComparison.Ordinal);
        Assert.False(Directory.Exists(_bootRoot));
    }

    [Fact]
    public void An_existing_KEK_lets_the_start_go_on()
    {
        (KekComponent.OpenOrCreate(Config(), []) as IDisposable)?.Dispose();

        Assert.Equal(0, WithKek().Run(Config(), TextWriter.Null));
    }

    [Fact]
    public void The_component_refuses_a_host_without_a_boot_root_and_registers_no_guard_for_the_opt_out()
    {
        Environment.SetEnvironmentVariable("DOTNET_ENVIRONMENT", "Production");
        Assert.Throws<DataVolumeRefusedException>(() => new DataVolumeComponent().AddServices(new ServiceCollection(), Config(withBootRoot: false)));

        Environment.SetEnvironmentVariable("DOTNET_ENVIRONMENT", "Development");
        var services = new ServiceCollection();
        new DataVolumeComponent().AddServices(services, Config(withBootRoot: false, optOut: true));
        Assert.DoesNotContain(services, d => d.ServiceType == typeof(IDataVolumeGuard));
        Assert.Contains(services, d => d.ImplementationType == typeof(DataVolumeDevOptOutAudit));
    }

    [Fact]
    public void The_runner_stops_at_the_first_refusal()
    {
        var ran = new List<string>();
        IStartupPreflight[] list = [new Fake("a", 0, ran), new Fake("b", 78, ran), new Fake("c", 0, ran)];

        Assert.Equal(78, StartupPreflights.Run(list, Config(), TextWriter.Null));
        Assert.Equal(["a", "b"], ran);
    }

    private sealed class Fake(string name, int code, List<string> ran) : IStartupPreflight
    {
        public string Name => name;

        public int Run(IConfiguration configuration, TextWriter output)
        {
            ran.Add(name);
            return code;
        }
    }
}
