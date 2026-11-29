using Bazaar.Contracts.Persistence;
using Bazaar.Server.Host.Startup;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;

namespace Bazaar.Server.Host.Tests;

public sealed class VolatileStoreGuardTests
{
    private interface IThing;

    private sealed class MemoryThing : IThing, IVolatileStore;

    private sealed class DurableThing : IThing;

    private sealed class Env(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;

        public string ApplicationName { get; set; } = "test";

        public string ContentRootPath { get; set; } = ".";

        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    private static IConfiguration Config(bool allow) =>
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { [VolatileStoreGuard.AllowKey] = allow ? "true" : null }).Build();

    [Fact]
    public void Find_reports_a_service_whose_final_registration_is_in_memory()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IThing, MemoryThing>();
        Assert.Single(VolatileStoreGuard.Find(services));
    }

    [Fact]
    public void Find_ignores_a_service_replaced_by_a_durable_store()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IThing, MemoryThing>();
        services.AddSingleton<IThing, DurableThing>();
        Assert.Empty(VolatileStoreGuard.Find(services));
    }

    [Fact]
    public void Find_sees_an_in_memory_default_hidden_behind_a_factory()
    {
        var services = new ServiceCollection();
        services.AddKeyedSingleton<IThing, MemoryThing>("memory");
        services.AddSingleton<IThing>(sp => sp.GetRequiredKeyedService<IThing>("memory"));
        using var provider = services.BuildServiceProvider();
        Assert.Single(VolatileStoreGuard.Find(services, provider.GetService));
    }

    [Fact]
    public void Find_ignores_a_keyed_in_memory_store_when_the_default_is_durable()
    {
        var services = new ServiceCollection();
        services.AddKeyedSingleton<IThing, MemoryThing>("memory");
        services.AddSingleton<IThing, DurableThing>();
        using var provider = services.BuildServiceProvider();
        Assert.Empty(VolatileStoreGuard.Find(services, provider.GetService));
    }

    [Fact]
    public async Task Start_refuses_in_production_and_names_the_service()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IThing, MemoryThing>();
        var guard = new VolatileStoreGuard(services.ToList(), Config(false), new Env("Production"));
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => guard.StartAsync(CancellationToken.None));
        Assert.Contains(nameof(IThing), ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Start_refuses_when_no_environment_is_known()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IThing, MemoryThing>();
        await Assert.ThrowsAsync<InvalidOperationException>(() => new VolatileStoreGuard(services.ToList(), Config(false)).StartAsync(CancellationToken.None));
    }

    [Fact]
    public async Task Start_allows_development_and_the_explicit_setting()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IThing, MemoryThing>();
        await new VolatileStoreGuard(services.ToList(), Config(false), new Env("Development")).StartAsync(CancellationToken.None);
        await new VolatileStoreGuard(services.ToList(), Config(true), new Env("Production")).StartAsync(CancellationToken.None);
    }

    [Fact]
    public async Task Start_passes_when_nothing_is_volatile()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IThing, DurableThing>();
        await new VolatileStoreGuard(services.ToList(), Config(false), new Env("Production")).StartAsync(CancellationToken.None);
    }
}
