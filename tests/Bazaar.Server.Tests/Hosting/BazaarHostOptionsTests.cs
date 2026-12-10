using Bazaar.Server.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Bazaar.Server.Tests.Hosting;

public class BazaarHostOptionsTests
{
    private static readonly string _dataRoot = Path.Combine(Path.GetTempPath(), "bazaar");

    [Fact]
    public void Valid_configuration_binds_the_host_section()
    {
        using var provider = BuildProvider(new Dictionary<string, string?>
        {
            ["Bazaar:Host:DataRoot"] = _dataRoot,
            ["Bazaar:Host:DatabaseConnectionReference"] = "env:BAZAAR_DB",
        });

        var options = provider.GetRequiredService<IOptions<BazaarHostOptions>>().Value;

        Assert.Equal(_dataRoot, options.DataRoot);
        Assert.Equal("env:BAZAAR_DB", options.DatabaseConnectionReference);
    }

    [Fact]
    public async Task Valid_configuration_starts_without_error()
    {
        using var provider = BuildProvider(ValidConfiguration());

        await StartHostedServicesAsync(provider);
    }

    [Fact]
    public async Task Missing_data_root_fails_start_with_the_key_name()
    {
        var config = ValidConfiguration();
        config.Remove("Bazaar:Host:DataRoot");
        using var provider = BuildProvider(config);

        var ex = await Assert.ThrowsAsync<OptionsValidationException>(() => StartHostedServicesAsync(provider));

        Assert.Contains("Bazaar:Host:DataRoot is required.", ex.Message);
    }

    [Fact]
    public async Task Relative_data_root_fails_start()
    {
        var config = ValidConfiguration();
        config["Bazaar:Host:DataRoot"] = "relative/bazaar";
        using var provider = BuildProvider(config);

        var ex = await Assert.ThrowsAsync<OptionsValidationException>(() => StartHostedServicesAsync(provider));

        Assert.Contains("Bazaar:Host:DataRoot must be an absolute path.", ex.Message);
    }

    [Fact]
    public async Task Blank_database_reference_fails_start()
    {
        var config = ValidConfiguration();
        config["Bazaar:Host:DatabaseConnectionReference"] = "   ";
        using var provider = BuildProvider(config);

        var ex = await Assert.ThrowsAsync<OptionsValidationException>(() => StartHostedServicesAsync(provider));

        Assert.Contains("Bazaar:Host:DatabaseConnectionReference is required", ex.Message);
    }

    [Fact]
    public async Task Managed_mode_needs_no_database_reference()
    {
        var config = ValidConfiguration();
        config.Remove("Bazaar:Host:DatabaseConnectionReference");
        config["Bazaar:Database:Mode"] = "Managed";
        using var provider = BuildProvider(config);

        await StartHostedServicesAsync(provider);

        Assert.Equal(string.Empty, provider.GetRequiredService<IOptions<BazaarHostOptions>>().Value.DatabaseConnectionReference);
    }

    [Fact]
    public async Task Managed_mode_with_a_database_reference_fails_start_naming_both_keys()
    {
        var config = ValidConfiguration();
        config["Bazaar:Database:Mode"] = "managed";
        using var provider = BuildProvider(config);

        var ex = await Assert.ThrowsAsync<OptionsValidationException>(() => StartHostedServicesAsync(provider));

        Assert.Contains("Bazaar:Host:DatabaseConnectionReference must be blank", ex.Message);
        Assert.Contains("Bazaar:Database:Mode", ex.Message);
    }

    [Fact]
    public async Task External_mode_still_needs_the_reference_when_the_mode_is_spelled_out()
    {
        var config = ValidConfiguration();
        config["Bazaar:Host:DatabaseConnectionReference"] = "";
        config["Bazaar:Database:Mode"] = "External";
        using var provider = BuildProvider(config);

        var ex = await Assert.ThrowsAsync<OptionsValidationException>(() => StartHostedServicesAsync(provider));

        Assert.Contains("Bazaar:Host:DatabaseConnectionReference is required", ex.Message);
    }

    private static Dictionary<string, string?> ValidConfiguration() => new()
    {
        ["Bazaar:Host:DataRoot"] = _dataRoot,
        ["Bazaar:Host:DatabaseConnectionReference"] = "env:BAZAAR_DB",
    };

    private static ServiceProvider BuildProvider(Dictionary<string, string?> values)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(values)
            .Build();

        var services = new ServiceCollection();
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        services.AddBazaarHostOptions(configuration);
        return services.BuildServiceProvider();
    }

    // The host starts hosted services in order; ValidateOnStart fails the first start that runs validation.
    private static async Task StartHostedServicesAsync(IServiceProvider provider)
    {
        foreach (var hosted in provider.GetServices<IHostedService>())
        {
            await hosted.StartAsync(TestContext.Current.CancellationToken);
        }
    }
}
