using Bazaar.Degradation;
using Bazaar.Server.Council.Data;
using Bazaar.Server.Council.Escalation;
using Bazaar.Server.Council.Service;
using Bazaar.Server.Gc.Write;
using Bazaar.Server.Security.Approvals;
using Bazaar.Server.Vault.Writes;
using Cdax.Settings;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Council.Hosting;

/// <summary>
/// Registrations for the Council's non-SQL adapters (doc 10; doc 40). The SQL adapters live in <c>Bazaar.Server.Council.Postgres</c>,
/// and the host calls these next to <c>AddBazaarCouncilPostgres</c>. Each adapter resolves its dependencies when first requested, so
/// a host without a Vault or an approvals queue fails at the first use, not at start. Every registration is <c>TryAdd</c>.
/// </summary>
public static class CouncilHostingRegistration
{
    /// <summary>
    /// Registers <see cref="ICouncilDecisionWriter"/> as the Vault decision writer. The <see cref="IVaultWriter"/> is resolved when a
    /// decision is first recorded, not when the port is requested, so the Council service resolves on a host with no Vault
    /// repository configured (the Vault is a soft dependency of the Council component); recording a decision there fails with the
    /// <see cref="PartUnavailableException"/> (BAZAAR-COMPONENTS.md 4.3).
    /// </summary>
    public static IServiceCollection AddBazaarCouncilDecisionVault(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingletonOrUnavailable<ICouncilDecisionWriter>(
            "council-hosting",
            "decision-vault",
            [typeof(IVaultWriter)],
            sp => new CouncilDecisionVaultAdapter((draft, ct) => sp.GetRequiredService<IVaultWriter>().CreateDecisionAsync(draft, ct)),
            part => new UnavailableCouncilDecisionWriter(part));
        return services;
    }

    /// <summary>
    /// Registers the Council ports that need GC and approvals types: <see cref="ICouncilGcEvents"/> over <see cref="IGcLogWriter"/>, and
    /// <see cref="ICouncilOwnerNotifier"/> over the owner approvals queue (an owner card per escalated vote and re-notify round; doc 10
    /// Escalation). The Npgsql-backed <see cref="IGcMembership"/> and <see cref="ICouncilReasoningCipher"/> are registered by
    /// <c>AddBazaarCouncilPostgres</c>. <c>TryAdd</c>, so a host or test can replace any of them.
    /// </summary>
    public static IServiceCollection AddBazaarCouncilHostAdapters(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<ICouncilGcEvents>(sp => new CouncilGcEventsAdapter(sp.GetRequiredService<IGcLogWriter>()));
        services.TryAddSingletonOrUnavailable<ICouncilOwnerNotifier>(
            "council-hosting",
            "owner-notifier",
            [typeof(IOwnerApprovalEnqueuer)],
            sp => new OwnerQueueCouncilOwnerNotifier(
                sp.GetRequiredService<IOwnerApprovalEnqueuer>(),
                sp.GetService<TimeProvider>() ?? TimeProvider.System,
                sp.GetService<CouncilEscalationOptions>() ?? new CouncilEscalationOptions(),
                sp.GetService<ICouncilEscalationRenotifySource>()),
            part => new UnavailableCouncilOwnerNotifier(part));
        return services;
    }

    /// <summary>
    /// Wires the <c>council.*</c> settings into the Council (doc 10, Settings; doc 40). When an <see cref="ISettingStore"/> is registered,
    /// <see cref="CouncilOptions"/> is replaced by the value <see cref="SettingsCouncilOptionsProvider"/> reads when the Council service
    /// is first resolved (a change applies at the next restart), and <see cref="ICouncilDissentShareSource"/> reads
    /// <c>council.followup_dissent_share</c> at each tally. Without a settings store the component's defaults stand. Call it after the
    /// components are added, because the Council component registers the default <see cref="CouncilOptions"/> first.
    /// </summary>
    public static IServiceCollection AddBazaarCouncilSettings(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (!services.Any(d => d.ServiceType == typeof(ISettingStore)))
        {
            return services;
        }

        services.TryAddSingleton(sp => new SettingsCouncilOptionsProvider(sp.GetRequiredService<ISettingStore>()));
        services.Replace(ServiceDescriptor.Singleton(sp =>
            sp.GetRequiredService<SettingsCouncilOptionsProvider>().LoadAsync().GetAwaiter().GetResult()));
        // The service builds on first use, so the settings read waits until after the data volume guard (doc 63 section 5).
        if (services.Any(d => d.ServiceType == typeof(ICouncilService) && d.ImplementationType == typeof(CouncilService)))
        {
            services.Replace(ServiceDescriptor.Singleton<ICouncilService>(sp =>
                new LazyCouncilService(() => ActivatorUtilities.CreateInstance<CouncilService>(sp))));
        }

        services.TryAddSingleton<ICouncilDissentShareSource>(sp => new SettingsCouncilDissentShareSource(sp.GetRequiredService<ISettingStore>()));
        return services;
    }
}

/// <summary>The decision writer while the Vault writer is missing. Recording a decision fails with <see cref="PartUnavailableException"/>.</summary>
internal sealed class UnavailableCouncilDecisionWriter(DegradedPart part) : ICouncilDecisionWriter
{
    public Task<int> WriteDecisionAsync(Guid voteId, string slug, string markdownBody, CancellationToken ct) =>
        Task.FromException<int>(new PartUnavailableException(part));
}

/// <summary>The owner notifier while the approvals queue is missing. Each escalation alert fails with <see cref="PartUnavailableException"/>.</summary>
internal sealed class UnavailableCouncilOwnerNotifier(DegradedPart part) : ICouncilOwnerNotifier
{
    public Task NotifyEscalationAsync(EscalatedVote vote, CancellationToken ct) =>
        Task.FromException(new PartUnavailableException(part));
}
