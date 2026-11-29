using Bazaar.Server.Identity.Kek;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Bazaar.Server.Identity.Kek.Tests;

public class KekHostOptionsTests
{
    [Fact]
    public async Task Blank_kek_reference_fails_start_with_the_key_name()
    {
        using var provider = BuildProvider(new Dictionary<string, string?> { ["Bazaar:Host:KekReference"] = " " });

        var ex = await Assert.ThrowsAsync<OptionsValidationException>(() => StartHostedServicesAsync(provider));

        Assert.Contains("Bazaar:Host:KekReference must be omitted or non-empty.", ex.Message);
    }

    [Fact]
    public async Task Absent_kek_reference_passes_start()
    {
        using var provider = BuildProvider(new Dictionary<string, string?>());

        await StartHostedServicesAsync(provider);

        Assert.Null(provider.GetRequiredService<IOptions<KekHostOptions>>().Value.KekReference);
    }

    [Fact]
    public async Task Configured_kek_reference_binds_and_passes_start()
    {
        using var provider = BuildProvider(new Dictionary<string, string?> { ["Bazaar:Host:KekReference"] = "env:BAZAAR_KEK" });

        await StartHostedServicesAsync(provider);

        Assert.Equal("env:BAZAAR_KEK", provider.GetRequiredService<IOptions<KekHostOptions>>().Value.KekReference);
    }

    [Fact]
    public void Validator_rejects_an_empty_kek_reference_and_accepts_null()
    {
        var validator = new KekHostOptionsValidator();

        Assert.True(validator.Validate(null, new KekHostOptions { KekReference = string.Empty }).Failed);
        Assert.True(validator.Validate(null, new KekHostOptions { KekReference = null }).Succeeded);
        Assert.True(validator.Validate(null, new KekHostOptions { KekReference = "env:BAZAAR_KEK" }).Succeeded);
    }

    private static ServiceProvider BuildProvider(Dictionary<string, string?> values)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(values)
            .Build();

        var services = new ServiceCollection();
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        services.AddKekHostOptions(configuration);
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
