using Bazaar.Server.Modules.Health;
using Bazaar.Server.Support.Abstractions;
using Cdax.Core;
using Cdax.Core.Hosting;
using Cdax.Settings;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Support;

/// <summary>
/// Support tickets (docs/design/77-status-incidents-and-support.md section 9): humans report problems, staff work them, agents may
/// file a narrow lane of requests for the human queue. Ports without a production binding fail closed or narrow: the default
/// capability checker grants only <c>support.file</c> to human members, so nobody is staff until the host binds the roles module.
/// The SQL (<c>Sql/components/support/</c>) is embedded here; the default store is in memory until a Postgres store binds
/// <see cref="ITicketStore"/>.
/// </summary>
public sealed class SupportComponent : ICdaxModule
{
    /// <summary>A queue with an unassigned open ticket older than this is reported as a warning (doc 77 section 17, non-critical).</summary>
    public static readonly TimeSpan UnassignedWarnAfter = TimeSpan.FromHours(24);

    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "support",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: ["audit", "identity"],
        Provides: ["feature:support"],
        SoftDependsOn: ["gc", "blobs", "kodo", "crash-reports", "status-incidents", "erasure"],
        EnabledByDefault: false,
        Description: "Support tickets: people report problems, staff work them, agents may file access and platform requests for the human queue.",
        Tags: ["support", "tickets"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(
            Manifest,
            ModuleProbe.Of("support.store", sp => StoreBound(sp) ? ProbeOutcome.Ok : ProbeOutcome.NotWired),
            new ModuleProbe("support.sweep.age", (sp, ct) => StoreBound(sp) ? SweepAgeAsync(sp, ct) : ValueTask.FromResult(ProbeOutcome.NotWired)),
            new ModuleProbe("support.queue.oldest_unassigned_minutes", (sp, ct) => StoreBound(sp) ? OldestUnassignedAsync(sp, ct) : ValueTask.FromResult(ProbeOutcome.NotWired)));
        AddBazaarSupport(services);
    }

    /// <summary>Registers the module's services and defaults for every port with no production binding.</summary>
    public static IServiceCollection AddBazaarSupport(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ISettingContribution, SupportSettingContribution>());
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<ISupportOptionsProvider, DefaultSupportOptionsProvider>();
        // No default store: a host binds the Postgres provider (the SQL ships here). Until then resolving the store fails with a clear message.
        services.TryAddSingleton<ITicketStore>(_ => throw Unbound());
        services.TryAddSingleton<ISupportCapabilityChecker, FileOnlyCapabilityChecker>();
        services.TryAddSingleton<SupportAudit>();
        services.TryAddSingleton<SupportCounters>();
        services.TryAddSingleton<SupportSweepState>();
        services.TryAddSingleton<TicketService>();
        services.TryAddSingleton<ITicketService>(sp => sp.GetRequiredService<TicketService>());
        services.TryAddSingleton<ISupportReasonLinks, SupportReasonLinks>();
        services.TryAddSingleton<AutoCloseSweep>();
        services.AddSingleton<Microsoft.Extensions.Hosting.IHostedService>(sp =>
            StoreBound(sp) ? ActivatorUtilities.CreateInstance<AutoCloseSweepService>(sp) : new DormantHostedService());
        return services;
    }

    private static InvalidOperationException Unbound() =>
        new("No ITicketStore is bound. Bind a store provider for support (the SQL is embedded in Bazaar.Server.Support).");

    private static bool StoreBound(IServiceProvider sp)
    {
        try
        {
            _ = sp.GetService<ITicketStore>();
            return true;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    /// <summary>A hosted service that does nothing, bound in place of the sweep when no store is bound.</summary>
    private sealed class DormantHostedService : Microsoft.Extensions.Hosting.BackgroundService
    {
        protected override Task ExecuteAsync(CancellationToken stoppingToken) => Task.CompletedTask;
    }

    private static ValueTask<ProbeOutcome> SweepAgeAsync(IServiceProvider sp, CancellationToken ct)
    {
        var last = sp.GetRequiredService<SupportSweepState>().LastSweepAt;
        var now = sp.GetRequiredService<TimeProvider>().GetUtcNow();
        return ValueTask.FromResult(last is not null && now - last <= AutoCloseSweepService.Interval * 4 ? ProbeOutcome.Ok : ProbeOutcome.NotWired);
    }

    private static async ValueTask<ProbeOutcome> OldestUnassignedAsync(IServiceProvider sp, CancellationToken ct)
    {
        var oldest = await sp.GetRequiredService<ITicketStore>().OldestUnassignedOpenAsync(ct).ConfigureAwait(false);
        var now = sp.GetRequiredService<TimeProvider>().GetUtcNow();
        return oldest is null || now - oldest <= UnassignedWarnAfter ? ProbeOutcome.Ok : ProbeOutcome.NotWired;
    }
}
