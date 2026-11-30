using System.Text.Json;
using Bazaar.Server.AgentSafety.Containment;
using Bazaar.Server.Settings;
using Bazaar.Server.VmEgress;
using Bazaar.Server.VmEgress.Approvals;
using Bazaar.Server.VmEgress.Approvals.Security;
using Bazaar.Server.VmEgress.Enforcers;
using Bazaar.Server.VmEgress.HyperV;
using Bazaar.Server.VmEgress.Nftables;
using Bazaar.Server.VmGuestNonce;
using Bazaar.Server.VmGuestNonce.Postgres;
using Bazaar.Server.VmMounts;
using Bazaar.Server.VmMounts.Abstractions;
using Bazaar.Server.VmMounts.Postgres;
using Bazaar.Server.VmMounts.Providers;
using Bazaar.Server.Vms.Environments;
using Bazaar.Server.VmTransport;
using Bazaar.Server.VmTransport.HyperVSocket;
using Bazaar.Server.VmTransport.Vsock;
using Cdax.Core;
using Cdax.Core.Hosting;
using Cdax.Settings;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Host.Composition;

/// <summary>
/// The VM security modules in the host (docs/design/16-agent-vms-and-environments.md, "Host composition"): egress policy, the approval-backed
/// egress gate, scoped mounts and the guest transport. Each module is wired through its own public registration; nothing here re-implements one.
/// </summary>
/// <remarks>
/// <para>
/// Fail closed, by design. Where the repository has no real implementation yet, the module's own default stays in place and no stub is added
/// that could allow anything. Gaps left in force today:
/// </para>
/// <list type="bullet">
/// <item><description><b>Egress enforcer and start guard</b>: the Hyper-V and nftables enforcers replace the unavailable one, and the host supplies their
/// target resolver over the VM store. <c>EgressStartGuard</c> refuses to start a VM until egress is in force for it, unless the backend says its
/// VMs have no network path by construction (KVM always; Windows Sandbox when its networking is disabled). With no <c>Bazaar:VmEgress:ProxyAddress</c>
/// every other VM is refused. The nftables enforcer still refuses while the VM store records no guest interface.</description></item>
/// <item><description><b>Egress allowlist store</b>: only the in-memory store exists; allowlist growth is lost on restart. A durable store is unbuilt.</description></item>
/// <item><description><b>Egress allowlist settings</b>: <c>security.egress.default_allowlist</c> and <c>vm.egress.allowlist_change_approval</c> have no
/// setting contribution yet, so the options keep their shipped values (empty allowlist, approval tier floor).</description></item>
/// <item><description><b>Taint</b>: the egress taint reader uses Security's <c>IAgentSessionTaintReader</c>, which the agent-turns component registers; if
/// that reader is absent the gate denies growth requests.</description></item>
/// <item><description><b>Scoped mounts</b>: the three host ports now have implementations in <c>Bazaar.Server.VmMounts.Providers</c>
/// (<see cref="MountProvidersRegistration.AddBazaarVmMountProviders"/>): an SMB provider on a Windows host, a directory provider elsewhere, a
/// guest channel adapter and a canary sink that audits and contains. They are registered, and the mount module composed, only when the
/// <c>vm-mounts</c> component is not off and <c>VmMounts:AgentsRoot</c> is set; otherwise <see cref="IMountManager"/> is absent and the kill
/// switch's mount leg fails loudly. Gaps left in force (all fail closed): no <c>IVmShareIdentity</c> (per-VM share account) and no
/// <c>IVmShareEndpoint</c> (virtual switch address), so an SMB attach refuses; the guest channel provider now reads the transport's channel
/// directory (<see cref="IGuestChannelDirectory"/>), but nothing registers a channel yet (see the channel directory gap below), so every guest
/// file operation still reports no channel; the guest protocol has no recursive listing or directory delete, so a Soul
/// attach rolls back at the profile copy and only workspace mounts complete; SMB canary reads cannot be observed; the guest-side mount is unbuilt.</description></item>
/// <item><description><b>Channel directory and opener</b>: the transport module registers the registry, the directory and <c>GuestChannelRegistrar</c>; the host
/// supplies <see cref="IAgentVmLookup"/> over the environment repository. <c>GuestChannelOpener</c> (a hosted service) waits for each running VM's guest,
/// checks its Hello and registers the channel, but it is registered only when an <see cref="IGuestNonceSource"/> is registered, because the open targets
/// need a Hello nonce per VM. Remaining gaps: <b>no nonce source exists</b> (the VM store has no nonce, no backend issues one at create or delivers it to the
/// guest, except the Windows Sandbox connector, which makes its own), so the opener is off and the directory is empty; no <c>IGuestPeerIdResolver</c> maps
/// a backend ref name to the Hyper-V VM GUID or vsock CID the listener reports, so the peer id would be the backend ref and a real listener would refuse it.
/// The egress target resolver is built from the same lookup (above).</description></item>
/// <item><description><b>Guest scrubber</b>: the real <c>VmGuestScrubber</c> needs a VM lifecycle service, which exists only when a VM backend is configured
/// (<c>Bazaar:Vms:WindowsSandbox</c>). Without one the scrubber stays unavailable and refuses.</description></item>
/// <item><description><b>Approvals</b>: the egress port uses the approvals service from agent safety; the owner-approval verifier is the unbuilt
/// part.</description></item>
/// </list>
/// <para>
/// The guest transport providers are chosen here, by OS, at the composition root: the Hyper-V socket provider on Windows (its listener reads
/// <c>vm.transport.service_guid</c> from the settings store on first use) and the vsock provider on Linux. The providers themselves do not switch on OS.
/// </para>
/// </remarks>
public static class VmSecurityCompositionExtensions
{
    /// <summary>Registers the VM security modules. Call after <c>AddBazaarVms</c> and before <c>AddBazaarAgentSafetyModule</c> (which replaces containment and scrubber over these).</summary>
    public static IServiceCollection AddBazaarVmSecurity(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        // The proxy a guest reaches comes from Bazaar:VmEgress (ProxyAddress, ProxyPort). With no address the start guard refuses every VM that is
        // not isolated by construction, so an unconfigured host runs no VM with an open network (doc 16 WP9, fail closed).
        var egressSection = configuration.GetSection(VmEgressConfigurationSection);
        services.AddBazaarVmEgress(builder =>
        {
            builder.ProxyAddress = string.IsNullOrWhiteSpace(egressSection["ProxyAddress"]) ? null : egressSection["ProxyAddress"];
            builder.ProxyPort = int.TryParse(egressSection["ProxyPort"], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var port) ? port : 0;
        });
        AddVmEgressProvider(services, configuration);
        services.AddBazaarVmEgressApprovals();
        services.AddBazaarVmEgressApprovalsSecurity();

        // The enforcers act only when the host supplies the agent-to-VM port, and this is that decision: targets come from the VM store.
        services.TryAddSingleton<IEgressTargetResolver>(sp => new LookupEgressTargetResolver(sp.GetRequiredService<IAgentVmLookup>()));

        // The three ports first, so the guard below passes when the module is enabled and has a root. TryAdd: a host override registered
        // earlier wins. Without a root or with the component off, nothing is registered and the manager stays absent.
        if (MountsConfigured(configuration))
        {
            services.AddBazaarVmMountProviders();
        }

        if (MountsCanBeComposed(services, configuration))
        {
            services.AddBazaarVmMounts(configuration);
            services.AddBazaarVmMountsPostgres();
        }

        // The guest transport providers: one per OS this host runs on. Each is TryAdd, so a host override registered earlier wins.
        if (OperatingSystem.IsWindows())
        {
            services.TryAddSingleton<IHyperVServiceGuidSource>(sp => new SettingStoreServiceGuidSource(sp.GetRequiredService<ISettingStore>()));
            services.AddBazaarVmTransportHyperVSocket();
        }

        if (OperatingSystem.IsLinux())
        {
            services.AddBazaarVmTransportVsock();
        }

        // The VM store port for the channel directory and the egress resolver. TryAdd before the transport module's fail-closed default, so a
        // host override or a test registration wins. Without the Vms module's repository there are no VMs to serve.
        services.TryAddSingleton<IAgentVmLookup>(sp => sp.GetService<IAgentVmDirectory>() is { } directory
            ? new RepositoryAgentVmLookup(directory)
            : new NoAgentVmLookup());
        services.AddBazaarVmTransport();

        // The guest nonce ledger (doc 16 "Guest nonce", PROPOSED): the Postgres store first, so its Replace and the core's TryAdd default agree in
        // either order. Each backend module registers its own nonce delivery and peer id; a backend with none gets no nonce and no channel.
        services.AddBazaarVmGuestNoncePostgres();
        services.AddBazaarVmGuestNonce();

        // The channel opener (doc 16 "Channel opener") runs only when the ledger exists: the targets come from the VM store, and a VM is a target
        // only while the ledger holds a live nonce for it.
        if (services.Any(d => d.ServiceType == typeof(IGuestNonceLedger)) && services.Any(d => d.ServiceType == typeof(IEnvironmentRepository)))
        {
            services.TryAddSingleton<IGuestOpenTargets>(sp => new RunningVmGuestOpenTargets(
                new RepositoryRunningVmSource(sp.GetRequiredService<IEnvironmentRepository>()),
                sp.GetRequiredService<IGuestNonceLedger>()));
        }

        services.AddBazaarVmGuestOpener();
        return services;
    }

    /// <summary>The configuration section of the egress proxy (<c>ProxyAddress</c>, <c>ProxyPort</c>).</summary>
    public const string VmEgressConfigurationSection = "Bazaar:VmEgress";

    /// <summary>The module id of the VM egress policy, as the module list and the settings name it.</summary>
    public const string VmEgressModuleId = "vm-egress";

    /// <summary>
    /// Composes the egress enforcer provider for this host (owner rule: providers are modules, and the host composes them). Windows loads the
    /// Hyper-V provider and Linux the nftables provider. The enforcer slot is single, so one provider per host. When VM egress is enabled and the
    /// host has no provider, startup fails rather than running with no egress rules.
    /// </summary>
    private static void AddVmEgressProvider(IServiceCollection services, IConfiguration configuration)
    {
        if (OperatingSystem.IsWindows())
        {
            services.AddBazaarVmEgressHyperV();
            return;
        }

        if (OperatingSystem.IsLinux())
        {
            services.AddBazaarVmEgressNftables();
            return;
        }

        if (CdaxModuleRegistration.IsEnabled(configuration, VmEgressModuleId))
        {
            throw new InvalidOperationException(
                "VM egress is enabled, but no egress provider exists for this host OS (Windows: Hyper-V, Linux: nftables). Disable the vm-egress module or run on a supported host.");
        }
    }

    /// <summary>The mount module is wanted: its component is not off and it has a root.</summary>
    private static bool MountsConfigured(IConfiguration configuration) =>
        CdaxModuleRegistration.IsEnabled(configuration, VmMountsComponent.ManifestDefinition.Id)
        && !string.IsNullOrWhiteSpace(configuration.GetSection("VmMounts")["AgentsRoot"]);

    /// <summary>The mount module needs to be wanted and the three host-side ports to be registered (by the providers module or a host override).</summary>
    private static bool MountsCanBeComposed(IServiceCollection services, IConfiguration configuration) =>
        MountsConfigured(configuration)
        && services.Any(d => d.ServiceType == typeof(IMountProvider))
        && services.Any(d => d.ServiceType == typeof(IMountGuestChannel))
        && services.Any(d => d.ServiceType == typeof(ICanarySink));
}

/// <summary>
/// <see cref="IAgentVmLookup"/> over the Vms module's <see cref="IAgentVmDirectory"/> (the environment repository). A VM is retired when its
/// state is <see cref="VmState.Retired"/>; the VM name is the backend ref. The record carries no guest interface, so none is reported.
/// </summary>
internal sealed class RepositoryAgentVmLookup(IAgentVmDirectory directory) : IAgentVmLookup
{
    public async ValueTask<IReadOnlyList<AgentVmInfo>> ListAsync(Guid agentId, CancellationToken ct)
    {
        var records = await directory.ListAsync(agentId, ct).ConfigureAwait(false);
        return [.. records.Select(r => new AgentVmInfo(
            r.Id,
            r.Os == VmOs.Windows ? GuestOs.Windows : GuestOs.Linux,
            r.BackendRef,
            r.State == VmState.Retired))];
    }
}

/// <summary>
/// Reads the Hyper-V service GUID setting from the host's settings store for the Hyper-V socket provider. A store failure propagates to the
/// listener, which does not cache a default on it.
/// </summary>
internal sealed class SettingStoreServiceGuidSource(ISettingStore settings) : IHyperVServiceGuidSource
{
    public async ValueTask<JsonElement?> ReadAsync(CancellationToken ct)
    {
        var value = await settings.GetAsync(VmTransportSettings.ServiceGuid, cancellationToken: ct).ConfigureAwait(false);
        return JsonSerializer.SerializeToElement(value);
    }
}
