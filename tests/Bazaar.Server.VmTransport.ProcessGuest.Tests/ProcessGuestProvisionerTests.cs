using Bazaar.Server.Vms.Abstractions;

namespace Bazaar.Server.VmTransport.ProcessGuest.Tests;

public sealed class ProcessGuestProvisionerTests
{
    private static readonly Guid _agent = new("11111111-1111-4111-8111-111111111111");

    private sealed class Inner(AgentEnvironmentProvisioningResult result) : IAgentEnvironmentProvisioner
    {
        public Task<AgentEnvironmentProvisioningResult> ProvisionPairAsync(Guid agentId, CancellationToken ct) => Task.FromResult(result);
    }

    private sealed class Registrar : IGuestVmRegistrar
    {
        public List<(Guid Agent, string Name)> Calls { get; } = [];

        public Task<Bazaar.Server.Vms.Abstractions.AgentVmInfo> EnsureRunningLinuxVmAsync(Guid agentId, string backendRef, CancellationToken ct)
        {
            Calls.Add((agentId, backendRef));
            return Task.FromResult(new Bazaar.Server.Vms.Abstractions.AgentVmInfo(Guid.NewGuid(), agentId, VmGuestOs.Linux, backendRef, VmRunState.Running));
        }

        public List<Guid> Retired { get; } = [];

        public Task RetireAsync(Guid vmId, CancellationToken ct)
        {
            Retired.Add(vmId);
            return Task.CompletedTask;
        }
    }

    private static AgentEnvironmentProvisioningResult NoBackend() =>
        new([], [new VmProvisionFailure(VmGuestOs.Windows, VmProvisionFailureReason.NoBackend, "x"), new VmProvisionFailure(VmGuestOs.Linux, VmProvisionFailureReason.NoBackend, "x")]);

    [Fact]
    public async Task With_no_backend_the_linux_row_is_recorded_and_windows_still_fails()
    {
        var registrar = new Registrar();

        var result = await new ProcessGuestProvisioner(new Inner(NoBackend()), registrar).ProvisionPairAsync(_agent, TestContext.Current.CancellationToken);

        var vm = Assert.Single(result.Vms);
        Assert.Equal(VmGuestOs.Linux, vm.Os);
        Assert.Equal(ProcessGuestProvisioner.GuestName(_agent), vm.BackendRef);
        var failure = Assert.Single(result.Failures);
        Assert.Equal(VmGuestOs.Windows, failure.Os);
        Assert.Equal([(_agent, ProcessGuestProvisioner.GuestName(_agent))], registrar.Calls);
    }

    [Fact]
    public async Task With_a_backend_nothing_is_recorded()
    {
        var registrar = new Registrar();
        var backed = new AgentEnvironmentProvisioningResult(
            [new Bazaar.Server.Vms.Abstractions.AgentVmInfo(Guid.NewGuid(), _agent, VmGuestOs.Linux, "n", VmRunState.Stopped)], []);

        var result = await new ProcessGuestProvisioner(new Inner(backed), registrar).ProvisionPairAsync(_agent, TestContext.Current.CancellationToken);

        Assert.Same(backed, result);
        Assert.Empty(registrar.Calls);
    }

    [Fact]
    public async Task A_missing_golden_image_is_not_mistaken_for_no_backend()
    {
        var registrar = new Registrar();
        var noImage = new AgentEnvironmentProvisioningResult([], [new VmProvisionFailure(VmGuestOs.Linux, VmProvisionFailureReason.NoGoldenImage, "x")]);

        var result = await new ProcessGuestProvisioner(new Inner(noImage), registrar).ProvisionPairAsync(_agent, TestContext.Current.CancellationToken);

        Assert.Empty(result.Vms);
        Assert.Empty(registrar.Calls);
    }
}
