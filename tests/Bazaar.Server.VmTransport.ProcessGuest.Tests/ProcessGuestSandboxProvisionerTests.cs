using Bazaar.Server.Vms.Abstractions;
using Microsoft.Extensions.Configuration;
using HostWorkShareLayout = Bazaar.Server.CodingGit.IWorkShareLayout;

namespace Bazaar.Server.VmTransport.ProcessGuest.Tests;

public sealed class ProcessGuestSandboxProvisionerTests : IDisposable
{
    private static readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private static readonly Guid _sandbox = new("22222222-2222-7222-8222-222222222222");
    private readonly string _root = Path.Combine(Path.GetTempPath(), "bazaar-pgsb-" + Guid.NewGuid().ToString("N"));

    public ProcessGuestSandboxProvisionerTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }

    private sealed class Inner(SandboxVmResult result) : ISandboxVmProvisioner
    {
        public List<Guid> Retired { get; } = [];

        public Task<SandboxVmResult> ProvisionAsync(SandboxVmRequest request, CancellationToken ct) => Task.FromResult(result);

        public Task RetireAsync(Guid vmId, CancellationToken ct)
        {
            Retired.Add(vmId);
            return Task.CompletedTask;
        }
    }

    private sealed class Registrar : IGuestVmRegistrar
    {
        public Guid VmId { get; } = Guid.NewGuid();

        public List<(Guid Agent, string Name)> Calls { get; } = [];

        public List<Guid> Retired { get; } = [];

        public Task<Bazaar.Server.Vms.Abstractions.AgentVmInfo> EnsureRunningLinuxVmAsync(Guid agentId, string backendRef, CancellationToken ct)
        {
            Calls.Add((agentId, backendRef));
            return Task.FromResult(new Bazaar.Server.Vms.Abstractions.AgentVmInfo(VmId, agentId, VmGuestOs.Linux, backendRef, VmRunState.Running));
        }

        public Task RetireAsync(Guid vmId, CancellationToken ct)
        {
            Retired.Add(vmId);
            return Task.CompletedTask;
        }
    }

    private sealed class RunningDirectory(params Bazaar.Server.Vms.Abstractions.AgentVmInfo[] running) : IAgentVmDirectory
    {
        public Task<IReadOnlyList<Bazaar.Server.Vms.Abstractions.AgentVmInfo>> ListForAgentAsync(Guid agentId, CancellationToken ct) => throw new NotSupportedException();

        public Task<IReadOnlyList<Bazaar.Server.Vms.Abstractions.AgentVmInfo>> ListRunningAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<Bazaar.Server.Vms.Abstractions.AgentVmInfo>>(running);
    }

    private sealed class Shares(string root) : HostWorkShareLayout
    {
        public string GetWorktreeRoot(string agentId) => Path.Combine(root, agentId, "work");

        public string GetPassportFolder(string agentId) => Path.Combine(root, agentId, "passport");
    }

    private static SandboxVmResult NoBackend(VmGuestOs os) =>
        SandboxVmResult.Fail(new VmProvisionFailure(os, VmProvisionFailureReason.NoBackend, "none"));

    [Fact]
    public async Task With_no_backend_the_sandbox_id_gets_a_linux_row_named_for_it()
    {
        var registrar = new Registrar();
        var provisioner = new ProcessGuestSandboxProvisioner(new Inner(NoBackend(VmGuestOs.Linux)), registrar, null, new Shares(_root));

        var result = await provisioner.ProvisionAsync(new SandboxVmRequest(_sandbox, VmGuestOs.Linux), _ct);

        Assert.True(result.Succeeded);
        Assert.Equal(new SandboxVmInfo(registrar.VmId, _sandbox, VmGuestOs.Linux), result.Vm);
        Assert.Equal([(_sandbox, ProcessGuestProvisioner.GuestName(_sandbox))], registrar.Calls);
    }

    [Fact]
    public async Task Windows_and_other_failures_pass_through_and_a_success_is_not_recorded_again()
    {
        var registrar = new Registrar();
        var windows = await new ProcessGuestSandboxProvisioner(new Inner(NoBackend(VmGuestOs.Windows)), registrar, null, new Shares(_root))
            .ProvisionAsync(new SandboxVmRequest(_sandbox, VmGuestOs.Windows), _ct);
        var noImage = await new ProcessGuestSandboxProvisioner(
                new Inner(SandboxVmResult.Fail(new VmProvisionFailure(VmGuestOs.Linux, VmProvisionFailureReason.NoGoldenImage, "x"))), registrar, null, new Shares(_root))
            .ProvisionAsync(new SandboxVmRequest(_sandbox, VmGuestOs.Linux), _ct);
        var backed = await new ProcessGuestSandboxProvisioner(
                new Inner(SandboxVmResult.Success(new SandboxVmInfo(Guid.NewGuid(), _sandbox, VmGuestOs.Linux))), registrar, null, new Shares(_root))
            .ProvisionAsync(new SandboxVmRequest(_sandbox, VmGuestOs.Linux), _ct);

        Assert.False(windows.Succeeded);
        Assert.Equal(VmProvisionFailureReason.NoBackend, windows.Failure!.Reason);
        Assert.Equal(VmProvisionFailureReason.NoGoldenImage, noImage.Failure!.Reason);
        Assert.True(backed.Succeeded);
        Assert.Empty(registrar.Calls);
    }

    [Fact]
    public async Task Retiring_a_process_guest_row_retires_it_and_deletes_only_that_sandboxs_share()
    {
        var registrar = new Registrar();
        var shares = new Shares(_root);
        var mine = shares.GetWorktreeRoot(_sandbox.ToString("D"));
        var other = shares.GetWorktreeRoot("11111111-1111-7111-8111-111111111111");
        Directory.CreateDirectory(Path.Combine(mine, "repo"));
        Directory.CreateDirectory(other);
        File.WriteAllText(Path.Combine(mine, "repo", "f"), "x");
        var inner = new Inner(NoBackend(VmGuestOs.Linux));
        var row = new Bazaar.Server.Vms.Abstractions.AgentVmInfo(registrar.VmId, _sandbox, VmGuestOs.Linux, ProcessGuestProvisioner.GuestName(_sandbox), VmRunState.Running);

        await new ProcessGuestSandboxProvisioner(inner, registrar, new RunningDirectory(row), shares).RetireAsync(registrar.VmId, _ct);

        Assert.Equal([registrar.VmId], registrar.Retired);
        Assert.Empty(inner.Retired);
        Assert.False(Directory.Exists(mine));
        Assert.True(Directory.Exists(other));
    }

    [Fact]
    public async Task Retiring_a_vm_this_provider_did_not_record_goes_to_the_real_backend()
    {
        var registrar = new Registrar();
        var inner = new Inner(NoBackend(VmGuestOs.Linux));
        var real = new Bazaar.Server.Vms.Abstractions.AgentVmInfo(Guid.NewGuid(), _sandbox, VmGuestOs.Linux, "kvm-domain-1", VmRunState.Running);

        await new ProcessGuestSandboxProvisioner(inner, registrar, new RunningDirectory(real), new Shares(_root)).RetireAsync(real.VmId, _ct);

        Assert.Equal([real.VmId], inner.Retired);
        Assert.Empty(registrar.Retired);
    }

    [Fact]
    public void The_sandbox_key_is_read_and_alone_it_activates_the_provider()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Vms:ProcessGuest:Enabled"] = "true",
            ["Vms:ProcessGuest:AcknowledgeNoIsolation"] = "true",
            ["Vms:ProcessGuest:AgentCommand"] = "/opt/agent.dll",
            ["Vms:ProcessGuest:ProvisionSandboxes"] = "true",
        }).Build();

        var options = ProcessGuestOptions.From(configuration);

        Assert.True(options.ProvisionSandboxes);
        Assert.False(options.ProvisionOnHire);
        Assert.True(options.IsActive);
    }
}
