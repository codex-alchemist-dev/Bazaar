using Bazaar.Degradation;
using Bazaar.Server.Agents.Data;
using Bazaar.Server.Modules.Health;
using Bazaar.Server.Security.Approvals;
using Bazaar.Server.Souls.Charter;
using Bazaar.Server.Souls.Judgments;
using Bazaar.Server.Souls.Retirement;
using Bazaar.Server.Vault.Reads;
using Bazaar.Server.Vault.Writes;
using Bazaar.Souls.Abstractions;
using Cdax.Core;
using Cdax.Core.Hosting;
using Cdax.Jobs;
using Cdax.Settings;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Souls;

/// <summary>
/// Souls as a Bazaar Component (docs/design/BAZAAR-COMPONENTS.md, doc 07). Registers the charter source and writer (work package 3,
/// doc 18 layout), the judgment writer (WP4), and the retirement coordinator with its lifecycle observer (WP6). The Postgres
/// stores (bindings, versions, retirement ledger) come from the Souls Postgres provider. The Passport and token revokers come from
/// Identity and the VM disk retirer from Vms, each behind a Souls.Abstractions port; resolution fails loudly when one is missing.
/// </summary>
/// <remarks>
/// Not registered on purpose: <c>BundleExporter</c> and <c>BundleImporter</c>. Export signing (doc 07 Q6) and the import verifier have
/// no production implementation (the signing tool is unverified), so bundles are not exposed; <c>FakeBundleSigner</c> stays test-only.
/// </remarks>
public sealed class SoulsComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "souls",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        Provides: ["feature:souls"],
        Description: "Soul charter source and writer, judgment writer and retirement coordinator.",
        SingleOwnerSeams: ["ISoulCharterSource"],
        SoftDependsOn: ["identity", "security", "vault", "vms"],
        Tags: ["agents", "identity"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);

        // The charter is stored in the Vault and the retirement steps revoke Passport, tokens and VM disks. Each of those is another
        // module, so each part is built only when its services are there and answers "unavailable" when not (BAZAAR-COMPONENTS.md 4.3).
        // The charter source is a single-owner seam, so it has no stand-in class: it resolves to null and readers use GetService.
        services.TryAddSingletonOrNull<ISoulCharterSource>(
            "souls",
            "charter-read",
            [typeof(ISoulBindings), typeof(ISoulVersioning), typeof(IVaultPageReader)],
            sp => new VaultSoulCharterSource(
                sp.GetRequiredService<ISoulBindings>(),
                sp.GetRequiredService<ISoulVersioning>(),
                sp.GetRequiredService<IVaultPageReader>()));
        services.TryAddSingletonOrUnavailable<ISoulCharterWriter>(
            "souls",
            "charter-write",
            [typeof(IVaultPageWriter)],
            sp => new VaultSoulCharterWriter(sp.GetRequiredService<IVaultPageWriter>()),
            part => new UnavailableSouls(part));

        // The decision files go to the Vault writer (doc 18). Without a configured Vault the writer is absent: the judgment writer
        // still resolves and a judgment fails loudly when recorded.
        services.TryAddSingleton<IDecisionFileWriter>(sp => new VaultDecisionFileWriter(sp.GetService<IVaultWriter>()));
        services.AddJudgmentWriter();

        Type[] retirement = [typeof(IPassportRevoker), typeof(ITokenRevoker), typeof(IVmDiskRetirer), typeof(ISoulBindings)];
        services.TryAddSingletonOrNull(
            "souls",
            "retirement",
            retirement,
            sp => new RetirementCoordinator(
                sp.GetRequiredService<IPassportRevoker>(),
                sp.GetRequiredService<ITokenRevoker>(),
                sp.GetRequiredService<IVmDiskRetirer>(),
                sp.GetRequiredService<IRetirementLedger>(),
                sp.GetService<TimeProvider>() ?? TimeProvider.System,
                sp.GetService<ISoulBindingAdmin>()));
        // VM disk retention (doc 07 soul.retirement.*): the keys, the policy (the most protective one without a settings store), and the
        // request factory. The VM source comes from the Vms module; without it the request has no VM steps.
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ISettingContribution, SoulRetirementSettingContribution>());
        services.TryAddSingleton<IVmRetentionPolicy>(sp => sp.GetService<ISettingStore>() is { } store
            ? new SettingsVmRetentionPolicy(store)
            : new DefaultVmRetentionPolicy());
        services.TryAddSingleton(sp => new RetirementRequestFactory(
            sp.GetService<IRetirementVmSource>(),
            sp.GetRequiredService<IVmRetentionPolicy>(),
            sp.GetService<TimeProvider>() ?? TimeProvider.System));
        // The follow-up for held disks (doc 07): an owner confirmation card and a job that releases day-window disks. Both need
        // other modules (Security approvals, Jobs) and degrade without them: no card, no job, the owner confirms by command.
        services.TryAddSingleton(sp => new VmRetentionFollowUp(sp.GetService<IJobStore>(), sp.GetService<TimeProvider>() ?? TimeProvider.System));
        Type[] observerNeeds = [.. retirement, typeof(RetirementRequestFactory)];
        services.TryAddSingletonOrNull<SoulRetirementObserver>(
            "souls",
            "retirement",
            observerNeeds,
            sp => new SoulRetirementObserver(
                sp.GetRequiredService<ISoulBindings>(),
                sp.GetRequiredService<RetirementCoordinator>(),
                sp.GetRequiredService<RetirementRequestFactory>(),
                sp.GetRequiredService<VmRetentionFollowUp>(),
                sp.GetService<TimeProvider>()));
        // Retirement fails closed: an agent whose credentials cannot be revoked is not reported as retired.
        services.TryAddSingletonOrUnavailable<IAgentLifecycleObserver>(
            "souls",
            "retirement",
            observerNeeds,
            sp => sp.GetRequiredService<SoulRetirementObserver>(),
            part => new UnavailableSouls(part));
        services.TryAddSingleton(sp => sp.GetService<SoulRetirementObserver>() is { } observer
            ? new VmRetentionSweepJobHandler(
                observer,
                sp.GetRequiredService<VmRetentionFollowUp>(),
                sp.GetService<TimeProvider>() ?? TimeProvider.System,
                sp.GetService<IOwnerApprovalEnqueuer>(),
                sp.GetService<IApprovalStore>())
            : null!);
        services.AddSingleton<IJobHandler>(sp => sp.GetService<VmRetentionSweepJobHandler>() is { } handler
            ? handler
            : new UnavailableRetentionSweep(sp.Missing("souls", "retirement", observerNeeds)));
    }
}

/// <summary>The stand-in while the Vault, Passport, token or VM services are missing. Every write or retirement fails closed.</summary>
internal sealed class UnavailableSouls(DegradedPart part) : ISoulCharterWriter, IAgentLifecycleObserver
{
    public Task<string> WriteCharterAsync(Guid agentId, string charterText, string author, CancellationToken cancellationToken) =>
        Task.FromException<string>(new PartUnavailableException(part));

    public Task AgentRetiredAsync(Guid agentId, CancellationToken cancellationToken) =>
        Task.FromException(new PartUnavailableException(part));
}

/// <summary>The retention sweep job while retirement is unavailable. The job fails and is retried once the missing modules are enabled.</summary>
internal sealed class UnavailableRetentionSweep(DegradedPart? part) : IJobHandler
{
    public string Kind => VmRetentionFollowUp.JobKind;

    public Task HandleAsync(JobRecord job, CancellationToken ct) =>
        Task.FromException(new PartUnavailableException(part ?? new DegradedPart("souls", "retirement", [])));
}
