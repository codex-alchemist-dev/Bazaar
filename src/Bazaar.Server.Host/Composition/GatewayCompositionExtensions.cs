using System.Data.Common;
using Bazaar.Server.Agents.Data;
using Bazaar.Server.Agents.Grants;
using Bazaar.Server.Gateway;
using Bazaar.Server.Gateway.Adapters;
using Bazaar.Server.Gateway.Adapters.Anthropic;
using Bazaar.Server.Gateway.Adapters.Gemini;
using Bazaar.Server.Gateway.Adapters.OpenAi;
using Bazaar.Server.Gateway.AnthropicDirect;
using Bazaar.Server.Gateway.Catalogue;
using Bazaar.Server.Gateway.ClaudeLane;
using Bazaar.Server.Gateway.Data;
using Bazaar.Server.Gateway.FreeLlmApi;
using Bazaar.Server.Gateway.Health;
using Bazaar.Server.Gateway.LocalRuntime;
using Bazaar.Server.Gateway.Pipeline;
using Bazaar.Server.Gateway.Policy;
using Bazaar.Server.Gateway.Postgres;
using Bazaar.Server.Gateway.Secrets;
using Bazaar.Server.Gateway.Seeding;
using Bazaar.Server.Gateway.Selection;
using Bazaar.Server.Gateway.Usage;
using Bazaar.Server.Host.Startup;
using Bazaar.Server.Providers.ClaudeCode;
using Bazaar.Server.Secrets;
using Bazaar.Server.Settings;
using Bazaar.Server.Setup.FirstRun.Gateway;
using Cdax.Settings;
using Cdax.Setup;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Bazaar.Server.Host.Composition;

/// <summary>
/// Wires the model gateway (docs/design/05-model-gateway.md) onto the host's database. Database repositories supply the
/// usage store and the other gateway stores. FreeLLMAPI is registered from <c>Bazaar:Gateway:FreeLlmApi</c>
/// the owner's Anthropic key from <c>Bazaar:Gateway:AnthropicDirect</c> and a local runtime from <c>Bazaar:Gateway:LocalRuntime</c>, each only when enabled; otherwise provider secrets
/// fail closed.
/// </summary>
public static class GatewayCompositionExtensions
{
    /// <summary>Adapter name for OpenAI-compatible chat providers, as stored on provider rows. Owned by the adapter component.</summary>
    public const string OpenAiChatAdapterName = OpenAiChatAdapterComponent.WireName;

    /// <summary>Adapter name for Anthropic Messages providers, as stored on provider rows. Owned by the adapter component.</summary>
    public const string AnthropicMessagesAdapterName = AnthropicMessagesAdapterComponent.WireName;

    /// <summary>Adapter name for Gemini generateContent providers, as stored on provider rows. Owned by the adapter component.</summary>
    public const string GeminiGenerateContentAdapterName = GeminiGenerateContentAdapterComponent.WireName;

    /// <summary>
    /// Registers the gateway pipeline and its database-backed stores. Needs <c>AddBazaarHostOptions</c>, <c>AddBazaarSecrets</c>
    /// and <c>AddBazaarHostRuntime</c> to have run first, because the shared <see cref="DbDataSource"/> comes from
    /// <see cref="HostDatabaseConnection"/>.
    /// </summary>
    public static IServiceCollection AddBazaarGateway(this IServiceCollection services)
    {
        // The shared pool is the host's DbDataSource; the database provider component exposes it to the gateway stores under their own provider type.
        // The FreeLLMAPI options, validation, key check, diagnostics and HTTP client are registered by FreeLlmApiComponent.
        // TODO(component): the sidecar's hosted service must start before the FreeLLMAPI component's startup key check, so a managed sidecar has written the unified key first.
        services.AddBazaarFreeLlmApiSidecar();
        // The gateway's Postgres stores (usage, agent policy, quota state, provider directory, embedding profile) come from its provider module.
        services.AddBazaarGatewayPostgres();
        services.TryAddSingleton<Bazaar.Server.Skimmer.IGatekeeperPolicySeed, GatekeeperPolicySeedAdapter>();

        // The Claude Code terms acceptance lives in the settings store (doc 91 section 14 step 7), so it survives a restart. The component's
        // in-memory store is only a fallback for hosts without a settings store; this host always composes one.
        services.TryAddSingleton<IClaudeCodeAcknowledgementStore>(sp =>
            new SettingsClaudeCodeAcknowledgementStore(sp.GetRequiredService<Cdax.Settings.ISettingStore>()));
        services.AddFirstRunGatewayRoutes();
        services.AddBazaarAgentGrantRepair();

        services.TryAddSingleton(new BreakerOptions());
        services.TryAddSingleton<ICatalogueSchedule>(sp =>
            sp.GetService<ISettingStore>() is { } store ? new SettingCatalogueSchedule(store) : new NoCatalogueSchedule());
        services.TryAddSingleton<HealthTracker>(sp =>
            new HealthTracker(sp.GetRequiredService<BreakerOptions>(), sp.GetRequiredService<TimeProvider>()));
        services.TryAddSingleton<UsageRecorder>();
        services.TryAddSingleton<RouteResolver>();

        services.TryAddSingleton<SecretScrubber>();
        services.TryAddSingleton<IProviderSecretSource>(sp => CreateProviderSecretSource(sp));
        // Config-defined sources overlay the stored directory: FreeLLMAPI first, then the owner's Anthropic key on top.
        // The Claude Code CLI provider (doc 91) goes on top, so its default route can fall back to the owner's key inside the Claude family.
        services.AddOptions<ClaudeLaneOptions>().BindConfiguration(ClaudeLaneOptions.SectionName).ValidateOnStart();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<ClaudeLaneOptions>, ClaudeLaneOptionsValidator>());
        services.Replace(ServiceDescriptor.Singleton<IGatewayDirectory>(sp =>
        {
            var anthropic = AnthropicDirectOptionsOf(sp);
            IGatewayDirectory directory = LocalRuntimeWiring.CreateDirectory(
                AnthropicDirectWiring.CreateDirectory(
                    FreeLlmApiWiring.CreateDirectory(
                        sp.GetRequiredService<GatewayDirectoryRepository>(),
                        FreeLlmApiOptionsOf(sp),
                        sp.GetRequiredService<TimeProvider>()),
                    anthropic,
                    sp.GetRequiredService<TimeProvider>()),
                LocalRuntimeOptionsOf(sp),
                sp.GetRequiredService<TimeProvider>());
            var lane = sp.GetRequiredService<IOptions<ClaudeLaneOptions>>().Value;
            IGatewayDirectory routed = lane.Enabled
                ? new ClaudeLaneGatewayDirectory(directory, lane, anthropic, FreeLlmApiOptionsOf(sp), sp.GetRequiredService<TimeProvider>())
                : directory;
            return sp.GetService<IOptions<ClaudeCodeOptions>>()?.Value is { Enabled: true } claudeCode
                ? new ClaudeCodeGatewayDirectory(routed, claudeCode, anthropic, sp.GetRequiredService<TimeProvider>())
                : routed;
        }));
        services.Replace(ServiceDescriptor.Singleton<IAdapterRegistry>(sp => CreateAdapterRegistry(sp)));
        services.TryAddSingleton<IEmbeddingRouteSource>(sp =>
            sp.GetService<ISettingStore>() is { } store ? new SettingEmbeddingRouteSource(store) : new UnsetEmbeddingRouteSource());
        // Endpoint selection (docs/design/92). Nothing changes until a route is bound to a profile, either through
        // IAgentSelectionSetup (the first-run wizard) or Bazaar:Gateway:Selection:Routes:<route> = <profile>.
        services.TryAddSingleton<EndpointStatsTracker>(sp => new EndpointStatsTracker(time: sp.GetRequiredService<TimeProvider>()));
        services.TryAddSingleton<IEndpointStatsTracker>(sp => sp.GetRequiredService<EndpointStatsTracker>());
        services.TryAddSingleton<IPersistentStats>(sp => sp.GetRequiredService<EndpointStatsTracker>());
        services.TryAddSingleton<SelectionInsights>(sp => new SelectionInsights(sp.GetRequiredService<EndpointStatsTracker>(), sp.GetRequiredService<TimeProvider>()));
        services.TryAddSingleton<ISelectionInsights>(sp => sp.GetRequiredService<SelectionInsights>());
        services.AddHostedService(sp => new SelectionStatsPersistence(
            sp.GetRequiredService<IPersistentStats>(),
            sp.GetService<IConfiguration>()?["Bazaar:Gateway:Selection:StatsPath"],
            TimeSpan.FromSeconds(60)));
        services.TryAddSingleton(sp => new EndpointSelector(sp.GetRequiredService<IEndpointStatsTracker>(), time: sp.GetRequiredService<TimeProvider>()));
        services.TryAddSingleton<ProfileBoundRanker>(sp =>
        {
            var ranker = new ProfileBoundRanker(sp.GetRequiredService<EndpointSelector>(), sp.GetRequiredService<SelectionInsights>());
            foreach (var binding in sp.GetService<IConfiguration>()?.GetSection("Bazaar:Gateway:Selection:Routes").GetChildren() ?? [])
            {
                if (!string.IsNullOrWhiteSpace(binding.Value))
                {
                    ranker.BindAsync(binding.Key, binding.Value).GetAwaiter().GetResult();
                }
            }

            // The Claude lane route is always selection-ordered, with identity as a hard tier (doc 05 Claude lane, doc 92).
            var lane = sp.GetRequiredService<IOptions<ClaudeLaneOptions>>().Value;
            if (lane.Enabled)
            {
                ranker.BindAsync(lane.RouteName, new SelectionBinding(lane.Profile, IdentityTiers: true, NativeFirst: lane.NativeFirst)).GetAwaiter().GetResult();
            }

            return ranker;
        });
        services.TryAddSingleton<ICandidateRanker>(sp => sp.GetRequiredService<ProfileBoundRanker>());
        services.TryAddSingleton<IAgentSelectionSetup>(sp => sp.GetRequiredService<ProfileBoundRanker>());
        // Doc 92 "Wizard contract" and "Claude lane route": with the lane on, the first agent's whitelist is the lane route's members. AddFirstRunGatewayRoutes above
        // registered the stored-directory routes first, so a TryAdd here never took effect and a lane-only install (sources set by configuration, no stored
        // provider rows) hired nobody; the choice is made when the routes are asked for.
        services.Replace(ServiceDescriptor.Singleton<Bazaar.Server.Setup.FirstRun.IDefaultAgentRoutes>(sp =>
            sp.GetRequiredService<IOptions<ClaudeLaneOptions>>().Value.Enabled
                ? new ClaudeLaneDefaultAgentRoutes(sp.GetRequiredService<IGatewayDirectory>(), sp.GetRequiredService<IAgentSelectionSetup>(), sp.GetRequiredService<IOptions<ClaudeLaneOptions>>())
                : new Bazaar.Server.Setup.FirstRun.Gateway.GatewayDefaultAgentRoutes(sp.GetRequiredService<Bazaar.Server.Setup.FirstRun.Gateway.IClaudeSourceDirectory>())));
        services.Replace(ServiceDescriptor.Singleton<IModelGateway>(sp => new ModelGateway(
            sp.GetRequiredService<RouteResolver>(),
            sp.GetRequiredService<IGatewayDirectory>(),
            sp.GetRequiredService<IAdapterRegistry>(),
            sp.GetRequiredService<IProviderSecretSource>(),
            sp.GetRequiredService<HealthTracker>(),
            sp.GetRequiredService<UsageRecorder>(),
            priceSource: () => sp.GetService<PriceTable>(),
            quota: new RetryAfterQuotaTracker(sp.GetRequiredService<TimeProvider>()),
            time: sp.GetRequiredService<TimeProvider>(),
            onInternalError: ex => GatewayProviderRowSync.LogInternalError(sp.GetRequiredService<ILoggerFactory>().CreateLogger<ModelGateway>(), ex),
            scrubber: sp.GetRequiredService<SecretScrubber>(),
            ranker: sp.GetRequiredService<ICandidateRanker>(),
            selectionStats: sp.GetRequiredService<IEndpointStatsTracker>(),
            events: ComposeQuotaEvents(sp),

            embeddingProfile: sp.GetRequiredService<IEmbeddingProfile>(),
            embeddingRoute: sp.GetService<IEmbeddingRouteSource>(),
            streamLimits: async ct => sp.GetService<ISettingStore>() is { } store
                ? new GatewayStreamLimits(
                    TimeSpan.FromSeconds(await store.GetAsync(GatewaySettings.FirstEventTimeoutSeconds, cancellationToken: ct).ConfigureAwait(false)),
                    TimeSpan.FromSeconds(await store.GetAsync(GatewaySettings.IdleTimeoutSeconds, cancellationToken: ct).ConfigureAwait(false)))
                : GatewayStreamLimits.Default)));
        return services;
    }

    /// <summary>
    /// The gateway's quota event sink: any registered <see cref="IGatewayEventSink"/> plus, when the presence sources module is loaded,
    /// its quota source (docs/design/23). Null when neither exists, so the gateway keeps its default.
    /// </summary>
    private static IGatewayEventSink? ComposeQuotaEvents(IServiceProvider sp) =>
        CompositeGatewayEventSink.Compose(
            [
                .. sp.GetServices<IGatewayEventSink>(),
                sp.GetService<Bazaar.Server.Presence.Sources.QuotaPresenceSource>() is { } quota ? new QuotaPresenceGatewayEventSink(quota) : null,
            ],
            ex =>
            {
                if (sp.GetService<ILoggerFactory>() is { } loggers)
                {
                    var log = loggers.CreateLogger<ModelGateway>();
                    GatewayEventSinkLog.SinkFailed(log, ex);
                }
            });

    /// <summary>
    /// The FreeLLMAPI options when <see cref="FreeLlmApiComponent"/> is registered, otherwise the disabled defaults. A disabled
    /// component therefore reads as a disabled FreeLLMAPI: no provider, no route, no key.
    /// </summary>
    private static FreeLlmApiOptions FreeLlmApiOptionsOf(IServiceProvider sp) =>
        sp.GetService<IOptions<FreeLlmApiOptions>>()?.Value ?? new FreeLlmApiOptions();

    /// <summary>
    /// The Anthropic options when <see cref="AnthropicDirectComponent"/> is registered and on, otherwise the disabled defaults:
    /// no provider, no route, no key.
    /// </summary>
    private static AnthropicDirectOptions AnthropicDirectOptionsOf(IServiceProvider sp) =>
        sp.GetService<IOptions<AnthropicDirectOptions>>()?.Value ?? new AnthropicDirectOptions();

    /// <summary>
    /// The local runtime options when <see cref="LocalRuntimeComponent"/> is registered and on, otherwise the disabled defaults:
    /// no provider, no route, no key.
    /// </summary>
    private static LocalRuntimeOptions LocalRuntimeOptionsOf(IServiceProvider sp) =>
        sp.GetService<IOptions<LocalRuntimeOptions>>()?.Value ?? new LocalRuntimeOptions();

    private static IProviderSecretSource CreateProviderSecretSource(IServiceProvider sp) =>
        LocalRuntimeWiring.CreateProviderSecretSource(
            LocalRuntimeOptionsOf(sp),
            sp.GetRequiredService<ISecretResolver>(),
            AnthropicDirectWiring.CreateProviderSecretSource(
                AnthropicDirectOptionsOf(sp),
                sp.GetRequiredService<ISecretResolver>(),
                FreeLlmApiWiring.CreateProviderSecretSource(
                    FreeLlmApiOptionsOf(sp),
                    sp.GetRequiredService<ISecretResolver>(),
                    new GatewaySecretSource(sp.GetRequiredService<ISecretResolver>()),
                    sp.GetService<IProviderKeyReferences>()),
                sp.GetService<IProviderKeyReferences>()),
            sp.GetService<IProviderKeyReferences>());

    /// <summary>Builds the registry from every adapter the enabled components registered. Two registrations for one name fail the start.</summary>
    private static DictionaryAdapterRegistry CreateAdapterRegistry(IServiceProvider sp)
    {
        Dictionary<string, IModelAdapter> adapters = new(StringComparer.Ordinal);
        foreach (var registration in sp.GetServices<ModelAdapterRegistration>())
        {
            if (!adapters.TryAdd(registration.WireName, registration.Create(sp)))
            {
                throw new InvalidOperationException($"More than one component registers the gateway adapter '{registration.WireName}'.");
            }
        }

        return new DictionaryAdapterRegistry(adapters);
    }
}
