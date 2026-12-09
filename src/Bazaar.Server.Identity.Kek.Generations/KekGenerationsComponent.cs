using Bazaar.Server.Modules.Health;
using Bazaar.Server.Security.Audit;
using Cdax.Core;
using Cdax.Core.Hosting;
using Cdax.Jobs;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Identity.Kek.Generations;

/// <summary>
/// Retired KEK generation cleanup and the re-wrap pass (doc 14, "Retired generation cleanup and the re-wrap pass", PROPOSED). Registers the Jobs
/// module's two recurring jobs, <c>kek.generation_rewrap</c> and <c>kek.generation_cleanup</c>, every <c>Bazaar:Identity:Kek:CleanupIntervalHours</c>
/// hours (default 24; 0 registers neither). Fail closed: the handlers only change anything when the active KEK provider holds generations, an audit
/// sink exists and no store or consumer blocks; otherwise they record a result that says why and health reports the missing part.
/// </summary>
public sealed class KekGenerationsComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "identity-kek-generations",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        SoftDependsOn: ["identity-kek", "jobs"],
        Provides: ["identity:kek:generation-cleanup"],
        Description: "Retired KEK generation cleanup: a scheduled re-wrap pass and a checked, audited deletion of old key generations.",
        Tags: ["identity", "secrets", "jobs"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        var schedule = KekGenerationJobOptions.From(configuration);
        var retention = KekGenerationOptions.From(configuration);
        services.AddModuleHealth(
            Manifest,
            ModuleProbe.Of(schedule.Enabled ? "schedule" : "schedule-off-interval-0", _ => schedule.Enabled ? ProbeOutcome.Ok : ProbeOutcome.NotWired),
            ModuleProbe.Of("jobs-and-database", sp => sp.GetService<IJobStore>() is null ? ProbeOutcome.NotWired : ProbeOutcome.Ok),
            ModuleProbe.Of("versioned-kek-provider", sp => Resolve(sp, () => sp.GetService<IKekProvider>() is IVersionedKekProvider) ? ProbeOutcome.Ok : ProbeOutcome.NotWired),
            ModuleProbe.Of("rewrap-stores", sp => sp.GetService<IKekRewrapStore>() is null ? ProbeOutcome.NotWired : ProbeOutcome.Ok),
            ModuleProbe.Of("audit-sink", sp => sp.GetService<IKekAuditSink>() is not null || sp.GetService<IAuditLog>() is not null ? ProbeOutcome.Ok : ProbeOutcome.NotWired));

        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton(new KekWrapConsumerCatalog(services));
        services.AddSingleton<KekGenerationJobLog>();
        services.AddSingleton(sp => new KekGenerationMaintenanceFactory(sp, retention));
        if (!schedule.Enabled)
        {
            return;
        }

        services.AddSingleton<IJobHandler>(sp => new KekGenerationRewrapJobHandler(sp.GetRequiredService<KekGenerationMaintenanceFactory>().Create, sp.GetRequiredService<KekGenerationJobLog>()));
        services.AddSingleton<IJobHandler>(sp => new KekGenerationCleanupJobHandler(sp.GetRequiredService<KekGenerationMaintenanceFactory>().Create, sp.GetRequiredService<KekGenerationJobLog>()));
        services.AddSingleton(new RecurringJob(KekGenerationMaintenance.RewrapJobKind, schedule.Interval));
        services.AddSingleton(new RecurringJob(KekGenerationMaintenance.CleanupJobKind, schedule.Interval));
    }

    private static bool Resolve(IServiceProvider _, Func<bool> check)
    {
        try
        {
            return check();
        }
#pragma warning disable CA1031 // a KEK that cannot open is reported as not wired, never as an exception text
        catch (Exception)
#pragma warning restore CA1031
        {
            return false;
        }
    }
}

/// <summary>Builds the maintenance from the container when a job runs, so a KEK that cannot open is a result of the job and not a start failure.</summary>
public sealed class KekGenerationMaintenanceFactory(IServiceProvider services, KekGenerationOptions options)
{
    /// <summary>The maintenance, or null when the host has no KEK provider that holds generations.</summary>
    public KekGenerationMaintenance? Create()
    {
        IKekProvider? kek;
        try
        {
            kek = services.GetService<IKekProvider>();
        }
#pragma warning disable CA1031 // an unopenable KEK means nothing can be done; the job reports it
        catch (Exception)
#pragma warning restore CA1031
        {
            return null;
        }

        if (kek is not IVersionedKekProvider versioned)
        {
            return null;
        }

        var catalog = services.GetRequiredService<KekWrapConsumerCatalog>();
        var audit = services.GetService<IKekAuditSink>()
            ?? (services.GetService<IAuditLog>() is { } log ? new AuditLogKekSink(log, "kek-generations", services.GetService<TimeProvider>()) : null);
        return new KekGenerationMaintenance(
            versioned,
            [.. services.GetServices<IKekRewrapStore>()],
            [.. services.GetServices<IKekKeyedRewrapStore>().Concat(services.GetServices<IKekGenerationKeyedRewrapStore>())],
            audit,
            () => [.. catalog.Installed(services).Select(c => new KekBlockedStore(c.Name, "no re-wrap store: " + c.Reason))],
            services.GetService<TimeProvider>() ?? TimeProvider.System,
            options);
    }
}
