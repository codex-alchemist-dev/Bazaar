using Bazaar.Server.Playtest.Abstractions;
using Bazaar.Server.VmMounts.Abstractions;
using Bazaar.Server.VmTransport;
using Bazaar.Server.Vms.Abstractions;

namespace Bazaar.Server.Playtest.Vms.Tests;

public sealed class VmPlaytestGuestProviderTests
{
    private static readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    private sealed class FakeProvisioner(bool fail = false) : ISandboxVmProvisioner
    {
        public List<SandboxVmRequest> Requests { get; } = [];

        public List<Guid> Retired { get; } = [];

        public Task<SandboxVmResult> ProvisionAsync(SandboxVmRequest request, CancellationToken ct)
        {
            Requests.Add(request);
            return Task.FromResult(fail
                ? SandboxVmResult.Fail(new VmProvisionFailure(request.Os, VmProvisionFailureReason.NoBackend, "none"))
                : SandboxVmResult.Success(new SandboxVmInfo(Guid.CreateVersion7(), request.SandboxId, request.Os)));
        }

        public Task RetireAsync(Guid vmId, CancellationToken ct)
        {
            Retired.Add(vmId);
            return Task.CompletedTask;
        }
    }

    private sealed class FakeChannel : IGuestChannel
    {
        public List<(string Path, string Sha)> Puts { get; } = [];

        public ExecRequest? LastExec { get; private set; }

        public Func<Func<OutputChunk, Task>, CancellationToken, Task<ExecResult>>? OnExec { get; set; }

        public long FileSize { get; set; } = 4;

        public Task<ExecResult> ExecAsync(ExecRequest req, Func<OutputChunk, Task> onOutput, CancellationToken ct)
        {
            LastExec = req;
            return OnExec?.Invoke(onOutput, ct) ?? Task.FromResult(new ExecResult(0, false, false));
        }

        public Task PutFileAsync(string guestPath, Stream content, string sha256, CancellationToken ct)
        {
            Puts.Add((guestPath, sha256));
            return Task.CompletedTask;
        }

        public Task GetFileAsync(string guestPath, Stream sink, CancellationToken ct)
        {
            sink.Write(new byte[FileSize]);
            return Task.CompletedTask;
        }

        public Task DeleteFileAsync(string relativePath, CancellationToken ct) => Task.CompletedTask;

        public Task<IReadOnlyList<GuestDirectoryEntry>> ListFilesAsync(string relativeDir, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<GuestDirectoryEntry>>([new GuestDirectoryEntry("a.gd", 3, false)]);

        public Task<string?> ResolveRealPathAsync(string relativePath, CancellationToken ct) => Task.FromResult<string?>(relativePath);

        public Task<IGuestPty> OpenPtyAsync(int cols, int rows, CancellationToken ct) => throw new NotSupportedException();
    }

    private sealed class FakeDirectory(FakeChannel? channel) : IGuestChannelDirectory
    {
        public int Lookups { get; private set; }

        public ValueTask<AgentGuest?> TryGetAsync(string agentId, GuestOs os, CancellationToken ct)
        {
            Lookups++;
            return ValueTask.FromResult<AgentGuest?>(channel is null ? null : new AgentGuest(agentId, Guid.NewGuid(), "vm", os, channel));
        }

        public ValueTask<IReadOnlyList<AgentGuest>> ListAsync(string agentId, CancellationToken ct) => throw new NotSupportedException();

        public ValueTask<IGuestChannel?> TryGetByVmAsync(Guid vmId, CancellationToken ct) => throw new NotSupportedException();
    }

    private sealed class FakeBuilds(params string[] paths) : IPlaytestBuildSource
    {
        public Task<IReadOnlyList<PlaytestBuildFile>> ListAsync(string buildRef, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<PlaytestBuildFile>>([.. paths.Select(p => new PlaytestBuildFile(p, "ab" + p.Length))]);

        public Task<Stream> OpenReadAsync(string buildRef, string relativePath, CancellationToken ct) =>
            Task.FromResult<Stream>(new MemoryStream([1, 2, 3]));
    }

    private static readonly PlaytestVmsSettings _fast = new() { GuestWait = TimeSpan.FromMilliseconds(80), GuestPoll = TimeSpan.FromMilliseconds(10) };

    [Fact]
    public async Task The_profile_is_attested_and_the_vm_is_a_linux_sandbox()
    {
        var vms = new FakeProvisioner();
        await using var sut = new VmPlaytestGuestProvider(vms, new FakeDirectory(new FakeChannel()), new FakeBuilds("p.godot"), _fast);

        await sut.GetGuestAsync("b1", _ct);

        Assert.True(sut.Profile.Satisfies(HostProfile.Required));
        Assert.Equal(VmGuestOs.Linux, Assert.Single(vms.Requests).Os);
    }

    [Fact]
    public async Task The_build_is_copied_under_the_project_root_with_each_hash_and_the_guest_is_reused()
    {
        var channel = new FakeChannel();
        var vms = new FakeProvisioner();
        await using var sut = new VmPlaytestGuestProvider(vms, new FakeDirectory(channel), new FakeBuilds("project.godot", "scripts/a.gd"), _fast);

        var first = await sut.GetGuestAsync("b1", _ct);
        var second = await sut.GetGuestAsync("b1", _ct);

        Assert.Same(first, second);
        Assert.Single(vms.Requests);
        Assert.Equal(["/work/playtest/project.godot", "/work/playtest/scripts/a.gd"], channel.Puts.Select(p => p.Path));
        Assert.All(channel.Puts, p => Assert.StartsWith("ab", p.Sha, StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_different_build_ref_gets_its_own_vm()
    {
        var vms = new FakeProvisioner();
        await using var sut = new VmPlaytestGuestProvider(vms, new FakeDirectory(new FakeChannel()), new FakeBuilds("x"), _fast);

        await sut.GetGuestAsync("b1", _ct);
        await sut.GetGuestAsync("b2", _ct);

        Assert.Equal(2, vms.Requests.Count);
        Assert.NotEqual(vms.Requests[0].SandboxId, vms.Requests[1].SandboxId);
    }

    [Theory]
    [InlineData("/etc/passwd")]
    [InlineData("a/../b")]
    [InlineData("a\\b")]
    [InlineData("a//b")]
    public async Task An_unsafe_build_path_is_refused_and_the_vm_is_retired(string path)
    {
        var vms = new FakeProvisioner();
        await using var sut = new VmPlaytestGuestProvider(vms, new FakeDirectory(new FakeChannel()), new FakeBuilds(path), _fast);

        await Assert.ThrowsAsync<PlaytestVmException>(() => sut.GetGuestAsync("b1", _ct));

        Assert.Single(vms.Retired);
    }

    [Fact]
    public async Task A_guest_that_never_connects_fails_and_the_vm_is_retired()
    {
        var vms = new FakeProvisioner();
        await using var sut = new VmPlaytestGuestProvider(vms, new FakeDirectory(null), new FakeBuilds("x"), _fast);

        await Assert.ThrowsAsync<PlaytestVmException>(() => sut.GetGuestAsync("b1", _ct));

        Assert.Single(vms.Retired);
    }

    [Fact]
    public async Task A_failed_provision_throws_without_a_vm_to_retire()
    {
        var vms = new FakeProvisioner(fail: true);
        await using var sut = new VmPlaytestGuestProvider(vms, new FakeDirectory(new FakeChannel()), new FakeBuilds("x"), _fast);

        await Assert.ThrowsAsync<PlaytestVmException>(() => sut.GetGuestAsync("b1", _ct));

        Assert.Empty(vms.Retired);
    }

    [Fact]
    public async Task Dispose_and_idle_sweep_retire_guests()
    {
        var vms = new FakeProvisioner();
        var clock = new TestClock();
        var sut = new VmPlaytestGuestProvider(vms, new FakeDirectory(new FakeChannel()), new FakeBuilds("x"), _fast with { IdleTimeout = TimeSpan.FromMinutes(5) }, clock);
        await sut.GetGuestAsync("b1", _ct);

        clock.Advance(TimeSpan.FromMinutes(6));
        await sut.GetGuestAsync("b2", _ct);
        Assert.Single(vms.Retired);

        await sut.DisposeAsync();
        Assert.Equal(2, vms.Retired.Count);
    }

    [Fact]
    public async Task Exec_runs_in_the_project_root_and_a_false_callback_cancels_the_process()
    {
        var channel = new FakeChannel();
        var cancelled = false;
        channel.OnExec = async (onOutput, ct) =>
        {
            await onOutput(new OutputChunk(0, "stdout", "x"));
            try
            {
                await Task.Delay(Timeout.Infinite, ct);
            }
            catch (OperationCanceledException)
            {
                cancelled = true;
            }

            return new ExecResult(-1, false, true);
        };
        var guest = new ChannelPlaytestGuest(channel, new PlaytestVmsSettings());

        var result = await guest.ExecAsync(["godot", "--headless"], TimeSpan.FromSeconds(5), _ => false, _ct);

        Assert.True(cancelled);
        Assert.Equal("/work/playtest", channel.LastExec!.Cwd);
        Assert.Equal(-1, result.ExitCode);
    }

    [Fact]
    public async Task A_guest_file_over_the_read_cap_is_refused()
    {
        var channel = new FakeChannel { FileSize = 100 };
        var guest = new ChannelPlaytestGuest(channel, new PlaytestVmsSettings { MaxReadBytes = 10 });

        await Assert.ThrowsAsync<IOException>(() => guest.OpenReadAsync("big.bin", _ct));
        var ok = await new ChannelPlaytestGuest(new FakeChannel { FileSize = 4 }, new PlaytestVmsSettings()).OpenReadAsync("a", _ct);
        Assert.Equal(4, ok.Length);
        Assert.Equal("a.gd", (await guest.ListAsync("", _ct)).Single().Name);
    }

    private sealed class TestClock : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 12, 9, 0, 0, 0, TimeSpan.Zero);

        public void Advance(TimeSpan by) => _now += by;

        public override DateTimeOffset GetUtcNow() => _now;
    }
}
