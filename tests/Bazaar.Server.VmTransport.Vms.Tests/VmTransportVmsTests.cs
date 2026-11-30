using Bazaar.Server.VmGuestNonce;
using Bazaar.Server.VmMounts.Abstractions;
using Bazaar.Server.Vms.Environments;
using Bazaar.Server.VmTransport;
using Bazaar.Server.VmTransport.Vms;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.VmTransport.Vms.Tests;

public sealed class VmTransportVmsTests
{
    private sealed class FakeReader(params EnvironmentVmRecord[] records) : IEnvironmentVmReader
    {
        public Task<IReadOnlyList<EnvironmentVmRecord>> ListVmsForAgentAsync(Guid agentId, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<EnvironmentVmRecord>>(records);

        public Task<IReadOnlyList<EnvironmentVmRecord>> ListRunningVmsAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<EnvironmentVmRecord>>([.. records.Where(r => r.State == VmState.Running)]);
    }

    /// <summary>Stands in for the repository where the test only needs the registration, never a call.</summary>
    public class UnusedRepository : System.Reflection.DispatchProxy
    {
        /// <inheritdoc />
        protected override object? Invoke(System.Reflection.MethodInfo? targetMethod, object?[]? args) => throw new NotSupportedException();
    }

    [Fact]
    public async Task The_lookup_maps_environment_records_and_marks_retired_vms()
    {
        var now = DateTimeOffset.UnixEpoch;
        EnvironmentVmRecord Record(VmOs os, string? backend, VmState state) =>
            new(Guid.NewGuid(), Guid.NewGuid(), os, Guid.NewGuid(), backend, state, 2, 2048, 20, now, now);
        var lookup = new RepositoryAgentVmLookup(new FakeReader(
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
    public async Task Without_the_repository_or_the_ledger_the_component_leaves_the_transport_defaults_that_open_nothing()
    {
        var services = new ServiceCollection();
        services.AddBazaarVmTransport();
        new VmTransportVmsComponent().AddServices(services, new ConfigurationBuilder().Build());
        using var provider = services.BuildServiceProvider();

        var vms = await provider.GetRequiredService<IAgentVmLookup>().ListAsync(Guid.NewGuid(), TestContext.Current.CancellationToken);
        var targets = await provider.GetRequiredService<IGuestOpenTargets>().ListRunningAsync(TestContext.Current.CancellationToken);

        Assert.Empty(vms);
        Assert.Empty(targets);
    }

    [Fact]
    public void With_the_repository_and_the_ledger_the_component_binds_the_real_types_in_either_order()
    {
        var repository = System.Reflection.DispatchProxy.Create<IEnvironmentRepository, UnusedRepository>();
        foreach (var componentFirst in new[] { true, false })
        {
            var services = new ServiceCollection();
            services.AddSingleton<IEnvironmentRepository>(repository);
            services.AddSingleton<IGuestNonceLedger>(new FakeLedger([]));
            if (componentFirst)
            {
                new VmTransportVmsComponent().AddServices(services, new ConfigurationBuilder().Build());
                services.AddBazaarVmTransport();
            }
            else
            {
                services.AddBazaarVmTransport();
                new VmTransportVmsComponent().AddServices(services, new ConfigurationBuilder().Build());
            }

            using var provider = services.BuildServiceProvider();
            Assert.IsType<RepositoryAgentVmLookup>(provider.GetRequiredService<IAgentVmLookup>());
            Assert.IsType<RunningVmGuestOpenTargets>(provider.GetRequiredService<IGuestOpenTargets>());
        }
    }
}
