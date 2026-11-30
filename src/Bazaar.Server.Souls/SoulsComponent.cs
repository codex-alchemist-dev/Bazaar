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
        SoftDependsOn: ["security"],
        Provides: ["feature:souls"],
        Description: "Soul charter source and writer, judgment writer and retirement coordinator.",
        SingleOwnerSeams: ["ISoulCharterSource"],
        Tags: ["agents", "identity"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);

        services.TryAddSingleton<ISoulCharterSource>(sp => new VaultSoulCharterSource(
            sp.GetRequiredService<ISoulBindings>(),
            sp.GetRequiredService<ISoulVersioning>(),
            sp.GetRequiredService<IVaultPageReader>()));
        services.TryAddSingleton<ISoulCharterWriter>(sp => new VaultSoulCharterWriter(sp.GetRequiredService<IVaultPageWriter>()));

        // The decision files go to the Vault writer (doc 18). Without a configured Vault the writer is absent: the judgment writer
        // still resolves and a judgment fails loudly when recorded.
        services.TryAddSingleton<IDecisionFileWriter>(sp => new VaultDecisionFileWriter(sp.GetService<IVaultWriter>()));
        services.AddJudgmentWriter();

        services.TryAddSingleton(sp => new RetirementCoordinator(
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
        services.TryAddSingleton<SoulRetirementObserver>(sp => new SoulRetirementObserver(
            sp.GetRequiredService<ISoulBindings>(),
            sp.GetRequiredService<RetirementCoordinator>(),
            sp.GetRequiredService<RetirementRequestFactory>(),
            sp.GetRequiredService<VmRetentionFollowUp>(),
            sp.GetService<TimeProvider>()));
        services.TryAddSingleton(sp => new VmRetentionSweepJobHandler(
            sp.GetRequiredService<SoulRetirementObserver>(),
            sp.GetRequiredService<VmRetentionFollowUp>(),
            sp.GetService<TimeProvider>() ?? TimeProvider.System,
            sp.GetService<IOwnerApprovalEnqueuer>(),
            sp.GetService<IApprovalStore>()));
        services.AddSingleton<IJobHandler>(sp => sp.GetRequiredService<VmRetentionSweepJobHandler>());
        services.TryAddSingleton<IAgentLifecycleObserver>(sp => sp.GetRequiredService<SoulRetirementObserver>());
    }
}
