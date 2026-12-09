using Bazaar.Server.VmMounts.Abstractions;
using Bazaar.Server.Vms.Abstractions;
using Bazaar.Server.VmTransport;

namespace Bazaar.Server.WhatIf.Host.Tests;

public sealed class SandboxFlowTests
{
    private static readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private static readonly Guid _run = Guid.Parse("22222222-2222-7222-8222-222222222222");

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

    /// <summary>A scripted guest: answers git, CI and bundle commands and records every command it was given.</summary>
    private sealed class FakeChannel : IGuestChannel
    {
        public List<(string Cwd, string[] Argv)> Execs { get; } = [];

        public bool HasRepo { get; set; } = true;

        public bool CiPasses { get; set; } = true;

        public string Numstat { get; set; } = "10\t2\ta.cs\n-\t-\tlogo.png\n3\t0\tb.cs\n";

        public int BundleBytes { get; set; } = 16;

        public Task<ExecResult> ExecAsync(ExecRequest req, Func<OutputChunk, Task> onOutput, CancellationToken ct)
        {
            Execs.Add((req.Cwd, [.. req.Argv]));
            var cmd = string.Join(' ', req.Argv);
            var (code, text) = cmd switch
            {
                "git rev-parse HEAD" => (HasRepo ? 0 : 128, "abcdef1234567\n"),
                _ when cmd.StartsWith("git diff --cached --numstat", StringComparison.Ordinal) => (0, Numstat),
                _ when cmd.StartsWith("dotnet", StringComparison.Ordinal) => (CiPasses ? 0 : 1, "tests\n"),
                _ => (0, string.Empty),
            };
            if (text.Length > 0)
                onOutput(new OutputChunk(0, "stdout", text));
            return Task.FromResult(new ExecResult(code, false, false));
        }

        public Task PutFileAsync(string guestPath, Stream content, string sha256, CancellationToken ct) => throw new NotSupportedException();

        public Task GetFileAsync(string guestPath, Stream sink, CancellationToken ct)
        {
            sink.Write(new byte[BundleBytes]);
            return Task.CompletedTask;
        }

        public Task DeleteFileAsync(string relativePath, CancellationToken ct) => throw new NotSupportedException();

        public Task<IReadOnlyList<GuestDirectoryEntry>> ListFilesAsync(string relativeDir, CancellationToken ct) => throw new NotSupportedException();

        public Task<string?> ResolveRealPathAsync(string relativePath, CancellationToken ct) => throw new NotSupportedException();

        public Task<IGuestPty> OpenPtyAsync(int cols, int rows, CancellationToken ct) => throw new NotSupportedException();
    }

    private sealed class FakeDirectory(IGuestChannel? channel) : IGuestChannelDirectory
    {
        public ValueTask<AgentGuest?> TryGetAsync(string agentId, GuestOs os, CancellationToken ct) =>
            ValueTask.FromResult<AgentGuest?>(channel is null ? null : new AgentGuest(agentId, Guid.NewGuid(), "vm", os, channel));

        public ValueTask<IReadOnlyList<AgentGuest>> ListAsync(string agentId, CancellationToken ct) => throw new NotSupportedException();

        public ValueTask<IGuestChannel?> TryGetByVmAsync(Guid vmId, CancellationToken ct) => throw new NotSupportedException();
    }

    private sealed class FakeHarness : ISandboxHarness
    {
        public List<SandboxHarnessRequest> Tasks { get; } = [];

        public bool Complete { get; set; } = true;

        public Task<SandboxHarnessResult> RunTaskAsync(SandboxHarnessRequest request, CancellationToken ct = default)
        {
            Tasks.Add(request);
            return Task.FromResult(new SandboxHarnessResult(Complete, 100, Complete ? null : "stuck"));
        }

        public Task<SandboxReview> ReviewAsync(SandboxHarnessRequest request, CancellationToken ct = default) =>
            Task.FromResult(new SandboxReview(ReviewBand.Medium, 50));
    }

    private sealed class FakeQuota : ISandboxQuota
    {
        public Task<SandboxQuotaDecision> TryConsumeAsync(SandboxQuotaRequest request, CancellationToken ct = default) =>
            Task.FromResult(SandboxQuotaDecision.Grant(Guid.NewGuid()));

        public Task<bool> RefundAsync(Guid grantId, CancellationToken ct = default) => Task.FromResult(true);
    }

    private sealed class FakePusher : ISandboxRefPusher
    {
        public List<(string Ref, long Bytes)> Pushed { get; } = [];

        public Task<string> PushBundleAsync(string sandboxRef, Stream bundle, CancellationToken ct = default)
        {
            Pushed.Add((sandboxRef, bundle.Length));
            return Task.FromResult(sandboxRef);
        }
    }

    private static readonly WhatIfHostSettings _fast = new() { GuestWait = TimeSpan.FromMilliseconds(80), GuestPoll = TimeSpan.FromMilliseconds(10) };

    private static SandboxVmSpec Spec() => new(_run, "a", Guid.NewGuid(), SandboxEgress.Denied);

    private sealed class Rig
    {
        public FakeProvisioner Vms { get; }

        public FakeChannel Channel { get; } = new();

        public FakeHarness Harness { get; } = new();

        public FakePusher Pusher { get; } = new();

        public VmSandboxVmHost Host { get; }

        public GuestBundlePushGate Gate { get; }

        public Rig(bool provisionFails = false, bool channelUp = true)
        {
            Vms = new FakeProvisioner(provisionFails);
            var registry = new SandboxSessionRegistry();
            Host = new VmSandboxVmHost(Vms, new FakeDirectory(channelUp ? Channel : null), Harness, registry, _fast);
            Gate = new GuestBundlePushGate(registry, Pusher, _fast);
        }
    }

    [Fact]
    public async Task Provision_makes_a_linux_sandbox_vm_and_records_the_base_commit()
    {
        var rig = new Rig();

        var session = await rig.Host.ProvisionAsync(Spec(), _ct);

        Assert.Equal(VmGuestOs.Linux, Assert.Single(rig.Vms.Requests).Os);
        Assert.Equal(rig.Vms.Requests[0].SandboxId.ToString("D"), session.SessionId);
        Assert.Equal("/work/repo", rig.Channel.Execs[0].Cwd);
    }

    [Fact]
    public async Task A_failed_provision_throws_and_leaves_no_vm()
    {
        var rig = new Rig(provisionFails: true);

        await Assert.ThrowsAsync<InvalidOperationException>(() => rig.Host.ProvisionAsync(Spec(), _ct));

        Assert.Empty(rig.Vms.Retired);
    }

    [Fact]
    public async Task A_guest_that_never_connects_or_has_no_repo_retires_the_vm()
    {
        var down = new Rig(channelUp: false);
        await Assert.ThrowsAsync<TimeoutException>(() => down.Host.ProvisionAsync(Spec(), _ct));
        Assert.Single(down.Vms.Retired);

        var noRepo = new Rig();
        noRepo.Channel.HasRepo = false;
        await Assert.ThrowsAsync<InvalidOperationException>(() => noRepo.Host.ProvisionAsync(Spec(), _ct));
        Assert.Single(noRepo.Vms.Retired);
    }

    [Fact]
    public async Task A_spec_with_open_egress_is_refused_before_any_vm()
    {
        var rig = new Rig();

        await Assert.ThrowsAsync<InvalidOperationException>(() => rig.Host.ProvisionAsync(Spec() with { Egress = (SandboxEgress)99 }, _ct));

        Assert.Empty(rig.Vms.Requests);
    }

    [Fact]
    public async Task Tasks_go_to_the_harness_and_collect_measures_ci_diff_review_and_tokens()
    {
        var rig = new Rig();
        var session = await rig.Host.ProvisionAsync(Spec(), _ct);

        var result = await session.RunTaskAsync("do the thing", _ct);
        var measurement = await session.CollectAsync(_ct);

        Assert.True(result.Completed);
        var task = Assert.Single(rig.Harness.Tasks);
        Assert.Equal("do the thing", task.Task);
        Assert.Equal(_run, task.RunId);
        Assert.True(measurement.CiPassed);
        Assert.Equal(15, measurement.DiffLines);
        Assert.Equal(ReviewBand.Medium, measurement.Review);
        Assert.Equal(150, measurement.Tokens);
        Assert.Contains(rig.Channel.Execs, e => e.Argv.SequenceEqual(["git", "diff", "--cached", "--numstat", "abcdef1234567"]));
    }

    [Fact]
    public async Task A_failing_ci_is_a_measurement_not_an_error_and_a_stuck_task_reports_its_code()
    {
        var rig = new Rig();
        rig.Channel.CiPasses = false;
        rig.Harness.Complete = false;
        var session = await rig.Host.ProvisionAsync(Spec(), _ct);

        var task = await session.RunTaskAsync("t", _ct);
        var measurement = await session.CollectAsync(_ct);

        Assert.False(task.Completed);
        Assert.Equal("stuck", task.FailureCode);
        Assert.False(measurement.CiPassed);
    }

    [Fact]
    public async Task Teardown_retires_once_and_the_session_is_gone_from_the_gate()
    {
        var rig = new Rig();
        var session = await rig.Host.ProvisionAsync(Spec(), _ct);

        await session.TeardownAsync(_ct);
        await session.TeardownAsync(_ct);

        Assert.Single(rig.Vms.Retired);
        await Assert.ThrowsAsync<InvalidOperationException>(() => rig.Gate.PushAsync(new SandboxPushRequest(_run, "a", session.SessionId, "sandbox/r/a"), _ct));
    }

    [Fact]
    public async Task The_gate_commits_bundles_and_pushes_host_side_and_only_to_sandbox_refs()
    {
        var rig = new Rig();
        var session = await rig.Host.ProvisionAsync(Spec(), _ct);

        var pushed = await rig.Gate.PushAsync(new SandboxPushRequest(_run, "a", session.SessionId, "sandbox/r/a"), _ct);

        Assert.Equal("sandbox/r/a", pushed);
        Assert.Equal(("sandbox/r/a", 16L), Assert.Single(rig.Pusher.Pushed));
        Assert.Contains(rig.Channel.Execs, e => e.Argv.Contains("bundle") && e.Argv.Contains("^abcdef1234567"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => rig.Gate.PushAsync(new SandboxPushRequest(_run, "a", session.SessionId, "main"), _ct));
        Assert.Single(rig.Pusher.Pushed);
    }

    [Fact]
    public async Task A_bundle_over_the_cap_is_refused_and_nothing_is_pushed()
    {
        var rig = new Rig();
        rig.Channel.BundleBytes = 1000;
        var registry = new SandboxSessionRegistry();
        var host = new VmSandboxVmHost(rig.Vms, new FakeDirectory(rig.Channel), rig.Harness, registry, _fast);
        var gate = new GuestBundlePushGate(registry, rig.Pusher, _fast with { BundleMaxBytes = 100 });
        var session = await host.ProvisionAsync(Spec(), _ct);

        await Assert.ThrowsAsync<IOException>(() => gate.PushAsync(new SandboxPushRequest(_run, "a", session.SessionId, "sandbox/r/a"), _ct));

        Assert.Empty(rig.Pusher.Pushed);
    }

    [Theory]
    [InlineData("1\t2\na", 3)]
    [InlineData("-\t-\tbin\n", 0)]
    [InlineData("", 0)]
    [InlineData("junk\n5\t5\tx", 10)]
    public void Diff_lines_add_added_and_deleted_and_skip_binary_files(string numstat, int expected) =>
        Assert.Equal(expected, VmSandboxSession.CountLines(numstat));

    [Fact]
    public async Task Without_a_harness_or_pusher_the_sandbox_parts_degrade_and_name_what_is_missing()
    {
        var services = new Microsoft.Extensions.DependencyInjection.ServiceCollection();
        Microsoft.Extensions.DependencyInjection.ServiceCollectionServiceExtensions.AddSingleton<ISandboxVmProvisioner>(services, new FakeProvisioner());
        Microsoft.Extensions.DependencyInjection.ServiceCollectionServiceExtensions.AddSingleton<IGuestChannelDirectory>(services, new FakeDirectory(new FakeChannel()));
        Microsoft.Extensions.DependencyInjection.ServiceCollectionServiceExtensions.AddSingleton<ISandboxQuota>(services, new FakeQuota());
        services.AddBazaarWhatIf();
        services.AddBazaarWhatIfHost();
        await using var sp = Microsoft.Extensions.DependencyInjection.ServiceCollectionContainerBuilderExtensions.BuildServiceProvider(services);

        var host = await Assert.ThrowsAsync<Bazaar.Degradation.PartUnavailableException>(
            () => ((ISandboxVmHost)sp.GetService(typeof(ISandboxVmHost))!).ProvisionAsync(Spec(), _ct));
        Assert.Contains("ISandboxHarness", host.Part.Missing);
        var gate = await Assert.ThrowsAsync<Bazaar.Degradation.PartUnavailableException>(
            () => ((ISandboxPushGate)sp.GetService(typeof(ISandboxPushGate))!).PushAsync(new SandboxPushRequest(_run, "a", "s", "sandbox/r/a"), _ct));
        Assert.Contains("ISandboxRefPusher", gate.Part.Missing);
        Assert.IsType<VmSandboxRunner>(sp.GetService(typeof(ISandboxRunner)));
    }

    [Fact]
    public void With_everything_present_the_real_host_and_gate_are_bound()
    {
        var services = new Microsoft.Extensions.DependencyInjection.ServiceCollection();
        Microsoft.Extensions.DependencyInjection.ServiceCollectionServiceExtensions.AddSingleton<ISandboxVmProvisioner>(services, new FakeProvisioner());
        Microsoft.Extensions.DependencyInjection.ServiceCollectionServiceExtensions.AddSingleton<IGuestChannelDirectory>(services, new FakeDirectory(new FakeChannel()));
        Microsoft.Extensions.DependencyInjection.ServiceCollectionServiceExtensions.AddSingleton<ISandboxHarness>(services, new FakeHarness());
        Microsoft.Extensions.DependencyInjection.ServiceCollectionServiceExtensions.AddSingleton<ISandboxRefPusher>(services, new FakePusher());
        services.AddBazaarWhatIf();
        services.AddBazaarWhatIfHost();
        using var sp = Microsoft.Extensions.DependencyInjection.ServiceCollectionContainerBuilderExtensions.BuildServiceProvider(services);

        Assert.IsType<VmSandboxVmHost>(sp.GetService(typeof(ISandboxVmHost)));
        Assert.IsType<GuestBundlePushGate>(sp.GetService(typeof(ISandboxPushGate)));
    }
}
