using Bazaar.Server.AgentSafety.Containment;
using Bazaar.Server.Host.Composition;
using Bazaar.Server.Security.KillSwitch;
using Bazaar.Server.Security.Quarantine;
using Bazaar.Server.Settings;
using Bazaar.Server.VmEgress;
using Bazaar.Server.VmEgress.Approvals;
using Bazaar.Server.VmGuestNonce;
using Bazaar.Server.VmMounts.Abstractions;
using Bazaar.Server.VmMounts.Providers.Canaries;
using Bazaar.Server.VmMounts.Providers.Guest;
using Bazaar.Server.VmMounts.Providers.Local;
using Bazaar.Server.VmMounts.Providers.Smb;
using Bazaar.Server.Vms.Environments;
using Bazaar.Server.Vms.Lifecycle;
using Bazaar.Server.VmTransport;
using Bazaar.Server.VmTransport.HyperVSocket;
using Bazaar.Server.VmTransport.Vms;
using Cdax.Settings;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using IVmStartGuard = Bazaar.Server.Vms.Abstractions.IVmStartGuard;
using VmGuestOs = Bazaar.Server.Vms.Abstractions.VmGuestOs;
using VmStartContext = Bazaar.Server.Vms.Abstractions.VmStartContext;

namespace Bazaar.Server.Host.Tests;

public sealed class VmSecurityCompositionTests : IDisposable
{
    private const string _dbEnv = "BAZAAR_HOST_VMSEC_TEST_DB";
    private const string _tokenEnv = "BAZAAR_HOST_VMSEC_TEST_TOKEN";

    public VmSecurityCompositionTests()
    {
        Environment.SetEnvironmentVariable(_dbEnv, "Host=localhost;Database=unused");
        Environment.SetEnvironmentVariable(_tokenEnv, "dev-secret-for-graph-test");
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable(_dbEnv, null);
        Environment.SetEnvironmentVariable(_tokenEnv, null);
    }

    private static ServiceProvider Build(Dictionary<string, string?>? extra = null) => Build(extra, out _);

    // The whole host graph is not ValidateOnBuild-clean for reasons outside the VM modules (for example the Council hire gate needs
    // ICouncilService, which no host registration provides), so ValidateOnBuild stays off and the VM and agent-safety descriptors
    // are validated one by one in The_vm_and_agent_safety_descriptors_all_resolve.
    private static ServiceProvider Build(Dictionary<string, string?>? extra, out IServiceCollection services, Action<IServiceCollection>? before = null)
    {
        var builder = Microsoft.Extensions.Hosting.Host.CreateApplicationBuilder();
        var values = new Dictionary<string, string?>
        {
            ["Bazaar:Host:DataVolume:DevOptOut"] = "true",
            ["Bazaar:Host:DataRoot"] = Path.Combine(Path.GetTempPath(), "bazaar-host-vmsec-" + Guid.NewGuid().ToString("N")),
            ["Bazaar:Host:DatabaseConnectionReference"] = "env:" + _dbEnv,
            ["Bazaar:DevAuth:Enabled"] = "true",
            ["Bazaar:DevAuth:TokenSecret"] = "env:" + _tokenEnv,
        };
        foreach (var (k, v) in extra ?? [])
        {
            values[k] = v;
        }

        builder.Configuration.AddInMemoryCollection(values);
        before?.Invoke(builder.Services);
        builder.Services.AddBazaarHostApplication(builder.Configuration);
        services = builder.Services;
        return builder.Services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
    }

    [Fact]
    public void The_vm_and_agent_safety_descriptors_all_resolve()
    {
        var sp = Build(null, out var services);
        string[] prefixes = ["Bazaar.Server.VmEgress", "Bazaar.Server.VmTransport", "Bazaar.Server.VmMounts", "Bazaar.Server.AgentSafety", "Bazaar.Server.Security.KillSwitch"];

        var checkedCount = 0;
        var degraded = new List<Type>();
        foreach (var d in services.Where(d =>
            !d.ServiceType.ContainsGenericParameters && prefixes.Any(p => (d.ServiceType.Namespace ?? "").StartsWith(p, StringComparison.Ordinal))))
        {
            // A part built with TryAddSingletonOrNull is null by design when a module it needs is absent (module degradation); anything
            // else must construct, so a broken registration still fails here.
            if (sp.GetService(d.ServiceType) is null)
            {
                degraded.Add(d.ServiceType);
                continue;
            }

            checkedCount++;
        }

        Assert.All(degraded, t => Assert.Equal(typeof(Bazaar.Server.VmMounts.Recovery.MountRecoveryPass), t));
        Assert.True(checkedCount > 10, $"Only {checkedCount} descriptors matched; the prefixes no longer cover the VM modules.");
    }

    [Fact]
    public void The_vm_ports_are_the_real_types()
    {
        var sp = Build();

        Assert.IsType<EgressPolicyService>(sp.GetRequiredService<IEgressPolicy>());
        Assert.IsType<EgressApprovalGate>(sp.GetRequiredService<IEgressApprovalGate>());
        // With a database configured the default-on VmEgress Postgres provider supplies the store.
        Assert.IsType<Bazaar.Server.VmEgress.Postgres.PostgresEgressAllowlistStore>(sp.GetRequiredService<IEgressAllowlistStore>());
        Assert.IsType<NetworkAndMountContainment>(sp.GetRequiredService<IAgentContainment>());
        Assert.NotNull(sp.GetRequiredService<GuestChannelFactory>());
        Assert.NotNull(sp.GetRequiredService<IGuestConnectionListener>());
        // The Hyper-V setting is contributed by the Hyper-V socket provider, which the host registers on Windows only.
        var contributions = sp.GetServices<ISettingContribution>().ToList();
        if (OperatingSystem.IsWindows())
        {
            Assert.Contains(contributions, c => c is VmTransportSettingContribution);
        }
        else
        {
            Assert.DoesNotContain(contributions, c => c is VmTransportSettingContribution);
        }
    }

    [Fact]
    public void The_default_install_composes_this_OS_hard_link_probe_so_mounts_keep_working()
    {
        var sp = Build(new() { ["VmMounts:AgentsRoot"] = Path.GetTempPath() });

        var probe = sp.GetRequiredService<IHardLinkProbe>();

        Assert.Equal(OperatingSystem.IsLinux() ? "LinuxHardLinkProbe" : OperatingSystem.IsWindows() ? "WindowsHardLinkProbe" : "UnavailableHardLinkProbe", probe.GetType().Name);
    }

    [Fact]
    public void The_channel_directory_is_composed_and_the_mount_provider_reads_it()
    {
        var sp = Build(new() { ["VmMounts:AgentsRoot"] = Path.GetTempPath() });

        Assert.NotNull(sp.GetRequiredService<IGuestChannelDirectory>());
        Assert.NotNull(sp.GetRequiredService<GuestChannelRegistrar>());
        Assert.IsType<RepositoryAgentVmLookup>(sp.GetRequiredService<IAgentVmLookup>());
        Assert.IsType<DirectoryGuestChannelProvider>(sp.GetRequiredService<IGuestChannelProvider>());
    }

    [Fact]
    public void The_host_registers_the_guest_nonce_ledger_and_the_channel_opener()
    {
        var sp = Build(null, out var services);

        Assert.Contains(services, d => d.ServiceType == typeof(IGuestNonceLedger));
        Assert.Contains(services, d => d.ServiceType == typeof(IGuestNonceStore));
        Assert.Contains(services, d => d.ServiceType == typeof(IGuestOpenTargets));
        // The opener is built when the host starts, and only when every part it needs resolves (otherwise it idles). Resolving the hosted services
        // would build every one in the host graph, so check the opener's own parts: the real open targets, a listener and the channel parts.
        Assert.IsType<RunningVmGuestOpenTargets>(sp.GetRequiredService<IGuestOpenTargets>());
        Assert.NotNull(sp.GetRequiredService<IGuestConnectionListener>());
        Assert.NotNull(sp.GetRequiredService<GuestChannelRegistrar>());
        Assert.NotNull(sp.GetRequiredService<GuestChannelRegistry>());
    }

    [Fact]
    public async Task With_no_proxy_address_a_vm_that_is_not_isolated_by_construction_does_not_start()
    {
        var guard = Build().GetServices<IVmStartGuard>().OfType<EgressStartGuard>().Single();
        var open = new VmStartContext(Guid.NewGuid(), Guid.NewGuid(), "ref", "hyper-v", VmGuestOs.Linux);

        var refusal = await guard.CheckAsync(open, TestContext.Current.CancellationToken);

        Assert.NotNull(refusal);
    }

    [Fact]
    public void Gaps_resolve_to_their_fail_closed_defaults()
    {
        var sp = Build();

        // The host supplies the agent-to-VM port, so the OS's egress provider is the enforcer, and the start guard stands in front of every VM start.
        Assert.IsNotType<UnavailableEgressEnforcer>(sp.GetRequiredService<IEgressEnforcer>());
        Assert.IsType<EgressStartGuard>(Assert.Single(sp.GetServices<IVmStartGuard>()));
        Assert.IsType<UnavailableVmPauser>(sp.GetRequiredService<IVmPauser>());
        Assert.IsType<UnavailableGuestScrubber>(sp.GetRequiredService<IGuestScrubber>());
        Assert.Null(sp.GetService<IMountManager>());
        Assert.Null(sp.GetService<VmLifecycleService>());
    }

    [Fact]
    public async Task The_egress_gate_denies_growth_with_the_fail_closed_gaps()
    {
        var sp = Build();
        var gate = sp.GetRequiredService<IEgressApprovalGate>();

        var state = await gate.RequestGrowthAsync("agent-1", ["example.test"], 2, TestContext.Current.CancellationToken);

        Assert.Equal(EgressApprovalState.Denied, state);
    }

    [Fact]
    public async Task Containment_reports_the_missing_legs_loudly_instead_of_passing()
    {
        var sp = Build();
        var containment = sp.GetRequiredService<IAgentContainment>();

        await Assert.ThrowsAnyAsync<Exception>(() =>
            containment.ContainAsync(Guid.NewGuid().ToString(), "owner", TestContext.Current.CancellationToken));
    }

    [Fact]
    public void Disabling_the_mounts_component_keeps_mounts_out_even_when_configured()
    {
        var sp = Build(new()
        {
            ["Cdax:Modules:vm-mounts:Enabled"] = "false",
            ["VmMounts:AgentsRoot"] = Path.GetTempPath(),
        });

        Assert.Null(sp.GetService<IMountManager>());
    }

    [Fact]
    public void Configuring_a_mounts_root_registers_the_provider_ports_and_composes_the_mount_manager()
    {
        var root = Path.Combine(Path.GetTempPath(), "bazaar-host-mounts-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var sp = Build(new() { ["VmMounts:AgentsRoot"] = root });

            Assert.IsType(
                OperatingSystem.IsWindows() ? typeof(SmbMountProvider) : typeof(DirectoryMountProvider), sp.GetRequiredService<IMountProvider>());
            Assert.IsType<GuestChannelMountAdapter>(sp.GetRequiredService<IMountGuestChannel>());
            Assert.IsType<ContainingCanarySink>(sp.GetRequiredService<ICanarySink>());
            Assert.NotNull(sp.GetRequiredService<IMountManager>());
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Without_a_mounts_root_no_provider_port_is_registered()
    {
        var sp = Build();

        Assert.Null(sp.GetService<IMountProvider>());
        Assert.Null(sp.GetService<IMountGuestChannel>());
        // The canary sink is agent safety's, registered whether or not mounts are configured; the mounts' own sink needs a root.
        Assert.IsType<Bazaar.Server.AgentSafety.Containment.CanaryContainmentSink>(sp.GetService<ICanarySink>());
    }

    [Fact]
    public void Every_vm_mount_descriptor_resolves_once_a_mounts_root_is_configured()
    {
        var root = Path.Combine(Path.GetTempPath(), "bazaar-host-mounts-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var sp = Build(new() { ["VmMounts:AgentsRoot"] = root }, out var services);

            var checkedCount = 0;
            foreach (var d in services.Where(d =>
                !d.ServiceType.ContainsGenericParameters && (d.ServiceType.Namespace ?? "").StartsWith("Bazaar.Server.VmMounts", StringComparison.Ordinal)))
            {
                Assert.NotNull(sp.GetRequiredService(d.ServiceType));
                checkedCount++;
            }

            Assert.True(checkedCount > 15, $"Only {checkedCount} mount descriptors matched.");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
