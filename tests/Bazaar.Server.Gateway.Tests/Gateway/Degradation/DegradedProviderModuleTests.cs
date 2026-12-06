using Bazaar.Server.Gateway.Adapters;
using Bazaar.Server.Gateway.Adapters.OpenAi;
using Bazaar.Server.Gateway.FreeLlmApi;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Bazaar.Server.Tests.Gateway.Degradation;

/// <summary>
/// The OpenAI adapter and FreeLLMAPI modules without the gateway or each other (docs/design/BAZAAR-COMPONENTS.md section 4.3):
/// both still register and resolve, and FreeLLMAPI routing is simply not there.
/// </summary>
public sealed class DegradedProviderModuleTests
{
    private static IConfiguration EnabledConfig() =>
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Bazaar:Gateway:FreeLlmApi:Enabled"] = "true",
            ["Bazaar:Gateway:FreeLlmApi:BaseUrl"] = "http://127.0.0.1:3001/v1",
            ["Bazaar:Gateway:FreeLlmApi:ApiKey"] = "env:FREELLMAPI_TEST_KEY",
            ["Bazaar:Gateway:FreeLlmApi:DefaultModel"] = "llama-3.3-70b",
        }).Build();

    [Fact]
    public void Neither_module_has_a_hard_edge_and_both_name_their_owners_as_soft()
    {
        var openAi = OpenAiChatAdapterComponent.ManifestDefinition;
        var freeLlmApi = FreeLlmApiComponent.ManifestDefinition;

        Assert.Empty(openAi.DependsOn);
        Assert.Contains("gateway", openAi.Soft);
        Assert.Empty(freeLlmApi.DependsOn);
        Assert.Contains("gateway", freeLlmApi.Soft);
        Assert.Contains("adapter-openai-chat", freeLlmApi.Soft);
        Assert.Contains("secrets", freeLlmApi.Soft);
    }

    [Fact]
    public void The_openai_adapter_registers_and_resolves_without_the_gateway()
    {
        var services = new ServiceCollection();
        services.AddCdaxModules(new ConfigurationBuilder().Build(), [new OpenAiChatAdapterComponent()]);
        using var provider = services.BuildServiceProvider();

        // The registration is only read by the gateway, so with no gateway nothing builds the adapter. The factory still works.
        var registration = Assert.Single(provider.GetServices<ModelAdapterRegistration>());
        Assert.Equal(OpenAiChatAdapterComponent.WireName, registration.WireName);
        using var http = new HttpClient();
        Assert.NotNull(provider.GetRequiredService<IOpenAiChatAdapterFactory>().Create(http, TimeProvider.System));
    }

    [Fact]
    public void Without_the_gateway_or_the_openai_adapter_freellmapi_has_no_routing_and_no_guided_setup()
    {
        var services = new ServiceCollection();
        services.AddCdaxModules(EnabledConfig(), [new FreeLlmApiComponent()]);
        using var provider = services.BuildServiceProvider();

        Assert.Null(provider.GetService<IOpenAiChatAdapterWrapper>());
        Assert.Null(provider.GetService<FreeLlmApiGuidedSetup>());
    }

    [Fact]
    public void The_routing_wrapper_leaves_the_adapter_plain_when_the_openai_factory_is_missing()
    {
        var services = new ServiceCollection();
        services.AddSingleton(Options.Create(new FreeLlmApiOptions { Enabled = true }));
        using var provider = services.BuildServiceProvider();
        var plain = new OpenAiChatAdapterFactory();
        using var http = new HttpClient();
        var adapter = plain.Create(http, TimeProvider.System);

        var wrapped = new FreeLlmApiOpenAiChatWrapper().Wrap(adapter, provider);

        Assert.Same(adapter, wrapped);
    }

    [Fact]
    public async Task The_sidecar_idles_when_the_openai_adapter_is_missing()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(Options.Create(new FreeLlmApiOptions()));
        services.AddBazaarFreeLlmApiSidecar();
        using var provider = services.BuildServiceProvider();

        var hosted = provider.GetServices<IHostedService>().ToList();
        foreach (var service in hosted)
        {
            await service.StartAsync(TestContext.Current.CancellationToken);
            await service.StopAsync(TestContext.Current.CancellationToken);
        }

        Assert.DoesNotContain(hosted, h => h is FreeLlmApiSidecarService);
    }
}

/// <summary>A gateway directory that knows nothing. It only marks the gateway as present for the degrade checks.</summary>
internal sealed class StubGatewayDirectory : Bazaar.Server.Gateway.Policy.IGatewayDirectory
{
    public ValueTask<Bazaar.Server.Gateway.Data.GwProvider?> GetProviderAsync(string providerId, CancellationToken cancellationToken) => ValueTask.FromResult<Bazaar.Server.Gateway.Data.GwProvider?>(null);

    public ValueTask<Bazaar.Server.Gateway.Data.GwModel?> GetModelAsync(Bazaar.Server.Gateway.Policy.ModelRef model, CancellationToken cancellationToken) => ValueTask.FromResult<Bazaar.Server.Gateway.Data.GwModel?>(null);

    public ValueTask<Bazaar.Server.Gateway.Data.GwRoute?> GetRouteAsync(string routeId, CancellationToken cancellationToken) => ValueTask.FromResult<Bazaar.Server.Gateway.Data.GwRoute?>(null);
}

/// <summary>An OpenAI chat factory that builds nothing. It only marks the OpenAI chat adapter as present for the degrade checks.</summary>
internal sealed class StubOpenAiFactory : IOpenAiChatAdapterFactory
{
    public IModelAdapter Create(HttpClient http, TimeProvider time) => throw new NotSupportedException();
}
