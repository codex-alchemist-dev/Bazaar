using Bazaar.Degradation;
using Bazaar.Server.Gateway;
using Bazaar.Server.Modules.Health;
using Bazaar.Server.Skimmer.Data;
using Bazaar.Server.Skimmer.Promotion;
using Bazaar.Server.Skimmer.Rules;
using Bazaar.Server.Skimmer.Scoring;
using Bazaar.Server.Skimmer.Settings;
using Bazaar.Server.Skimmer.Shadow;
using Cdax.Core;
using Cdax.Core.Hosting;
using Cdax.Settings;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace Bazaar.Server.Skimmer;

/// <summary>
/// The Skimmer Bouncer in shadow mode (doc 13). Off until the operator enables component <c>skimmer</c>, because the scorer spends
/// model tokens. Settings under <c>Bazaar:Skimmer</c>: <c>Mode</c> (<c>shadow</c> or <c>off</c>; <c>defer</c> is refused until the gates
/// pass), <c>ThresholdBp</c> (7000), <c>ScorerModel</c> (<c>anthropic-direct:claude-haiku-5-5</c>), <c>ScorerTimeoutMs</c> (5000),
/// <c>DmAlwaysWakes</c> (true). The host supplies <c>IModelGateway</c> and <see cref="IGatekeeperPolicySeed"/>, and composes the Postgres
/// provider (<c>AddBazaarSkimmerPostgres</c>) for <see cref="Shadow.IShadowDecisionStore"/> and <see cref="Shadow.IShadowAgentDirectory"/>.
/// </summary>
public sealed class SkimmerComponent : ICdaxModule
{
    /// <summary>The gateway policy subject the scorer calls under.</summary>
    public const string GatekeeperSubject = "gatekeeper";

    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "skimmer",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        SoftDependsOn: ["gateway"],
        Provides: ["skimmer:shadow-gate"],
        EnabledByDefault: false,
        Description: "Skimmer Bouncer in shadow mode: scores incoming chat messages and logs what it would defer, without acting on them.",
        Tags: ["chat", "safety", "optional"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddModuleHealth(Manifest);
        var section = configuration.GetSection("Bazaar:Skimmer");
        var model = section["ScorerModel"] is { Length: > 0 } m ? m : "anthropic-direct:claude-haiku-5-5";
        var mode = Enum.TryParse<SkimmerMode>(section["Mode"], ignoreCase: true, out var parsed) ? parsed : SkimmerMode.Shadow;
        var threshold = int.TryParse(section["ThresholdBp"], out var t) && t is >= 0 and <= 10000 ? t : 7000;
        var timeoutMs = int.TryParse(section["ScorerTimeoutMs"], out var ms) && ms > 0 ? ms : 5000;
        var dmWakes = !bool.TryParse(section["DmAlwaysWakes"], out var dm) || dm;

        services.TryAddEnumerable(ServiceDescriptor.Singleton<ISettingContribution, SkimmerSettingContribution>());
        services.AddSingleton(new ShadowSettings(mode, threshold, TimeSpan.FromMilliseconds(timeoutMs), new GateRuleSettings(dmWakes)));
        services.TryAddSingletonOrUnavailable<IRelevanceScorer>(
            "skimmer",
            "scoring",
            [typeof(IModelGateway)],
            sp => new GatewayRelevanceScorer(sp.GetRequiredService<IModelGateway>(), GatekeeperSubject, model),
            part => new UnavailableRelevanceScorer(part));
        services.TryAddSingleton(sp => new ShadowGate(sp.GetRequiredService<IRelevanceScorer>()));
        services.TryAddSingleton(sp => new ShadowConsumer(
            sp.GetRequiredService<ShadowGate>(),
            sp.GetRequiredService<IShadowMessageSource>(),
            sp.GetRequiredService<IShadowDecisionStore>(),
            model));

        // Promotion (doc 13): off unless skimmer.mode is defer AND the promotion gate passes AND an inbox sink is registered (PromotionGuard). With the
        // default mode nothing below is ever called; every missing piece makes the guard say no, so nothing wakes early.
        var cap = int.TryParse(section["ScoredWakeCapPerHour"], out var capValue) ? capValue : 20;
        var outageThreshold = int.TryParse(section["OutageFailureThreshold"], out var ot) && ot >= 1 ? ot : 3;
        services.AddSingleton(new PromotionSettings(ScoredWakeCapPerHour: cap, OutageFailureThreshold: outageThreshold));
        services.TryAddSingleton<ScorerOutageMonitor>();
        services.TryAddSingleton<IPromotionSettingsProvider>(sp => new PromotionSettingsProvider(
            sp.GetRequiredService<PromotionSettings>(), sp.GetService<ISettingStore>()));
        services.TryAddSingleton(sp => new PromotionPolicy(
            sp.GetService<IScoredWakeLedger>(), sp.GetRequiredService<ScorerOutageMonitor>(), sp.GetService<TimeProvider>(), sp.GetService<IAgentCurfewProbe>()));
        services.TryAddSingleton(sp => new PromotionGuard(
            sp.GetRequiredService<ShadowSettings>(),
            sp.GetService<IPromotionSink>(),
            ct => sp.GetRequiredService<ShadowMetricsReport>().ComputeAsync(ct),
            sp.GetService<TimeProvider>()));
        services.TryAddSingleton(sp => new ForcedWakeSweeper(
            sp.GetService<IOverdueDigestSource>(),
            sp.GetService<IPromotionSink>(),
            sp.GetService<IAgentCurfewProbe>(),
            sp.GetRequiredService<IPromotionSettingsProvider>(),
            sp.GetRequiredService<PromotionGuard>(),
            sp.GetService<TimeProvider>()));
        services.TryAddSingleton(sp => new PromotionConsumer(
            sp.GetRequiredService<ShadowGate>(),
            sp.GetRequiredService<IShadowMessageSource>(),
            sp.GetRequiredService<IShadowDecisionStore>(),
            sp.GetRequiredService<PromotionPolicy>(),
            sp.GetRequiredService<IPromotionSettingsProvider>(),
            sp.GetService<IPromotionSink>() ?? UnavailablePromotionSink.Instance,
            sp.GetRequiredService<PromotionGuard>(),
            model));

        // Measurement (doc 13): the flag and owner-review writers and the promotion-gate report. Each resolves its provider when asked,
        // so with no label store or label reader registered the shadow gate itself still runs (the report is just unavailable).
        services.TryAddSingleton(sp => new Bazaar.Server.Skimmer.Labels.GateFlagService(
            sp.GetRequiredService<IGateLabelStore>(), sp.GetRequiredService<IWakeDecisionReader>()));
        services.TryAddSingleton(sp => new Bazaar.Server.Skimmer.Labels.OwnerReviewService(
            sp.GetRequiredService<IGateLabelStore>(), sp.GetRequiredService<IWakeDecisionReader>()));
        services.TryAddSingleton(sp => new ShadowMetricsReport(
            sp.GetRequiredService<IShadowLabelSource>(), sp.GetRequiredService<ISettingStore>()));
        // Retention of the derived decision and label tables (doc 13, "Retention" [PROPOSED]). Both settings default to keep-forever, and the
        // handler does nothing when the settings store or the Postgres retention store is not registered, so this never fails a host.
        services.TryAddSingleton(sp => new Retention.SkimmerRetentionJobHandler(
            sp.GetService<ISkimmerRetentionStore>(), sp.GetService<ISettingStore>(), sp.GetService<TimeProvider>() ?? TimeProvider.System,
            sp.GetService<Microsoft.Extensions.Logging.ILogger<Retention.SkimmerRetentionJobHandler>>()));
        services.AddSingleton<Cdax.Jobs.IJobHandler>(sp => sp.GetRequiredService<Retention.SkimmerRetentionJobHandler>());
        services.AddSingleton(new Cdax.Jobs.RecurringJob(Retention.SkimmerRetentionJobHandler.JobKind, TimeSpan.FromHours(24)));
        services.AddHostedServiceOrIdle("skimmer", "policy-seed", [typeof(IGatekeeperPolicySeed)], sp => new GatekeeperPolicySeeder(sp.GetRequiredService<IGatekeeperPolicySeed>(), model));
    }
}

/// <summary>Writes the <c>gatekeeper</c> policy at start, so the scorer's first call is not denied as an unknown agent.</summary>
internal sealed class GatekeeperPolicySeeder(IGatekeeperPolicySeed seed, string model) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken) => seed.EnsureAsync(model, cancellationToken);

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}

/// <summary>The stand-in while the gateway is missing: scoring fails closed, so nothing is promoted on a guess.</summary>
internal sealed class UnavailableRelevanceScorer(DegradedPart part) : IRelevanceScorer
{
    public Task<IReadOnlyList<RelevanceResult>> ScoreAsync(ScoreRequest request, CancellationToken ct) =>
        Task.FromException<IReadOnlyList<RelevanceResult>>(new PartUnavailableException(part));
}
