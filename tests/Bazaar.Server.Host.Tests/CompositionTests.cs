using Bazaar.Contracts.Wire.Codec;
using Bazaar.Host.Database;
using Bazaar.Search;
using Bazaar.Server.Host.Composition;
using Bazaar.Server.Host.Startup;
using Bazaar.Server.Hosting;
using Bazaar.Server.Providers;
using Bazaar.Server.Secrets;
using Bazaar.Server.Security.Audit.Components;
using Bazaar.Server.Settings.Component;
using Bazaar.Server.Status;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Host.Tests;

public sealed class CompositionTests
{
    private static ServiceProvider Build(Dictionary<string, string?>? config = null)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(config ?? []).Build();
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddLogging();
        services.AddBazaarHostOptions(configuration);
        services.AddBazaarHostRuntime(configuration);
        services.AddBazaarSecrets();
        services.AddBazaarProviders();
        services.AddBazaarHostWire(configuration);
        services.AddCdaxModules(configuration, [new AuditComponent(), new SettingsComponent(), new Bazaar.Server.LoopGuard.LoopGuardComponent(), new Bazaar.Server.PsychWard.PsychWardComponent()]);
        services.AddBazaarGateway();
        return services.BuildServiceProvider(validateScopes: true);
    }

    [Fact]
    public async Task Core_services_resolve()
    {
        const string envName = "BAZAAR_HOST_COMPOSITION_TEST_DB";
        Environment.SetEnvironmentVariable(envName, "Host=localhost;Database=unused");
        try
        {
            await using var sp = Build(new()
            {
                ["Bazaar:Host:DataVolume:DevOptOut"] = "true",
                ["Bazaar:Host:DataRoot"] = Path.Combine(Path.GetTempPath(), "bazaar-host-test-" + Guid.NewGuid().ToString("N")),
                ["Bazaar:Host:DatabaseConnectionReference"] = "env:" + envName,
            });
            Assert.IsType<JsonWireCodec>(sp.GetRequiredService<IWireCodec>());
            Assert.NotNull(sp.GetRequiredService<ProviderCapabilityReport>());
            Assert.NotNull(sp.GetRequiredService<IInstanceLock>());
            Assert.Equal(3, sp.GetServices<IReadinessCheck>().Count());
            Assert.NotNull(sp.GetRequiredService<Bazaar.Server.Gateway.IModelGateway>());
            Assert.NotNull(sp.GetRequiredService<Cdax.Settings.ISettingStore>());
        }
        finally
        {
            Environment.SetEnvironmentVariable(envName, null);
        }
    }

    [Fact]
    public async Task Loop_guard_trips_reach_the_real_psych_ward_gate_not_the_unavailable_default()
    {
        const string envName = "BAZAAR_HOST_COMPOSITION_TEST_DB";
        Environment.SetEnvironmentVariable(envName, "Host=localhost;Database=unused");
        try
        {
            await using var sp = Build(new()
            {
                ["Bazaar:Host:DataVolume:DevOptOut"] = "true",
                ["Bazaar:Host:DataRoot"] = Path.Combine(Path.GetTempPath(), "bazaar-host-test-" + Guid.NewGuid().ToString("N")),
                ["Bazaar:Host:DatabaseConnectionReference"] = "env:" + envName,
            });

            Assert.IsType<Bazaar.Server.PsychWard.PsychWardGate>(sp.GetRequiredService<Bazaar.LoopGuard.Abstractions.IPsychWardGate>());
            Assert.NotNull(sp.GetRequiredService<Bazaar.Server.PsychWard.Abstractions.IPsychWardService>());
        }
        finally
        {
            Environment.SetEnvironmentVariable(envName, null);
        }
    }

    [Fact]
    public async Task Secret_resolver_handles_file_references_on_every_os()
    {
        await using var sp = Build();
        var path = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(path, "s3cret\n", TestContext.Current.CancellationToken);
            var resolver = sp.GetRequiredService<ISecretResolver>();
            Assert.Equal("s3cret", await resolver.ResolveAsync("file:" + path, TestContext.Current.CancellationToken));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task Unknown_secret_scheme_names_the_reference()
    {
        await using var sp = Build();
        var ex = await Assert.ThrowsAsync<SecretResolutionException>(async () =>
            await sp.GetRequiredService<ISecretResolver>().ResolveAsync("vault:thing", TestContext.Current.CancellationToken));
        Assert.Contains("vault:thing", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Systemd_creds_references_resolve_from_the_credentials_directory_on_linux()
    {
        const string credentialsVariable = "CREDENTIALS_DIRECTORY";
        var directory = Path.Combine(Path.GetTempPath(), "bazaar-host-creds-" + Guid.NewGuid().ToString("N"));
        var previous = Environment.GetEnvironmentVariable(credentialsVariable);
        Directory.CreateDirectory(directory);
        try
        {
            await File.WriteAllTextAsync(Path.Combine(directory, "kek"), "kek-value\n", TestContext.Current.CancellationToken);
            Environment.SetEnvironmentVariable(credentialsVariable, directory);
            await using var sp = Build();
            var resolver = sp.GetRequiredService<ISecretResolver>();

            if (OperatingSystem.IsLinux())
            {
                Assert.Equal("kek-value", await resolver.ResolveAsync("systemd-creds:kek", TestContext.Current.CancellationToken));
                var missing = await Assert.ThrowsAsync<SecretResolutionException>(
                    async () => await resolver.ResolveAsync("systemd-creds:not-loaded", TestContext.Current.CancellationToken));
                Assert.Contains("systemd-creds:not-loaded", missing.Message, StringComparison.Ordinal);
            }
            else
            {
                await Assert.ThrowsAsync<SecretResolutionException>(
                    async () => await resolver.ResolveAsync("systemd-creds:kek", TestContext.Current.CancellationToken));
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable(credentialsVariable, previous);
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Report_lists_every_provider_registered_in_di_with_no_selection()
    {
        var services = new ServiceCollection();
        // The Windows VM provider reads the data root when first resolved, so the options must exist on every OS.
        services.AddOptions<Bazaar.Server.Hosting.BazaarHostOptions>().Configure(o => o.DataRoot = Path.GetTempPath());
        services.AddBazaarProviders();
        services.AddSingleton<ICacheProvider>(new Bazaar.Server.Providers.Fakes.FakeCacheProvider("valkey"));
        services.AddSingleton<ICacheProvider>(new Bazaar.Server.Providers.Fakes.FakeCacheProvider("garnet", usable: false));
        services.AddSingleton<ISearchProvider>(new Bazaar.Server.Providers.Fakes.FakeSearchProvider("postgres_fts"));
        using var sp = services.BuildServiceProvider();

        var report = sp.GetRequiredService<ProviderCapabilityReport>();

        Assert.Equal(2, report.Entries.Count(e => e.Role == ProviderRole.Cache));
        Assert.Single(report.Entries, e => e.Role == ProviderRole.Search);
        Assert.Empty(report.MissingRequiredRoles([ProviderRole.Cache, ProviderRole.Search]));
    }
}
