using System.Diagnostics;
using Bazaar.Server.CodingGit;
using Bazaar.Server.VmMounts.Abstractions;
using Bazaar.Server.Vms.Abstractions;
using Microsoft.Extensions.Logging.Abstractions;
using HostWorkShareLayout = Bazaar.Server.CodingGit.IWorkShareLayout;

namespace Bazaar.Server.VmTransport.ProcessGuest.Tests;

/// <summary>
/// The host service against the real guest agent. Only the launcher is replaced (no mount namespace, so it runs unprivileged everywhere): the agent
/// is the real program, the channel is the real <see cref="GuestChannel"/>, and registration goes through the real registrar and directory.
/// </summary>
public sealed class ProcessGuestHostTests : IDisposable
{
    private static readonly Guid _agent = new("11111111-1111-4111-8111-111111111111");
    private static readonly Guid _vm = new("22222222-2222-4222-8222-222222222222");
    private readonly string _share = Directory.CreateTempSubdirectory("process-guest-share-").FullName;

    public void Dispose() => Directory.Delete(_share, recursive: true);

    [Fact]
    public async Task A_started_agent_is_registered_with_a_workspace_mount_and_runs_an_exec()
    {
        var ct = TestContext.Current.CancellationToken;
        var vms = new Vms { [_agent] = [new AgentVmInfo(_vm, GuestOs.Linux, "process-guest-1", false)] };
        var mounts = new Mounts();
        var registry = new GuestChannelRegistry();
        var directory = new GuestChannelDirectory(registry, vms);
        var host = new ProcessGuestHost(
            new ProcessGuestOptions { Enabled = true, AcknowledgeNoIsolation = true, AgentCommand = AgentDll(), Guests = [new ProcessGuestEntry(_agent, _vm)] },
            vms, null, mounts, new Layout(), new Shares(_share), new PlainLauncher(), new GuestChannelOptions(), new GuestChannelRegistrar(registry, vms),
            TimeProvider.System, NullLogger<ProcessGuestHost>.Instance);

        await host.StartAsync(ct);
        try
        {
            AgentGuest? guest = null;
            for (var i = 0; i < 100 && guest is null; i++)
            {
                guest = await directory.TryGetAsync(_agent.ToString("D"), GuestOs.Linux, ct);
                if (guest is null)
                {
                    await Task.Delay(100, ct);
                }
            }

            Assert.NotNull(guest);
            var row = Assert.Single(mounts.Rows);
            Assert.Equal(MountKind.Workspace, row.Kind);
            Assert.Equal(MountMode.Rw, row.Mode);
            Assert.Equal(Path.GetFullPath(_share), row.HostPath);
            Assert.Equal("/mnt/bazaar/workspace", row.GuestPath);

            var text = new System.Text.StringBuilder();
            var result = await guest!.Channel.ExecAsync(new ExecRequest(OperatingSystem.IsWindows() ? ["cmd.exe", "/c", "echo from-the-guest"] : ["/bin/echo", "from-the-guest"], _share, [], TimeSpan.FromSeconds(30)), chunk =>
            {
                text.Append(chunk.Text);
                return Task.CompletedTask;
            }, ct);
            Assert.Equal(0, result.ExitCode);
            Assert.Equal("from-the-guest", text.ToString().TrimEnd('\r', '\n'));
        }
        finally
        {
            await host.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task A_vm_the_store_does_not_hold_starts_no_process()
    {
        var launcher = new CountingLauncher();
        var vms = new Vms();
        var registry = new GuestChannelRegistry();
        var host = new ProcessGuestHost(
            new ProcessGuestOptions { Enabled = true, AcknowledgeNoIsolation = true, AgentCommand = "/x/agent.dll", Guests = [new ProcessGuestEntry(_agent, _vm)] },
            vms, null, new Mounts(), new Layout(), new Shares(_share), launcher, new GuestChannelOptions(), new GuestChannelRegistrar(registry, vms),
            TimeProvider.System, NullLogger<ProcessGuestHost>.Instance);

        await host.StartAsync(TestContext.Current.CancellationToken);
        await Task.Delay(300, TestContext.Current.CancellationToken);
        await host.StopAsync(CancellationToken.None);

        Assert.Equal(0, launcher.Starts);
        Assert.Null(await new GuestChannelDirectory(registry, vms).TryGetAsync(_agent.ToString("D"), GuestOs.Linux, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task With_provision_on_hire_a_guest_is_found_in_the_vm_directory_without_a_configured_list()
    {
        var launcher = new CountingLauncher();
        var vms = new Vms { [_agent] = [new AgentVmInfo(_vm, GuestOs.Linux, "process-guest-1", false)] };
        var directory = new Directory_([
            new Bazaar.Server.Vms.Abstractions.AgentVmInfo(_vm, _agent, VmGuestOs.Linux, ProcessGuestProvisioner.GuestName(_agent), VmRunState.Running),
            new Bazaar.Server.Vms.Abstractions.AgentVmInfo(Guid.NewGuid(), _agent, VmGuestOs.Linux, "some-hyperv-vm", VmRunState.Running),
        ]);
        var host = new ProcessGuestHost(
            new ProcessGuestOptions { Enabled = true, AcknowledgeNoIsolation = true, AgentCommand = "/x/agent.dll", ProvisionOnHire = true },
            vms, directory, new Mounts(), new Layout(), new Shares(_share), launcher, new GuestChannelOptions(), new GuestChannelRegistrar(new GuestChannelRegistry(), vms),
            TimeProvider.System, NullLogger<ProcessGuestHost>.Instance);

        await host.StartAsync(TestContext.Current.CancellationToken);
        for (var i = 0; i < 100 && launcher.Starts == 0; i++)
            await Task.Delay(50, TestContext.Current.CancellationToken);
        await host.StopAsync(CancellationToken.None);

        // Only the row this provider recorded is started; the row of another backend is left alone.
        Assert.True(launcher.Starts >= 1);
    }

    [Fact]
    public async Task Without_provision_on_hire_the_directory_is_not_read()
    {
        var launcher = new CountingLauncher();
        var vms = new Vms { [_agent] = [new AgentVmInfo(_vm, GuestOs.Linux, "process-guest-1", false)] };
        var directory = new Directory_([new Bazaar.Server.Vms.Abstractions.AgentVmInfo(_vm, _agent, VmGuestOs.Linux, ProcessGuestProvisioner.GuestName(_agent), VmRunState.Running)]);
        var host = new ProcessGuestHost(
            new ProcessGuestOptions { Enabled = true, AcknowledgeNoIsolation = true, AgentCommand = "/x/agent.dll", Guests = [new ProcessGuestEntry(Guid.NewGuid(), Guid.NewGuid())] },
            vms, directory, new Mounts(), new Layout(), new Shares(_share), launcher, new GuestChannelOptions(), new GuestChannelRegistrar(new GuestChannelRegistry(), vms),
            TimeProvider.System, NullLogger<ProcessGuestHost>.Instance);

        await host.StartAsync(TestContext.Current.CancellationToken);
        await Task.Delay(300, TestContext.Current.CancellationToken);
        await host.StopAsync(CancellationToken.None);

        Assert.Equal(0, launcher.Starts);
    }

    private sealed class Directory_(IReadOnlyList<Bazaar.Server.Vms.Abstractions.AgentVmInfo> running) : IAgentVmDirectory
    {
        public Task<IReadOnlyList<Bazaar.Server.Vms.Abstractions.AgentVmInfo>> ListForAgentAsync(Guid agentId, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<Bazaar.Server.Vms.Abstractions.AgentVmInfo>>([.. running.Where(v => v.AgentId == agentId)]);

        public Task<IReadOnlyList<Bazaar.Server.Vms.Abstractions.AgentVmInfo>> ListRunningAsync(CancellationToken ct) => Task.FromResult(running);
    }

    private static string AgentDll()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Bazaar.slnx")))
        {
            dir = dir.Parent;
        }

        var configuration = new DirectoryInfo(AppContext.BaseDirectory).Parent!.Name;
        var dll = Path.Combine(dir!.FullName, "src", "Bazaar.Guest.Agent", "bin", configuration, "net11.0", "Bazaar.Guest.Agent.dll");
        return File.Exists(dll) ? dll : throw new FileNotFoundException("The guest agent is not built.", dll);
    }

    private sealed class Vms : Dictionary<Guid, List<AgentVmInfo>>, IAgentVmLookup
    {
        public ValueTask<IReadOnlyList<AgentVmInfo>> ListAsync(Guid agentId, CancellationToken ct) =>
            ValueTask.FromResult<IReadOnlyList<AgentVmInfo>>(TryGetValue(agentId, out var list) ? [.. list] : []);
    }

    private sealed class Mounts : IScopedMountStore
    {
        public List<ScopedMountRow> Rows { get; } = [];

        public Task<MountInsertResult> TryInsertAsync(ScopedMountRow row, GuestOs guestOs, CancellationToken ct)
        {
            Rows.Add(row);
            return Task.FromResult(MountInsertResult.Inserted);
        }

        public Task<GuestOs?> GetVmGuestOsAsync(Guid vmId, CancellationToken ct) => Task.FromResult<GuestOs?>(GuestOs.Linux);

        public Task<IReadOnlyList<ScopedMountRow>> ListAttachedAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<ScopedMountRow>>([.. Rows]);

        public Task<ScopedMountRow?> GetAsync(Guid mountId, CancellationToken ct) => Task.FromResult(Rows.FirstOrDefault(r => r.Id == mountId));

        public Task<IReadOnlyList<ScopedMountRow>> ListAttachedForAgentAsync(Guid agentId, CancellationToken ct) => Task.FromResult<IReadOnlyList<ScopedMountRow>>([.. Rows]);

        public Task<bool> MarkDetachedAsync(Guid mountId, DateTimeOffset at, CancellationToken ct) => Task.FromResult(false);
    }

    private sealed class Layout : IGuestMountLayoutProvider
    {
        public GuestMountLayout GetLayout(GuestOs os) => new("/mnt/bazaar/soul", "/mnt/bazaar/workspace", "/mnt/bazaar/profile");
    }

    private sealed class Shares(string root) : HostWorkShareLayout
    {
        public string GetWorktreeRoot(string agentId) => root;

        public string GetPassportFolder(string agentId) => Path.Combine(root, "..", "passport");
    }

    private sealed class CountingLauncher : IGuestProcessLauncher
    {
        public int Starts { get; private set; }

        public IRunningGuestProcess Start(GuestLaunch launch)
        {
            Starts++;
            throw new InvalidOperationException("not expected");
        }
    }

    /// <summary>Starts the real agent with no mount namespace; the share stands in for the workspace root.</summary>
    private sealed class PlainLauncher : IGuestProcessLauncher
    {
        public IRunningGuestProcess Start(GuestLaunch launch)
        {
            var info = new ProcessStartInfo("dotnet") { RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            foreach (var argument in new[] { launch.AgentCommand, "--transport", "stdio", "--vm-id", launch.VmId, "--root", launch.HostShare })
            {
                info.ArgumentList.Add(argument);
            }

            info.Environment["BAZAAR_GUEST_NONCE"] = launch.Nonce;
            return ChildProcessGuest.Start(info, NullLogger.Instance);
        }
    }
}
