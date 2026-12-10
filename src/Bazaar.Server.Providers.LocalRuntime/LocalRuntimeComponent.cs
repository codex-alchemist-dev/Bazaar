using Bazaar.Server.Gateway.Adapters;
using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Bazaar.Server.Gateway.LocalRuntime;

/// <summary>
/// A local model runtime as a Bazaar Component (docs/design/05-model-gateway.md, "Local runtime source"). It owns the
/// <c>Bazaar:Gateway:LocalRuntime</c> options, their start-time validation, the optional key check and the runtime's HTTP client.
/// Shared gateway pieces stay in <c>AddBazaarGateway</c>, which reads these options with the disabled defaults when this
/// component is not registered.
/// </summary>
/// <remarks>When the source is off (the default), nothing is registered: no options binding, no key check and no HTTP client.</remarks>
public sealed class LocalRuntimeComponent : ICdaxModule
{
    /// <summary>Keyed-service key for the local runtime HTTP client, which carries the configured timeout and in-flight cap.</summary>
    public const string HttpClientKey = "local-runtime";

    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "local-runtime",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: [],
        SoftDependsOn: ["gateway", "adapter-openai-chat", "secrets"],
        Provides: ["gateway:provider:local-runtime"],
        Description: "Sends requests to a local OpenAI-compatible model runtime (Ollama, LM Studio, llama.cpp, vLLM), with its own source label.",
        Tags: ["ai-gateway", "provider"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);

        if (!IsEnabled(configuration))
        {
            return;
        }

        services.AddOptions<LocalRuntimeOptions>()
            .Configure(options => configuration.GetSection(LocalRuntimeOptions.SectionName).Bind(options))
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<LocalRuntimeOptions>, LocalRuntimeOptionsValidator>();
        services.AddHostedService<LocalRuntimeStartupCheckService>();
        services.AddKeyedSingleton<HttpClient>(HttpClientKey, (sp, _) =>
            LocalRuntimeWiring.CreateHttpClient(sp.GetRequiredService<IOptions<LocalRuntimeOptions>>().Value));

        // The OpenAI provider applies every registered wrapper, in registration order, so this one sits beside FreeLLMAPI's.
        services.AddSingleton<IOpenAiChatAdapterWrapper, LocalRuntimeOpenAiChatWrapper>();
    }

    /// <summary>
    /// Fails startup when the source is switched on (<c>Bazaar:Gateway:LocalRuntime:Enabled</c>) while this component is disabled
    /// (<c>Cdax:Modules:local-runtime:Enabled=false</c>). A disabled component registers nothing, so without this check the
    /// gateway setting would be ignored silently.
    /// </summary>
    public static void RequireComponentWhenGatewayIsOn(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        if (IsEnabled(configuration) && !CdaxModuleRegistration.IsEnabled(configuration, ManifestDefinition.Id))
        {
            throw new InvalidOperationException(
                $"{LocalRuntimeOptions.SectionName}:Enabled is true, but the {ManifestDefinition.Id} component is disabled " +
                $"(Cdax:Modules:{ManifestDefinition.Id}:Enabled=false). Enable the component or set {LocalRuntimeOptions.SectionName}:Enabled to false.");
        }
    }

    /// <summary>Whether the source is on. A disabled or unbound section means off, which is the shipped default.</summary>
    public static bool IsEnabled(IConfiguration configuration)
    {
        var probe = new LocalRuntimeOptions();
        configuration.GetSection(LocalRuntimeOptions.SectionName).Bind(probe);
        return probe.Enabled;
    }
}
