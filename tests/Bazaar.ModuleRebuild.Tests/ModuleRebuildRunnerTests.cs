using Bazaar.InstalledModules;
using Xunit;

namespace Bazaar.ModuleRebuild.Tests;

public sealed class ModuleRebuildRunnerTests
{
    private sealed class Jobs(RebuildRequest? job, bool canRelease = false) : IRebuildSource
    {
        public (string Id, bool Ok, string? Summary)? Done { get; private set; }

        public (string Id, string? Summary)? Released { get; private set; }

        public Task<bool> ReleaseAsync(string buildId, string? summary, CancellationToken ct = default)
        {
            if (canRelease)
            {
                Released = (buildId, summary);
            }

            return Task.FromResult(canRelease);
        }

        public Task<RebuildRequest?> ClaimNextAsync(CancellationToken ct = default) => Task.FromResult(job);

        public Task<bool> CompleteAsync(string buildId, bool succeeded, string? summary, CancellationToken ct = default)
        {
            Done = (buildId, succeeded, summary);
            return Task.FromResult(true);
        }
    }

    private sealed class Producer : IServerBuildProducer
    {
        public int Calls { get; private set; }

        public Task<ServerBuildArtifact> BuildAsync(RebuildRequest request, CancellationToken ct = default)
        {
            Calls++;
            return Task.FromResult(new ServerBuildArtifact("0.1.0", request.BuildId, new Dictionary<string, ReadOnlyMemory<byte>> { ["installed-modules.json"] = new byte[] { 1 } }));
        }
    }

    private sealed class Apply(bool promoted) : IServerSlotApply
    {
        public int Calls { get; private set; }

        public Task<ServerApplyResult> ApplyAsync(ServerBuildArtifact build, CancellationToken ct = default)
        {
            Calls++;
            return Task.FromResult(new ServerApplyResult(promoted, promoted ? "Promoted" : "RolledBack", promoted ? null : "probation failed"));
        }
    }

    private sealed class Clients(bool ok) : IClientRebuild
    {
        public int Calls { get; private set; }

        public Task<ClientRebuildResult> RebuildAsync(RebuildRequest request, CancellationToken ct = default)
        {
            Calls++;
            return Task.FromResult(new ClientRebuildResult(ok, ok ? "clients published" : "msix failed"));
        }
    }

    private sealed class Gate(string? refusal) : IInstalledModulesGate
    {
        public string? Refusal() => refusal;
    }

    private static readonly RebuildRequest _job = new("b1", 3, ["core", "a"]);

    [Fact]
    public async Task Idle_when_nothing_is_queued()
    {
        var run = new ModuleRebuildRunner(new Jobs(null), new Producer(), new Apply(true), new Clients(true));
        Assert.Equal(RebuildPass.Idle, await run.RunOnceAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Server_swaps_then_clients_rebuild_and_the_job_succeeds()
    {
        var q = new Jobs(_job);
        var apply = new Apply(true);
        var clients = new Clients(true);
        var run = new ModuleRebuildRunner(q, new Producer(), apply, clients);

        Assert.Equal(RebuildPass.Succeeded, await run.RunOnceAsync(TestContext.Current.CancellationToken));
        Assert.Equal(("b1", true), (q.Done!.Value.Id, q.Done.Value.Ok));
        Assert.Equal((1, 1), (apply.Calls, clients.Calls));
    }

    [Fact]
    public async Task Frozen_by_an_incident_builds_nothing_and_fails_the_job_with_the_code()
    {
        var q = new Jobs(_job);
        var producer = new Producer();
        var apply = new Apply(true);
        var run = new ModuleRebuildRunner(q, producer, apply, new Clients(true), new Gate(ModuleRebuildRunner.FrozenCode));

        Assert.Equal(RebuildPass.Failed, await run.RunOnceAsync(TestContext.Current.CancellationToken));
        Assert.Contains(ModuleRebuildRunner.FrozenCode, q.Done!.Value.Summary);
        Assert.Equal((0, 0), (producer.Calls, apply.Calls));
    }

    [Fact]
    public async Task Failed_swap_leaves_the_clients_alone()
    {
        var q = new Jobs(_job);
        var clients = new Clients(true);
        var run = new ModuleRebuildRunner(q, new Producer(), new Apply(false), clients);

        Assert.Equal(RebuildPass.Failed, await run.RunOnceAsync(TestContext.Current.CancellationToken));
        Assert.Equal(0, clients.Calls);
        Assert.Contains("probation failed", q.Done!.Value.Summary);
    }

    [Fact]
    public async Task Client_failure_after_the_swap_is_reported_as_failed_but_says_the_server_swapped()
    {
        var q = new Jobs(_job);
        var run = new ModuleRebuildRunner(q, new Producer(), new Apply(true), new Clients(false));

        Assert.Equal(RebuildPass.Failed, await run.RunOnceAsync(TestContext.Current.CancellationToken));
        Assert.StartsWith("server swapped; clients failed", q.Done!.Value.Summary);
    }

    [Fact]
    public async Task A_throwing_port_ends_the_job_as_failed()
    {
        var q = new Jobs(_job);
        var run = new ModuleRebuildRunner(q, new ThrowingProducer(), new Apply(true), new Clients(true));
        Assert.Equal(RebuildPass.Failed, await run.RunOnceAsync(TestContext.Current.CancellationToken));
        Assert.False(q.Done!.Value.Ok);
        Assert.Equal("stopped: InvalidOperationException: no sdk", q.Done!.Value.Summary);
    }

    private sealed class Approval(RebuildApproval answer) : IRebuildSigningApproval
    {
        public Task<RebuildApproval> RequestAsync(RebuildRequest request, CancellationToken ct = default) => Task.FromResult(answer);
    }

    [Fact]
    public async Task Pending_approval_puts_the_job_back_in_the_queue_and_builds_nothing()
    {
        var q = new Jobs(_job, canRelease: true);
        var producer = new Producer();
        var apply = new Apply(true);
        var clients = new Clients(true);
        var run = new ModuleRebuildRunner(q, producer, apply, clients, null, new Approval(RebuildApproval.Pending));

        Assert.Equal(RebuildPass.Waiting, await run.RunOnceAsync(TestContext.Current.CancellationToken));
        Assert.Null(q.Done);
        Assert.Equal(("b1", ModuleRebuildRunner.ApprovalPendingSummary), q.Released);
        Assert.Equal((0, 0, 0), (producer.Calls, apply.Calls, clients.Calls));
    }

    [Fact]
    public async Task Pending_approval_with_a_source_that_cannot_requeue_fails_the_job_closed()
    {
        var q = new Jobs(_job);
        var producer = new Producer();
        var run = new ModuleRebuildRunner(q, producer, new Apply(true), new Clients(true), null, new Approval(RebuildApproval.Pending));

        Assert.Equal(RebuildPass.Failed, await run.RunOnceAsync(TestContext.Current.CancellationToken));
        Assert.StartsWith("owner approval pending", q.Done!.Value.Summary);
        Assert.Equal(0, producer.Calls);
    }

    [Fact]
    public async Task A_denied_approval_fails_the_job_and_builds_nothing()
    {
        var q = new Jobs(_job, canRelease: true);
        var producer = new Producer();
        var run = new ModuleRebuildRunner(q, producer, new Apply(true), new Clients(true), null, new Approval(RebuildApproval.Denied));

        Assert.Equal(RebuildPass.Failed, await run.RunOnceAsync(TestContext.Current.CancellationToken));
        Assert.StartsWith("owner approval denied", q.Done!.Value.Summary);
        Assert.Null(q.Released);
        Assert.Equal(0, producer.Calls);
    }

    [Fact]
    public async Task With_the_owners_approval_the_rebuild_runs_through()
    {
        var q = new Jobs(_job);
        var run = new ModuleRebuildRunner(q, new Producer(), new Apply(true), new Clients(true), null, new Approval(RebuildApproval.Approved));

        Assert.Equal(RebuildPass.Succeeded, await run.RunOnceAsync(TestContext.Current.CancellationToken));
    }

    private sealed class ThrowingProducer : IServerBuildProducer
    {
        public Task<ServerBuildArtifact> BuildAsync(RebuildRequest request, CancellationToken ct = default) => throw new InvalidOperationException("no sdk");
    }

    private sealed class LeasedJobs(RebuildRequest job, bool holdsLease) : IRebuildSource
    {
        private int _beats;

        public int Beats => Volatile.Read(ref _beats);

        public (bool Ok, string? Summary)? Done { get; private set; }

        public Task<RebuildRequest?> ClaimNextAsync(CancellationToken ct = default) => Task.FromResult<RebuildRequest?>(job);

        public Task<bool> CompleteAsync(string buildId, bool succeeded, string? summary, CancellationToken ct = default)
        {
            Done = (succeeded, summary);
            return Task.FromResult(true);
        }

        public Task<bool> HeartbeatAsync(string buildId, CancellationToken ct = default)
        {
            Interlocked.Increment(ref _beats);
            return Task.FromResult(holdsLease);
        }
    }

    private sealed class SlowProducer(TimeSpan time) : IServerBuildProducer
    {
        public bool SawCancel { get; private set; }

        public async Task<ServerBuildArtifact> BuildAsync(RebuildRequest request, CancellationToken ct = default)
        {
            try
            {
                await Task.Delay(time, ct);
            }
            catch (OperationCanceledException)
            {
                SawCancel = true;
                throw;
            }

            return new ServerBuildArtifact("0.1.0", request.BuildId, new Dictionary<string, ReadOnlyMemory<byte>> { ["installed-modules.json"] = new byte[] { 1 } });
        }
    }

    [Fact]
    public async Task A_long_run_heartbeats_the_claim_while_it_builds_and_still_succeeds()
    {
        var q = new LeasedJobs(_job, holdsLease: true);
        var run = new ModuleRebuildRunner(q, new SlowProducer(TimeSpan.FromMilliseconds(400)), new Apply(true), new Clients(true), heartbeatInterval: TimeSpan.FromMilliseconds(30));

        Assert.Equal(RebuildPass.Succeeded, await run.RunOnceAsync(TestContext.Current.CancellationToken));
        Assert.True(q.Beats >= 3, $"expected several heartbeats, saw {q.Beats}");
        Assert.True(q.Done!.Value.Ok);
    }

    [Fact]
    public async Task A_lost_lease_stops_the_build_and_ends_the_job_failed_with_the_reason()
    {
        var q = new LeasedJobs(_job, holdsLease: false);
        var producer = new SlowProducer(TimeSpan.FromMinutes(5));
        var apply = new Apply(true);
        var run = new ModuleRebuildRunner(q, producer, apply, new Clients(true), heartbeatInterval: TimeSpan.FromMilliseconds(30));

        Assert.Equal(RebuildPass.Failed, await run.RunOnceAsync(TestContext.Current.CancellationToken));
        Assert.True(producer.SawCancel);
        Assert.Equal(0, apply.Calls);
        Assert.Equal(ModuleRebuildRunner.LeaseLostSummary, q.Done!.Value.Summary);
    }
}
