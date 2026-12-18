using System.Diagnostics;
using Bazaar.Guest.Agent;
using Bazaar.Server.CodingGit;
using Bazaar.Server.CodingGit.Fakes;
using Bazaar.Server.CodingRunner;
using Bazaar.Server.Vault.Git;
using Bazaar.Server.VmMounts.Abstractions;
using Bazaar.Server.VmTransport;

namespace Bazaar.Server.Coding.GuestHost.Tests;

/// <summary>The agent's VM as the VM store lists it.</summary>
internal sealed class ListedVms(Guid vmId, string name, GuestOs os = GuestOs.Linux) : IAgentVmLookup
{
    public ValueTask<IReadOnlyList<AgentVmInfo>> ListAsync(Guid agentId, CancellationToken ct) =>
        ValueTask.FromResult<IReadOnlyList<AgentVmInfo>>([new AgentVmInfo(vmId, os, name, false)]);
}

/// <summary>The scoped mounts the VM store holds. Only the per-agent listing is used.</summary>
internal sealed class ListedMounts(params ScopedMountRow[] rows) : IScopedMountStore
{
    public Task<MountInsertResult> TryInsertAsync(ScopedMountRow row, GuestOs guestOs, CancellationToken ct) => throw new NotSupportedException();

    public Task<GuestOs?> GetVmGuestOsAsync(Guid vmId, CancellationToken ct) => throw new NotSupportedException();

    public Task<IReadOnlyList<ScopedMountRow>> ListAttachedAsync(CancellationToken ct) => throw new NotSupportedException();

    public Task<ScopedMountRow?> GetAsync(Guid mountId, CancellationToken ct) => throw new NotSupportedException();

    public Task<IReadOnlyList<ScopedMountRow>> ListAttachedForAgentAsync(Guid agentId, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<ScopedMountRow>>([.. rows.Where(r => r.AgentId == agentId && r.DetachedAt is null)]);

    public Task<bool> MarkDetachedAsync(Guid mountId, DateTimeOffset at, CancellationToken ct) => throw new NotSupportedException();
}

/// <summary>A fixed guest layout whose workspace path is a local folder, so a real guest agent on this machine sees the same files the host's share holds.</summary>
internal sealed class LocalGuestLayout(string workspacePath, string? windowsWorkspacePath = null) : IGuestMountLayoutProvider
{
    public GuestMountLayout GetLayout(GuestOs os) => os == GuestOs.Windows && windowsWorkspacePath is not null
        ? new(@"C:\unused\soul", windowsWorkspacePath, @"C:\unused\profile")
        : new("/unused/soul", workspacePath, "/unused/profile");
}

/// <summary>
/// One agent with a real guest agent (its own <c>Bazaar.Guest.Agent</c> code, started in this process, running real child processes) connected to a
/// real <see cref="GuestChannel"/> over the loopback transport, registered in a real <see cref="GuestChannelDirectory"/>. The agent's work share is a
/// local folder that is also the guest's workspace mount path and its first allowed root. A real git repository holds one task worktree on the share.
/// </summary>
internal sealed class GuestHostRig : IAsyncDisposable
{
    public const string Slug = "task-1";
    public const string RepoId = "repo1";

    private readonly LoopbackListener _listener = new();
    private readonly LoopbackGuestEnd _guestEnd;
    private readonly Task<int> _agentRun;

    private GuestHostRig(string baseDir, GuestChannel channel, LoopbackListener listener, LoopbackGuestEnd end, Task<int> run)
    {
        BaseDir = baseDir;
        Channel = channel;
        _guestEnd = end;
        _agentRun = run;
        _listener = listener;
    }

    public Guid AgentId { get; private set; } = Guid.NewGuid();

    public Guid VmId { get; } = Guid.NewGuid();

    public string BaseDir { get; }

    public string Share => Path.Combine(BaseDir, "share");

    public string Passport => Path.Combine(BaseDir, "passport");

    public string RepoPath => Path.Combine(BaseDir, "repo");

    public GuestChannel Channel { get; }

    public GuestChannelDirectory Directory { get; private set; } = null!;

    public CodingGitService Service { get; private set; } = null!;

    public CodingWorktree Worktree { get; private set; } = null!;

    public CodingWorktreeRegistry Worktrees { get; } = new();

    public string Key { get; } = "key-" + Guid.NewGuid().ToString("N");

    public LibGit2GitProvider Git { get; } = new();

    public static async Task<GuestHostRig> StartAsync(bool attachMount = true, Guid? agentId = null)
    {
        var baseDir = Path.Combine(Path.GetTempPath(), "bazaar-cgh-" + Guid.NewGuid().ToString("N"));
        var share = Path.Combine(baseDir, "share");
        System.IO.Directory.CreateDirectory(share);
        System.IO.Directory.CreateDirectory(Path.Combine(baseDir, "passport"));
        // The share is canonical so that a symlinked temp folder does not make the host and guest paths differ.
        var real = Path.GetFullPath(share);

        var vmName = "vm-test";
        var nonce = "nonce-test";
        var listener = new LoopbackListener();
        var accept = listener.AcceptAsync("peer-1", CancellationToken.None);
        var end = listener.Connect("peer-1");
        var agent = new GuestAgent(
            new GuestAgentOptions { VmId = vmName, Nonce = nonce, AllowedRoots = [real], HeartbeatInterval = TimeSpan.FromHours(1) },
            new StreamGuestTransport(end.FromHost, end.ToHost),
            null);
        var run = Task.Run(() => agent.RunAsync(CancellationToken.None));
        var channel = await GuestChannel.OpenAsync(await accept.AsTask().WaitAsync(TimeSpan.FromSeconds(20)), new GuestHandshake(vmName, nonce));
        var rig = new GuestHostRig(baseDir, channel, listener, end, run);
        if (agentId is { } id)
        {
            rig.AgentId = id;
        }

        await rig.InitializeAsync(vmName, attachMount);
        return rig;
    }

    public ScopedMountRow WorkspaceMount(string? hostPath = null, MountMode mode = MountMode.Rw) =>
        new(Guid.NewGuid(), AgentId, VmId, MountKind.Workspace, hostPath ?? Share, Share, mode, null);

    public DirectoryGuestWorktreeSource Source(params ScopedMountRow[] mounts) => new(
        Directory, Worktrees, new FixedWorkShareLayout(Share, Passport), new LocalGuestLayout(Share), new ListedMounts(mounts));

    private async Task InitializeAsync(string vmName, bool attachMount)
    {
        var registry = new GuestChannelRegistry();
        registry.Register(VmId, AgentId.ToString("D"), vmName, GuestOs.Linux, Channel);
        Directory = new GuestChannelDirectory(registry, new ListedVms(VmId, vmName));
        Service = new CodingGitService(
            new FixedWorkShareLayout(Share, Passport), new InMemoryCodingGitEngine(), new FakeHostPushPort(), new FakePushGate(), new FakeAgentGitIdentity(), new WorktreeLocks());
        Worktree = await Service.CreateWorktreeAsync(new CreateWorktreeRequest(AgentId.ToString("D"), new RepoRef(RepoId, "main"), Slug, "gc-1", "task-1"));

        await GitAsync(BaseDir, "init", "-q", "-b", "main", RepoPath);
        await File.WriteAllTextAsync(Path.Combine(RepoPath, "README.md"), "hello\n");
        await GitAsync(RepoPath, "add", "-A");
        await GitAsync(RepoPath, "-c", "user.name=t", "-c", "user.email=t@example.invalid", "commit", "-q", "-m", "init");
        System.IO.Directory.CreateDirectory(Path.GetDirectoryName(Worktree.Path)!);
        await Git.AddWorktreeAsync(RepoPath, Worktree.Branch.Value, Worktree.Path, CancellationToken.None);
        Worktrees.Register(Key, Worktree);
        _ = attachMount;
    }

    private static async Task GitAsync(string cwd, params string[] args)
    {
        var info = new ProcessStartInfo("git") { WorkingDirectory = cwd, RedirectStandardError = true, RedirectStandardOutput = true };
        foreach (var arg in args)
        {
            info.ArgumentList.Add(arg);
        }

        using var process = Process.Start(info)!;
        await process.WaitForExitAsync();
        Assert.True(process.ExitCode == 0, "git " + string.Join(' ', args) + ": " + await process.StandardError.ReadToEndAsync());
    }

    public async ValueTask DisposeAsync()
    {
        await Channel.DisposeAsync();
        await _agentRun.WaitAsync(TimeSpan.FromSeconds(20));
        await _guestEnd.ToHost.DisposeAsync();
        await _guestEnd.FromHost.DisposeAsync();
        await _listener.DisposeAsync();
        try
        {
            System.IO.Directory.Delete(BaseDir, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
