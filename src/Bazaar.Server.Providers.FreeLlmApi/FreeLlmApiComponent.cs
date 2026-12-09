using Bazaar.Degradation;
using Bazaar.Server.Gateway.Adapters;
using Bazaar.Server.Gateway.DefaultRoutes;
using Bazaar.Server.Gateway.Policy;
using Bazaar.Server.Modules.Health;
using Bazaar.Server.Secrets;
using Cdax.Core;
using Cdax.Core.Hosting;
using Cdax.Settings;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace Bazaar.Server.Gateway.FreeLlmApi;

/// <summary>
/// FreeLLMAPI as a Bazaar Component (docs/design/BAZAAR-COMPONENTS.md section 11, docs/design/05b-freellmapi-first-class-provider.md).
/// It owns the <c>Bazaar:Gateway:FreeLlmApi</c> options, their start-time validation, the start-time key check, the routing
/// diagnostics and the FreeLLMAPI HTTP client. Shared gateway pieces (pipeline, usage, directory, secrets) stay in
/// <c>AddBazaarGateway</c>, which reads these pieces with the disabled defaults when this component is not registered.
/// </summary>
/// <remarks>
/// When FreeLLMAPI is off (the default), nothing FreeLLMAPI-specific is registered: no options binding, no startup key check
/// and no HTTP client. Enablement is read the same way the options bind it, including the managed-sidecar rule.
/// </remarks>
public sealed class FreeLlmApiComponent : ICdaxModule
{
    /// <summary>Keyed-service key for the FreeLLMAPI HTTP client, which carries the configured timeout.</summary>
    public const string HttpClientKey = "freellmapi";

    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "freellmapi",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: [],
        SoftDependsOn: ["gateway", "adapter-openai-chat", "secrets"],
        Provides: ["gateway:provider:freellmapi"],
        // Without the gateway or the OpenAI chat adapter there is nothing to route through: the routing wrapper is not registered (the
        // plain adapter stays as it is), guided setup is unavailable and the managed sidecar idles. The module still starts.
        // The secrets resolver (secrets) supplies the FreeLLMAPI key for guided setup; without it the setup is unavailable.
        Description: "Connects the gateway to a FreeLLMAPI server, with its routing diagnostics, HTTP client and a start-time key check.",
        Tags: ["ai-gateway", "provider"]);

    /// <summary>The services of other modules FreeLLMAPI routing needs: the gateway and the OpenAI chat adapter's factory.</summary>
    internal static Type[] RoutingNeeds { get; } = [typeof(IGatewayDirectory), typeof(IOpenAiChatAdapterFactory)];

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

        // Bound from the host configuration, then the managed-sidecar rules. Validation runs on start, as before.
        services.AddOptions<FreeLlmApiOptions>()
            .Configure(options =>
            {
                configuration.GetSection(FreeLlmApiOptions.SectionName).Bind(options);
                options.ApplyManagedSidecarDefaults();
            })
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<FreeLlmApiOptions>, FreeLlmApiOptionsValidator>();

        // Hosted services start in registration order. The managed sidecar's service is registered in AddBazaarGateway, earlier,
        // so a managed sidecar has written the unified key before this check reads it.
        services.AddHostedService<FreeLlmApiStartupCheckService>();
        services.TryAddSingleton<FreeLlmApiRoutingDiagnostics>();
        services.AddKeyedSingleton<HttpClient>(HttpClientKey, (sp, _) =>
            FreeLlmApiWiring.CreateHttpClient(sp.GetRequiredService<IOptions<FreeLlmApiOptions>>().Value));

        // Wraps the openai_chat adapter that the OpenAI provider registers. Present only when FreeLLMAPI is on and the gateway and the
        // OpenAI chat adapter are there; otherwise it resolves to null and the OpenAI provider keeps the plain adapter (no route).
        services.TryAddSingletonOrNull<IOpenAiChatAdapterWrapper>(
            "freellmapi",
            "routing",
            RoutingNeeds,
            _ => new FreeLlmApiOpenAiChatWrapper());

        // FreeLLMAPI can serve the delegated custom/* route (doc 05), so the default-route seeder may seed it. Present only when on.
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IDelegatedRouteProvider, FreeLlmApiDelegatedRouteProvider>());

        // Guided setup (doc 05, steps 1 to 7) with a durable acknowledgement store, for the admin panel and the setup host to run.
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ISettingContribution, FreeLlmApiSettingContribution>());
        services.TryAddSingleton<IWarningAcknowledgementStore, SettingsWarningAcknowledgementStore>();
        // Built only when the secrets resolver is registered. Otherwise the setup resolves to null and the admin panel shows it as unavailable.
        services.TryAddSingletonOrNull<FreeLlmApiGuidedSetup>(
            "freellmapi",
            "guided-setup",
            [typeof(ISecretResolver), .. RoutingNeeds],
            sp => new FreeLlmApiGuidedSetup(
                sp.GetRequiredKeyedService<HttpClient>(HttpClientKey),
                sp.GetRequiredService<ISecretResolver>(),
                sp.GetRequiredService<IWarningAcknowledgementStore>(),
                sp.GetService<TimeProvider>()));
    }

    /// <summary>
    /// Fails startup when FreeLLMAPI is switched on (<c>Bazaar:Gateway:FreeLlmApi:Enabled</c>) while this component is disabled
    /// (<c>Cdax:Modules:freellmapi:Enabled=false</c>). A disabled component registers nothing, so without this check the
    /// gateway setting would be ignored silently.
    /// </summary>
    public static void RequireComponentWhenGatewayIsOn(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        if (IsEnabled(configuration) && !CdaxModuleRegistration.IsEnabled(configuration, ManifestDefinition.Id))
        {
            throw new InvalidOperationException(
                "Bazaar:Gateway:FreeLlmApi:Enabled is true, but the freellmapi component is disabled (Cdax:Modules:freellmapi:Enabled=false). " +
                "Enable the component or set Bazaar:Gateway:FreeLlmApi:Enabled to false.");
        }
    }

    /// <summary>
    /// Whether FreeLLMAPI is on: the <c>Enabled</c> flag bound from <c>Bazaar:Gateway:FreeLlmApi</c>, after the managed-sidecar rule.
    /// A disabled or unbound section means off, which is the shipped default.
    /// </summary>
    public static bool IsEnabled(IConfiguration configuration)
    {
        var probe = new FreeLlmApiOptions();
        configuration.GetSection(FreeLlmApiOptions.SectionName).Bind(probe);
        probe.ApplyManagedSidecarDefaults();
        return probe.Enabled;
    }
}

/// <summary>Tells the default-route seeder that FreeLLMAPI is installed and can serve a delegated route.</summary>
internal sealed class FreeLlmApiDelegatedRouteProvider : IDelegatedRouteProvider
{
    /// <inheritdoc />
    public string ProviderId => FreeLlmApiProvider.ProviderId;
}
