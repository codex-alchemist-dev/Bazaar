using Bazaar.Server.AgentSafety.Containment;
using Bazaar.Server.Host.Composition;
using Bazaar.Server.Security.KillSwitch;
using Bazaar.Server.Security.Quarantine;
using Bazaar.Server.Settings;
using Bazaar.Server.VmEgress;
using Bazaar.Server.VmGuestNonce;
using Bazaar.Server.VmEgress.Approvals;
using Bazaar.Server.VmMounts.Abstractions;
using IVmStartGuard = Bazaar.Server.Vms.Abstractions.IVmStartGuard;
using VmStartContext = Bazaar.Server.Vms.Abstractions.VmStartContext;
using VmGuestOs = Bazaar.Server.Vms.Abstractions.VmGuestOs;
using Bazaar.Server.VmMounts.Providers.Canaries;
using Bazaar.Server.VmMounts.Providers.Guest;
using Bazaar.Server.VmMounts.Providers.Local;
using Bazaar.Server.VmMounts.Providers.Smb;
using Bazaar.Server.Vms.Environments;
using Bazaar.Server.Vms.Lifecycle;
using Bazaar.Server.VmTransport;
using Bazaar.Server.VmTransport.HyperVSocket;
using Cdax.Settings;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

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
        foreach (var d in services.Where(d =>
            !d.ServiceType.ContainsGenericParameters && prefixes.Any(p => (d.ServiceType.Namespace ?? "").StartsWith(p, StringComparison.Ordinal))))
        {
            Assert.NotNull(sp.GetRequiredService(d.ServiceType));
            checkedCount++;
        }

        Assert.True(checkedCount > 10, $"Only {checkedCount} descriptors matched; the prefixes no longer cover the VM modules.");
    }

    [Fact]
    public void The_vm_ports_are_the_real_types()
    {
        var sp = Build();

        Assert.IsType<EgressPolicyService>(sp.GetRequiredService<IEgressPolicy>());
        Assert.IsType<EgressApprovalGate>(sp.GetRequiredService<IEgressApprovalGate>());
        Assert.IsType<InMemoryEgressAllowlistStore>(sp.GetRequiredService<IEgressAllowlistStore>());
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

    private sealed class FakeVmDirectory(params EnvironmentVmRecord[] records) : Bazaar.Server.AgentSafety.Containment.IAgentVmDirectory
    {
        public Task<IReadOnlyList<EnvironmentVmRecord>> ListAsync(Guid agentId, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<EnvironmentVmRecord>>(records);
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
    public async Task The_host_lookup_maps_environment_records_and_marks_retired_vms()
    {
        var now = DateTimeOffset.UnixEpoch;
        EnvironmentVmRecord Record(VmOs os, string? backend, VmState state) =>
            new(Guid.NewGuid(), Guid.NewGuid(), os, Guid.NewGuid(), backend, state, 2, 2048, 20, now, now);
        var lookup = new RepositoryAgentVmLookup(new FakeVmDirectory(
            Record(VmOs.Linux, "bazaar-a", VmState.Running),
            Record(VmOs.Windows, "bazaar-b", VmState.Retired),
            Record(VmOs.Windows, null, VmState.Provisioning)));

        var vms = await lookup.ListAsync(Guid.NewGuid(), TestContext.Current.CancellationToken);

        Assert.Equal([GuestOs.Linux, GuestOs.Windows, GuestOs.Windows], vms.Select(v => v.Os));
        Assert.Equal([false, true, false], vms.Select(v => v.Retired));
        Assert.Equal(["bazaar-a", "bazaar-b", null], vms.Select(v => v.VmName));
        Assert.All(vms, v => Assert.Null(v.GuestInterface));
    }

    private sealed class FakeRunningVms(params EnvironmentVmRecord[] records) : IRunningVmSource
    {
        public Task<IReadOnlyList<EnvironmentVmRecord>> ListNonRetiredAsync(CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<EnvironmentVmRecord>>([.. records.Where(r => r.State != VmState.Retired)]);

        public Task<EnvironmentVmRecord?> GetAsync(Guid vmId, CancellationToken ct) =>
            Task.FromResult(records.FirstOrDefault(r => r.Id == vmId));
    }

    private sealed class FakeLedger(HashSet<Guid> pending, Guid? failFor = null) : IGuestNonceLedger
    {
        public ValueTask<bool> HasPendingAsync(Guid vmId, CancellationToken ct) =>
            vmId == failFor ? throw new InvalidOperationException("ledger down") : ValueTask.FromResult(pending.Contains(vmId));

        public ValueTask<IssuedGuestNonce> IssueAsync(Guid vmId, CancellationToken ct) => throw new NotSupportedException();

        public ValueTask RevokeAsync(Guid vmId, CancellationToken ct) => ValueTask.CompletedTask;

        public ValueTask<bool> VerifyAndConsumeAsync(Guid vmId, string presented, CancellationToken ct) => ValueTask.FromResult(false);
    }

    [Fact]
    public async Task The_open_targets_list_running_named_vms_and_open_only_those_with_a_live_nonce()
    {
        var now = DateTimeOffset.UnixEpoch;
        var agent = Guid.NewGuid();
        EnvironmentVmRecord Record(Guid id, VmOs os, string? backend, VmState state) =>
            new(id, agent, os, Guid.NewGuid(), backend, state, 2, 2048, 20, now, now, "hyperv");
        var linux = Guid.NewGuid();
        var windows = Guid.NewGuid();
        var stopped = Guid.NewGuid();
        var unnamed = Guid.NewGuid();
        var badName = Guid.NewGuid();
        var used = Guid.NewGuid();
        var broken = Guid.NewGuid();
        var ledger = new FakeLedger([linux, windows, stopped, unnamed, badName], failFor: broken);
        var targets = new RunningVmGuestOpenTargets(
            new FakeRunningVms(
                Record(linux, VmOs.Linux, "bazaar-a", VmState.Running),
                Record(windows, VmOs.Windows, "bazaar-b", VmState.Running),
                Record(stopped, VmOs.Linux, "bazaar-c", VmState.Stopped),
                Record(unnamed, VmOs.Linux, null, VmState.Running),
                Record(badName, VmOs.Linux, "../x", VmState.Running),
                Record(used, VmOs.Linux, "bazaar-d", VmState.Running),
                Record(broken, VmOs.Linux, "bazaar-e", VmState.Running)),
            ledger);
        var ct = TestContext.Current.CancellationToken;

        var listed = await targets.ListRunningAsync(ct);

        // A running VM stays listed after its nonce is used (or the ledger fails), so the opener keeps its open channel; it is only not openable.
        Assert.Equal([linux, windows, used, broken], listed.Select(t => t.VmId));
        Assert.Equal([true, true, false, false], listed.Select(t => t.Openable));
        Assert.Equal(["bazaar-a", "bazaar-b", "bazaar-d", "bazaar-e"], listed.Select(t => t.BackendRef));
        Assert.All(listed, t => Assert.Equal(agent.ToString("D"), t.AgentId));
        Assert.All(listed, t => Assert.Same(ledger, t.Verifier));
        Assert.All(listed, t => Assert.Equal("hyperv", t.Backend));
        Assert.All(listed, t => Assert.Equal(string.Empty, t.Nonce));

        Assert.True((await targets.GetAsync(linux, ct))!.Openable);
        Assert.Null(await targets.GetAsync(stopped, ct));
        Assert.Null(await targets.GetAsync(Guid.NewGuid(), ct));
    }

    [Fact]
    public void The_host_registers_the_guest_nonce_ledger_and_the_channel_opener()
    {
        Build(null, out var services);

        Assert.Contains(services, d => d.ServiceType == typeof(IGuestNonceLedger));
        Assert.Contains(services, d => d.ServiceType == typeof(IGuestNonceStore));
        Assert.Contains(services, d => d.ServiceType == typeof(IGuestOpenTargets));
        Assert.Contains(services, d => d.ServiceType == typeof(IHostedService) && d.ImplementationType == typeof(GuestChannelOpener));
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
