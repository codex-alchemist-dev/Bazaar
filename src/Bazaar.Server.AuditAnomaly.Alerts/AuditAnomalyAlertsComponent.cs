using Bazaar.Server.Alerts;
using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.AuditAnomaly.Alerts;

/// <summary>Notices for the anomaly module through Alerts (doc 48 section 5.6 host adapters, PROPOSED).</summary>
public sealed class AuditAnomalyAlertsComponent : ICdaxModule
{
    public const string TierKeyPrefix = "Bazaar:AuditAnomaly:Alerts:Tier:";

    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "audit-anomaly-alerts",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: ["audit-anomaly"],
        SoftDependsOn: ["alerts"],
        Provides: ["audit-anomaly:sink:alerts"],
        EnabledByDefault: false,
        Description: "Publishes each anomaly alert to the owner's devices and security reviewers through the Alerts module.",
        Tags: ["audit", "security", "optional"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(Manifest, ModuleProbe.Resolves<IAlertPublisher>("alert-publisher"));
        var d = new AnomalyTierMap();
        var tiers = new AnomalyTierMap(
            Pick(configuration, "Low", d.Low), Pick(configuration, "Medium", d.Medium), Pick(configuration, "High", d.High), Pick(configuration, "Critical", d.Critical));
        services.TryAddSingleton(tiers);
        services.Replace(ServiceDescriptor.Singleton<IAnomalyAlertSink>(sp =>
            new AlertsAnomalySink(sp.GetService<IAlertPublisher>() ?? NoPublisher.Instance, sp.GetRequiredService<AnomalyTierMap>())));
    }

    private static string Pick(IConfiguration configuration, string severity, string fallback) =>
        configuration[TierKeyPrefix + severity] is { Length: > 0 } v ? v : fallback;

    private sealed class NoPublisher : IAlertPublisher
    {
        public static readonly NoPublisher Instance = new();

        public ValueTask<AlertPublishResult?> PublishAsync(AlertPublication publication, CancellationToken ct = default) => ValueTask.FromResult<AlertPublishResult?>(null);

        public ValueTask ResolveAsync(string fingerprint, string producer, CancellationToken ct = default) => ValueTask.CompletedTask;
    }
}
