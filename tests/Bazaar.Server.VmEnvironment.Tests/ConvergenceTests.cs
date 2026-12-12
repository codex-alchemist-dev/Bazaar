using Bazaar.Server.VmEnvironment.Abstractions;
using Bazaar.Server.VmMounts.Abstractions;
using Bazaar.Server.Vms.Abstractions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using AgentVmInfo = Bazaar.Server.Vms.Abstractions.AgentVmInfo;

namespace Bazaar.Server.VmEnvironment.Tests;

public sealed class ConvergenceTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "bz-env-" + Guid.NewGuid().ToString("N"));
    private readonly Guid _agent = Guid.NewGuid();
    private readonly List<AgentVmInfo> _vms = [];
    private readonly FakeStarter _starter;
    private readonly FakeChannels _channels = new();
    private readonly FakeMountStore _store = new();
    private readonly FakeMounts _mounts;
    private readonly FakeDirectory _directory;

    public ConvergenceTests()
    {
        _starter = new FakeStarter(_vms);
        _mounts = new FakeMounts(_store);
        _directory = new FakeDirectory(_vms);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, true);
    }

    private AgentEnvironmentConverger Converger(VmEnvironmentOptions? options = null) =>
        new(_directory, _starter, _channels, _store, _mounts, new FakeShares(_root), new FakeLayouts(), options ?? new VmEnvironmentOptions());

    private Guid AddVm(VmGuestOs os, VmRunState state)
    {
        var id = Guid.NewGuid();
        _vms.Add(new AgentVmInfo(id, _agent, os, "bazaar-" + id.ToString("N"), state));
        return id;
    }

    [Fact]
    public async Task A_stopped_pair_is_started_and_the_next_pass_waits_for_the_guests()
    {
        var linux = AddVm(VmGuestOs.Linux, VmRunState.Stopped);
        var windows = AddVm(VmGuestOs.Windows, VmRunState.Stopped);
        var converger = Converger();

        var first = await converger.ConvergeAsync(_agent, EnvironmentScope.StartAndMount, TestContext.Current.CancellationToken);
        Assert.All(first.Steps, s => Assert.Equal(EnvironmentStepOutcome.Started, s.Outcome));
        Assert.Equal([linux, windows], _starter.Started);
        Assert.False(first.Settled);

        var second = await converger.ConvergeAsync(_agent, EnvironmentScope.StartAndMount, TestContext.Current.CancellationToken);
        Assert.All(second.Steps, s => Assert.Equal(EnvironmentStepOutcome.WaitingForGuest, s.Outcome));
        Assert.Empty(_mounts.Attached);
    }

    [Fact]
    public async Task Both_vms_mount_the_one_host_work_share_at_their_own_guest_path()
    {
        var linux = AddVm(VmGuestOs.Linux, VmRunState.Running);
        var windows = AddVm(VmGuestOs.Windows, VmRunState.Running);
        _channels.Connected.Add(linux);
        _channels.Connected.Add(windows);

        var result = await Converger().ConvergeAsync(_agent, EnvironmentScope.StartAndMount, TestContext.Current.CancellationToken);

        Assert.True(result.Settled);
        Assert.Equal(2, _mounts.Attached.Count);
        Assert.Single(_mounts.Attached.Select(m => m.HostPath).Distinct());
        Assert.True(Directory.Exists(_mounts.Attached[0].HostPath));
        Assert.All(_mounts.Attached, m => Assert.Equal((MountKind.Workspace, MountMode.Rw), (m.Kind, m.Mode)));
        Assert.Equal("/mnt/bazaar/workspace", _mounts.Attached.Single(m => m.VmId == linux).GuestPath);
        Assert.Equal(@"C:\Bazaar\Workspace", _mounts.Attached.Single(m => m.VmId == windows).GuestPath);
    }

    [Fact]
    public async Task A_second_pass_does_not_mount_again()
    {
        var linux = AddVm(VmGuestOs.Linux, VmRunState.Running);
        _channels.Connected.Add(linux);
        var converger = Converger();
        await converger.ConvergeAsync(_agent, EnvironmentScope.MountOnly, TestContext.Current.CancellationToken);
        var again = await converger.ConvergeAsync(_agent, EnvironmentScope.MountOnly, TestContext.Current.CancellationToken);

        Assert.Single(_mounts.Attached);
        Assert.Equal(EnvironmentStepOutcome.Unchanged, Assert.Single(again.Steps).Outcome);
    }

    [Fact]
    public async Task Mount_only_never_starts_a_saved_vm()
    {
        AddVm(VmGuestOs.Linux, VmRunState.Saved);
        var result = await Converger().ConvergeAsync(_agent, EnvironmentScope.MountOnly, TestContext.Current.CancellationToken);

        Assert.Empty(_starter.Started);
        Assert.Equal(EnvironmentStepOutcome.Unchanged, Assert.Single(result.Steps).Outcome);
    }

    [Fact]
    public async Task StartOnHire_false_leaves_vms_stopped()
    {
        AddVm(VmGuestOs.Linux, VmRunState.Stopped);
        await Converger(new VmEnvironmentOptions { StartOnHire = false }).ConvergeAsync(_agent, EnvironmentScope.StartAndMount, TestContext.Current.CancellationToken);
        Assert.Empty(_starter.Started);
    }

    [Fact]
    public async Task MountWorkspace_false_mounts_nothing()
    {
        var linux = AddVm(VmGuestOs.Linux, VmRunState.Running);
        _channels.Connected.Add(linux);
        await Converger(new VmEnvironmentOptions { MountWorkspace = false }).ConvergeAsync(_agent, EnvironmentScope.StartAndMount, TestContext.Current.CancellationToken);
        Assert.Empty(_mounts.Attached);
    }

    [Theory]
    [InlineData(VmControlOutcome.AgentContained)]
    [InlineData(VmControlOutcome.StartGuardRefused)]
    [InlineData(VmControlOutcome.NotAllowedInState)]
    public async Task A_refused_start_is_reported_and_the_other_vm_is_still_tried(VmControlOutcome outcome)
    {
        AddVm(VmGuestOs.Linux, VmRunState.Stopped);
        AddVm(VmGuestOs.Windows, VmRunState.Stopped);
        _starter.Outcome = outcome;

        var result = await Converger().ConvergeAsync(_agent, EnvironmentScope.StartAndMount, TestContext.Current.CancellationToken);

        Assert.Equal(2, result.Steps.Count);
        Assert.All(result.Steps, s => Assert.Equal(EnvironmentStepOutcome.StartRefused, s.Outcome));
        Assert.Contains(outcome.ToString(), result.Steps[0].Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_backend_failure_is_a_step_not_an_exception_and_leaks_only_the_type()
    {
        AddVm(VmGuestOs.Linux, VmRunState.Stopped);
        _starter.Throw = true;

        var result = await Converger().ConvergeAsync(_agent, EnvironmentScope.StartAndMount, TestContext.Current.CancellationToken);

        var step = Assert.Single(result.Steps);
        Assert.Equal(EnvironmentStepOutcome.Failed, step.Outcome);
        Assert.Equal("InvalidOperationException", step.Message);
    }

    [Fact]
    public async Task A_refused_mount_is_a_step()
    {
        var linux = AddVm(VmGuestOs.Linux, VmRunState.Running);
        _channels.Connected.Add(linux);
        _mounts.Refuse = MountRefusalReason.VmNotEligible;

        var result = await Converger().ConvergeAsync(_agent, EnvironmentScope.StartAndMount, TestContext.Current.CancellationToken);

        Assert.Equal(EnvironmentStepOutcome.MountRefused, Assert.Single(result.Steps).Outcome);
    }

    [Fact]
    public async Task The_worker_retries_a_waiting_agent_then_drops_it_once_settled()
    {
        var linux = AddVm(VmGuestOs.Linux, VmRunState.Stopped);
        var waitlist = new EnvironmentConvergenceWaitlist(new FakeWaitlistStore());
        var options = new VmEnvironmentOptions { MaxPasses = 10 };
        var service = new EnvironmentConvergenceService(Converger(options), _directory, waitlist, options, NullLogger<EnvironmentConvergenceService>.Instance);
        await waitlist.EnqueueAsync(_agent, TestContext.Current.CancellationToken);

        await service.RunOnceAsync(TestContext.Current.CancellationToken);
        Assert.Contains(_agent, await waitlist.PendingAsync(TestContext.Current.CancellationToken));
        await service.RunOnceAsync(TestContext.Current.CancellationToken);
        Assert.Contains(_agent, await waitlist.PendingAsync(TestContext.Current.CancellationToken));

        _channels.Connected.Add(linux);
        await service.RunOnceAsync(TestContext.Current.CancellationToken);
        Assert.Empty(await waitlist.PendingAsync(TestContext.Current.CancellationToken));
        Assert.Single(_mounts.Attached);
    }

    [Fact]
    public async Task The_worker_gives_up_after_max_passes()
    {
        AddVm(VmGuestOs.Linux, VmRunState.Stopped);
        var waitlist = new EnvironmentConvergenceWaitlist(new FakeWaitlistStore());
        var options = new VmEnvironmentOptions { MaxPasses = 3 };
        var service = new EnvironmentConvergenceService(Converger(options), _directory, waitlist, options, NullLogger<EnvironmentConvergenceService>.Instance);
        await waitlist.EnqueueAsync(_agent, TestContext.Current.CancellationToken);

        for (var i = 0; i < 3; i++)
            await service.RunOnceAsync(TestContext.Current.CancellationToken);

        Assert.Empty(await waitlist.PendingAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task A_restarted_worker_resumes_the_agents_the_store_still_holds()
    {
        var linux = AddVm(VmGuestOs.Linux, VmRunState.Stopped);
        // The store outlives the worker, as the Postgres store outlives the host.
        var store = new FakeWaitlistStore();
        var options = new VmEnvironmentOptions { MaxPasses = 10 };
        await new EnvironmentConvergenceWaitlist(store).EnqueueAsync(_agent, TestContext.Current.CancellationToken);

        var restarted = new EnvironmentConvergenceService(Converger(options), _directory, new EnvironmentConvergenceWaitlist(store), options, NullLogger<EnvironmentConvergenceService>.Instance);
        await restarted.RunOnceAsync(TestContext.Current.CancellationToken);

        Assert.Equal([linux], _starter.Started);
    }

    [Fact]
    public async Task The_sweep_remounts_the_workspace_of_a_running_vm_that_was_not_queued()
    {
        var linux = AddVm(VmGuestOs.Linux, VmRunState.Running);
        AddVm(VmGuestOs.Windows, VmRunState.Saved);
        _channels.Connected.Add(linux);
        var waitlist = new EnvironmentConvergenceWaitlist(new FakeWaitlistStore());
        var options = new VmEnvironmentOptions();
        var service = new EnvironmentConvergenceService(Converger(options), _directory, waitlist, options, NullLogger<EnvironmentConvergenceService>.Instance);

        await service.RunOnceAsync(TestContext.Current.CancellationToken);

        Assert.Single(_mounts.Attached);
        Assert.Empty(_starter.Started);
    }
}

public sealed class ProvisionerAndOptionsTests
{
    private sealed class Inner(int vms) : IAgentEnvironmentProvisioner
    {
        public Task<AgentEnvironmentProvisioningResult> ProvisionPairAsync(Guid agentId, CancellationToken ct) =>
            Task.FromResult(new AgentEnvironmentProvisioningResult(
                Enumerable.Range(0, vms).Select(_ => new AgentVmInfo(Guid.NewGuid(), agentId, VmGuestOs.Linux, "n", VmRunState.Stopped)).ToList(), []));
    }

    [Fact]
    public async Task A_hire_with_vms_queues_the_agent_and_one_with_none_does_not()
    {
        var waitlist = new EnvironmentConvergenceWaitlist(new FakeWaitlistStore());
        var agent = Guid.NewGuid();
        var none = Guid.NewGuid();
        await new ConvergingEnvironmentProvisioner(new Inner(2), waitlist).ProvisionPairAsync(agent, TestContext.Current.CancellationToken);
        await new ConvergingEnvironmentProvisioner(new Inner(0), waitlist).ProvisionPairAsync(none, TestContext.Current.CancellationToken);

        Assert.Equal([agent], await waitlist.PendingAsync(TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("SweepSeconds", "4")]
    [InlineData("SweepSeconds", "3601")]
    [InlineData("MaxPasses", "0")]
    public void A_bad_setting_stops_the_host(string key, string value)
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection([new($"Bazaar:VmEnvironment:{key}", value)]).Build();
        Assert.Throws<InvalidOperationException>(() => VmEnvironmentOptions.Bind(config));
    }

    [Fact]
    public void Defaults_are_the_documented_ones()
    {
        var o = VmEnvironmentOptions.Bind(new ConfigurationBuilder().Build());
        Assert.True(o.StartOnHire);
        Assert.True(o.MountWorkspace);
        Assert.Equal(30, o.SweepSeconds);
        Assert.Equal(40, o.MaxPasses);
    }

    [Fact]
    public void The_component_wraps_the_vm_modules_provisioner_and_idles_without_the_other_ports()
    {
        var services = new Microsoft.Extensions.DependencyInjection.ServiceCollection();
        Microsoft.Extensions.DependencyInjection.ServiceCollectionServiceExtensions.AddSingleton<IAgentEnvironmentProvisioner>(services, new Inner(1));
        Microsoft.Extensions.DependencyInjection.ServiceCollectionServiceExtensions.AddSingleton<IEnvironmentWaitlistStore>(services, new FakeWaitlistStore());
        new VmEnvironmentComponent().AddServices(services, new ConfigurationBuilder().Build());
        using var provider = Microsoft.Extensions.DependencyInjection.ServiceCollectionContainerBuilderExtensions.BuildServiceProvider(services);

        Assert.IsType<ConvergingEnvironmentProvisioner>(provider.GetService(typeof(IAgentEnvironmentProvisioner)));
        Assert.IsType<IdleEnvironmentConverger>(provider.GetService(typeof(IAgentEnvironmentConverger)));
    }

    [Fact]
    public void Without_a_wait_list_store_the_provisioner_is_left_as_the_vm_module_made_it()
    {
        var services = new Microsoft.Extensions.DependencyInjection.ServiceCollection();
        var inner = new Inner(1);
        Microsoft.Extensions.DependencyInjection.ServiceCollectionServiceExtensions.AddSingleton<IAgentEnvironmentProvisioner>(services, inner);
        new VmEnvironmentComponent().AddServices(services, new ConfigurationBuilder().Build());
        using var provider = Microsoft.Extensions.DependencyInjection.ServiceCollectionContainerBuilderExtensions.BuildServiceProvider(services);

        Assert.Same(inner, provider.GetService(typeof(IAgentEnvironmentProvisioner)));
    }
}
