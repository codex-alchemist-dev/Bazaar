using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Cdax.Jobs;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.AuditAnomaly.Jobs;

/// <summary>Runs the anomaly evaluator on a recurring Jobs entry (doc 48 section 5.6, PROPOSED).</summary>
public sealed class AuditAnomalyJobsComponent : ICdaxModule
{
    public const string IntervalKey = "Bazaar:AuditAnomaly:Jobs:IntervalSeconds";
    public const int DefaultSeconds = 60;
    public const int FloorSeconds = 10;

    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "audit-anomaly-jobs",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: ["audit-anomaly"],
        Provides: ["audit-anomaly:job:evaluate"],
        EnabledByDefault: false,
        Description: "Evaluates the anomaly rules on a schedule through the Jobs module.",
        Tags: ["audit", "security", "optional"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(Manifest);
        services.AddSingleton<AnomalyEvaluateJobHandler>();
        services.AddSingleton<IJobHandler>(sp => sp.GetRequiredService<AnomalyEvaluateJobHandler>());
        services.AddSingleton(new RecurringJob(AnomalyEvaluateJobHandler.JobKind, TimeSpan.FromSeconds(ReadSeconds(configuration))));
    }

    /// <summary>A missing, unreadable or below-floor value uses the default.</summary>
    public static int ReadSeconds(IConfiguration configuration) =>
        int.TryParse(configuration[IntervalKey], out var s) && s >= FloorSeconds ? s : DefaultSeconds;
}
