using Bazaar.Degradation;
using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Cdax.Kodo.Responder;
using Cdax.Kodo.Rings;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace Bazaar.Server.Rollout;

/// <summary>
/// The staged-ring rollout driver as an optional module (doc 49 sections 6 and 7; doc 46 section 16.11): the persisted release record, the
/// evaluation job, update-offer filtering, halt alerts and the approval-backed resume. Without it no build is gated, and the update feed
/// serves whatever it was given (the pre-driver behaviour). Without a store it reports degraded and no build moves.
/// </summary>
public sealed class RolloutComponent : ICdaxModule
{
    /// <summary>The component manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "rollout",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        SoftDependsOn: ["rollout-postgres", "kodo", "security", "audit", "alerts", "release-sbom"],
        Provides: ["feature:release-rollout"],
        Description: "Staged-ring rollout driver: release records, health-gated ring promotion, auto-halt, offer filtering and approval-backed resume.",
        Tags: ["operations", "updates"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddModuleHealth(
            Manifest,
            ModuleProbe.Resolves<IRolloutStore>("rollout-store"),
            ModuleProbe.Resolves<ICohortSignalSource>("cohort-signals"),
            ModuleProbe.Resolves<IRolloutAlertSink>("alert-sink"),
            ModuleProbe.Resolves<IRolloutService>("driver"));
        services.TryAddSingleton(RolloutOptions.Read(configuration.GetSection(RolloutOptions.SectionName)));
        services.TryAddSingleton(TimeProvider.System);
        // The driver needs a store. Without one it resolves to null (never throws), health names the gap, no offer filter is built and no build moves.
        services.AddDegradationNeed(Manifest.Id, "driver", typeof(IRolloutStore));
        services.AddDegradationNeed(Manifest.Id, "cohort-signals", typeof(ICohortSignalSource));
        services.AddDegradationNeed(Manifest.Id, "alert-sink", typeof(IRolloutAlertSink));
        // The shipped sink publishes through the Alerts module when it is composed (red tier for a halt). A host may register its own sink first.
        services.TryAddSingleton<IRolloutAlertSink>(sp => sp.GetService<Bazaar.Server.Alerts.IAlertPublisher>() is { } publisher ? new AlertPublisherRolloutSink(publisher) : null!);
        services.TryAddSingleton<IRingMembership>(sp => new KodoRingMembership(sp.GetRequiredService<RolloutOptions>()));
        services.TryAddSingleton<RolloutDriver>(sp => BuildDriver(sp)!);
        services.TryAddSingleton<IRolloutService>(sp => sp.GetRequiredService<RolloutDriver>());
        services.TryAddSingleton<IRolloutOfferFilter>(sp => BuildFilter(sp)!);
        services.AddHostedService(sp => new RolloutEvaluationService(
            sp.GetService<RolloutDriver>(), sp.GetRequiredService<RolloutOptions>(), sp.GetRequiredService<TimeProvider>(), sp.GetRequiredService<ILogger<RolloutEvaluationService>>()));
    }

    internal static RolloutDriver? BuildDriver(IServiceProvider sp)
    {
        IRolloutStore? store = sp.GetOptional<IRolloutStore>("rollout", "driver");
        if (store is null)
        {
            return null;
        }

        IApprovalGate? gate = sp.GetService<IApprovalGate>();
        return new RolloutDriver(
            store,
            sp.GetRequiredService<RolloutOptions>(),
            sp.GetRequiredService<TimeProvider>(),
            sp.GetRequiredService<ILogger<RolloutDriver>>(),
            sp.GetService<ICohortSignalSource>(),
            sp.GetService<IRolloutAlertSink>(),
            sp.GetService<Bazaar.Server.Security.Audit.IAuditLog>(),
            gate is null ? null : new ApprovalRingResumeGate(gate),
            sp.GetService<Bazaar.Release.Sbom.IReleasePromotionGate>(),
            sp.GetService<IRolloutRollbackRequester>());
    }

    internal static RolloutOfferFilter? BuildFilter(IServiceProvider sp)
    {
        IRolloutStore? store = sp.GetOptional<IRolloutStore>("rollout", "driver");
        return store is null
            ? null
            : new RolloutOfferFilter(store, sp.GetRequiredService<IRingMembership>(), sp.GetRequiredService<RolloutOptions>(), sp.GetRequiredService<ILogger<RolloutOfferFilter>>());
    }
}
