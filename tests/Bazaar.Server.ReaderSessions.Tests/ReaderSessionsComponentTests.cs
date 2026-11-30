using Bazaar.Server.Gateway;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.ReaderSessions.Tests;

public sealed class ReaderSessionsComponentTests
{
    [Fact]
    public void The_manifest_names_the_reader_sessions_feature()
    {
        var manifest = new ReaderSessionsComponent().Manifest;

        Assert.Equal("reader-sessions", manifest.Id);
        Assert.Contains("feature:reader-sessions", manifest.Provides);
    }

    [Fact]
    public void The_component_registers_the_runner_validator_registry_and_scratch_store()
    {
        var services = new ServiceCollection();
        services.AddSingleton(HandoverTestData.SampleSchema);
        services.AddSingleton<IModelGateway>(ScriptedGateway.Replying("x"));

        new ReaderSessionsComponent().AddServices(services, new ConfigurationBuilder().Build());
        using var provider = services.BuildServiceProvider();

        Assert.IsType<ReaderSessionRunner>(provider.GetRequiredService<IReaderSessionRunner>());
        Assert.True(provider.GetRequiredService<IHandoverSchemaRegistry>().TryGet("test.sample", out _));
        Assert.IsType<InMemoryReaderScratchStore>(provider.GetRequiredService<IReaderScratchStore>());
    }

    [Fact]
    public void A_scratch_store_the_host_registered_first_wins()
    {
        var services = new ServiceCollection();
        var own = new InMemoryReaderScratchStore();
        services.AddSingleton<IReaderScratchStore>(own);

        services.AddBazaarReaderSessions();
        using var provider = services.BuildServiceProvider();

        Assert.Same(own, provider.GetRequiredService<IReaderScratchStore>());
    }
}
