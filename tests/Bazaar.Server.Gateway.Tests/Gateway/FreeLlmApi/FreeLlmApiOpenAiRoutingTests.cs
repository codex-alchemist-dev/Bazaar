using Bazaar.Contracts.Gateway;
using Bazaar.Server.Gateway.Adapters;
using Bazaar.Server.Gateway.Adapters.OpenAi;
using Bazaar.Server.Gateway.FreeLlmApi;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Tests.Gateway.FreeLlmApi;

/// <summary>
/// The openai_chat registration after the provider split: the OpenAI provider builds the plain adapter through the factory seam,
/// and neutral FreeLLMAPI code wraps it only when FreeLLMAPI is on. These tests prove the same objects are built as before: the
/// standard adapter on the default client, the FreeLLMAPI adapter on the keyed client, and no wrapper when FreeLLMAPI is off.
/// Every key is a placeholder.
/// </summary>
public sealed class FreeLlmApiOpenAiRoutingTests
{
    private const string _standardBaseUrl = "https://provider.example/v1/";
    private const string _keyReference = "env:FREELLMAPI_TEST_KEY";

    private static IConfiguration Config(params (string Key, string Value)[] values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values.ToDictionary(v => v.Key, v => (string?)v.Value)).Build();

    private static (string Key, string Value)[] EnabledValues() =>
    [
        ("Bazaar:Gateway:FreeLlmApi:Enabled", "true"),
        ("Bazaar:Gateway:FreeLlmApi:BaseUrl", FreeLlmApiTestRig.BaseUrl),
        ("Bazaar:Gateway:FreeLlmApi:ApiKey", _keyReference),
        ("Bazaar:Gateway:FreeLlmApi:DefaultModel", "llama-3.3-70b"),
    ];

    /// <summary>Builds the two OpenAI-side components with a default client and clock, the way the host does.</summary>
    private static ServiceCollection Register(IConfiguration configuration)
    {
        var services = new ServiceCollection();
        services.AddSingleton(new HttpClient());
        services.AddSingleton(TimeProvider.System);
        // Stands in for the gateway module, whose registry reads the adapter registrations.
        services.AddSingleton<Bazaar.Server.Gateway.Policy.IGatewayDirectory, Degradation.StubGatewayDirectory>();
        services.AddCdaxModules(configuration, [new OpenAiChatAdapterComponent(), new FreeLlmApiComponent()]);
        return services;
    }

    /// <summary>The openai_chat registration's adapter, built the way the registry builds it.</summary>
    private static IModelAdapter OpenAiChatAdapterOf(ServiceProvider provider) =>
        Assert.Single(provider.GetServices<ModelAdapterRegistration>(), r => r.WireName == OpenAiChatAdapterComponent.WireName).Create(provider);

    [Fact]
    public void Enabled_openai_chat_registration_routes_through_the_factory_adapter_and_the_keyed_client()
    {
        var services = Register(Config(EnabledValues()));
        var factory = new RecordingFactory();
        services.AddSingleton<IOpenAiChatAdapterFactory>(factory);

        using var provider = services.BuildServiceProvider(validateScopes: true);
        var routing = Assert.IsType<FreeLlmApiRoutingAdapter>(OpenAiChatAdapterOf(provider));

        // The factory is asked twice, in this order: the standard adapter on the default client, then the FreeLLMAPI adapter on the keyed one.
        Assert.Equal(2, factory.Created.Count);
        Assert.Same(provider.GetRequiredService<HttpClient>(), factory.Created[0].Http);
        Assert.Same(provider.GetRequiredKeyedService<HttpClient>(FreeLlmApiComponent.HttpClientKey), factory.Created[1].Http);
        Assert.Same(provider.GetRequiredService<TimeProvider>(), factory.Created[0].Time);

        // A call to any other base URL reaches the standard adapter only.
        var request = new ModelRequest("routing-test", "agent-default", [new ModelMessage(ModelRole.User, "Hello")], []);
        routing.StreamAsync(new ProviderEndpoint(_standardBaseUrl, "model"), request, CancellationToken.None);
        Assert.Equal(1, factory.Adapters[0].Calls);
        Assert.Equal(0, factory.Adapters[1].Calls);

        // A call to the FreeLLMAPI base URL reaches the FreeLLMAPI adapter only.
        routing.StreamAsync(new ProviderEndpoint(FreeLlmApiTestRig.BaseUrl, "model"), request, CancellationToken.None);
        Assert.Equal(1, factory.Adapters[0].Calls);
        Assert.Equal(1, factory.Adapters[1].Calls);
    }

    [Fact]
    public void Disabled_openai_chat_registration_is_the_plain_factory_adapter_with_no_wrapper()
    {
        var services = Register(Config());
        services.AddSingleton<IOpenAiChatAdapterFactory>(new OpenAiChatAdapterFactory());

        Assert.DoesNotContain(services, d => d.ServiceType == typeof(IOpenAiChatAdapterWrapper));

        using var provider = services.BuildServiceProvider(validateScopes: true);
        Assert.IsType<OpenAiChatAdapter>(OpenAiChatAdapterOf(provider));
    }

    /// <summary>Records each adapter the factory builds, with the client and clock it was given.</summary>
    private sealed class RecordingFactory : IOpenAiChatAdapterFactory
    {
        public List<(HttpClient Http, TimeProvider Time)> Created { get; } = [];

        public List<RecordingAdapter> Adapters { get; } = [];

        public IModelAdapter Create(HttpClient http, TimeProvider time)
        {
            Created.Add((http, time));
            var adapter = new RecordingAdapter();
            Adapters.Add(adapter);
            return adapter;
        }
    }

    /// <summary>Counts stream calls. Never reaches the network.</summary>
    private sealed class RecordingAdapter : IModelAdapter
    {
        public int Calls { get; private set; }

        public AdapterKind Kind => AdapterKind.OpenAiChat;

        public IAsyncEnumerable<ModelEvent> StreamAsync(ProviderEndpoint endpoint, ModelRequest request, CancellationToken ct)
        {
            Calls++;
            return Empty();
        }

        private static async IAsyncEnumerable<ModelEvent> Empty()
        {
            await Task.Yield();
            yield break;
        }
    }
}
