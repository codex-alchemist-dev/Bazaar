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

    private static readonly RebuildRequest Job = new("b1", 3, ["core", "a"]);

    [Fact]
    public async Task Idle_when_nothing_is_queued()
    {
        var run = new ModuleRebuildRunner(new Jobs(null), new Producer(), new Apply(true), new Clients(true));
        Assert.Equal(RebuildPass.Idle, await run.RunOnceAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Server_swaps_then_clients_rebuild_and_the_job_succeeds()
    {
        var q = new Jobs(Job);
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
        var q = new Jobs(Job);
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
        var q = new Jobs(Job);
        var clients = new Clients(true);
        var run = new ModuleRebuildRunner(q, new Producer(), new Apply(false), clients);

        Assert.Equal(RebuildPass.Failed, await run.RunOnceAsync(TestContext.Current.CancellationToken));
        Assert.Equal(0, clients.Calls);
        Assert.Contains("probation failed", q.Done!.Value.Summary);
    }

    [Fact]
    public async Task Client_failure_after_the_swap_is_reported_as_failed_but_says_the_server_swapped()
    {
        var q = new Jobs(Job);
        var run = new ModuleRebuildRunner(q, new Producer(), new Apply(true), new Clients(false));

        Assert.Equal(RebuildPass.Failed, await run.RunOnceAsync(TestContext.Current.CancellationToken));
        Assert.StartsWith("server swapped; clients failed", q.Done!.Value.Summary);
    }

    [Fact]
    public async Task A_throwing_port_ends_the_job_as_failed()
    {
        var q = new Jobs(Job);
        var run = new ModuleRebuildRunner(q, new ThrowingProducer(), new Apply(true), new Clients(true));
        Assert.Equal(RebuildPass.Failed, await run.RunOnceAsync(TestContext.Current.CancellationToken));
        Assert.False(q.Done!.Value.Ok);
    }

    private sealed class Approval(RebuildApproval answer) : IRebuildSigningApproval
    {
        public Task<RebuildApproval> RequestAsync(RebuildRequest request, CancellationToken ct = default) => Task.FromResult(answer);
    }

    [Fact]
    public async Task Pending_approval_puts_the_job_back_in_the_queue_and_builds_nothing()
    {
        var q = new Jobs(Job, canRelease: true);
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
        var q = new Jobs(Job);
        var producer = new Producer();
        var run = new ModuleRebuildRunner(q, producer, new Apply(true), new Clients(true), null, new Approval(RebuildApproval.Pending));

        Assert.Equal(RebuildPass.Failed, await run.RunOnceAsync(TestContext.Current.CancellationToken));
        Assert.StartsWith("owner approval pending", q.Done!.Value.Summary);
        Assert.Equal(0, producer.Calls);
    }

    [Fact]
    public async Task A_denied_approval_fails_the_job_and_builds_nothing()
    {
        var q = new Jobs(Job, canRelease: true);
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
        var q = new Jobs(Job);
        var run = new ModuleRebuildRunner(q, new Producer(), new Apply(true), new Clients(true), null, new Approval(RebuildApproval.Approved));

        Assert.Equal(RebuildPass.Succeeded, await run.RunOnceAsync(TestContext.Current.CancellationToken));
    }

    private sealed class ThrowingProducer : IServerBuildProducer
    {
        public Task<ServerBuildArtifact> BuildAsync(RebuildRequest request, CancellationToken ct = default) => throw new InvalidOperationException("no sdk");
    }
}
