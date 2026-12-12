using Bazaar.Contracts.Gateway;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Constellation.MemoryLoop.Tests;

public sealed class JobsAndWorkerTests
{
    private static readonly Guid _a = Guid.Parse("00000000-0000-0000-0000-0000000000a1");
    private static readonly Guid _b = Guid.Parse("00000000-0000-0000-0000-0000000000a2");

    [Fact]
    public async Task The_queue_dedupes_per_agent_and_lets_an_agent_queue_again_once_taken()
    {
        var jobs = new MemoryLoopJobs();
        var ct = TestContext.Current.CancellationToken;

        Assert.True(jobs.TryEnqueue(_a));
        Assert.False(jobs.TryEnqueue(_a));
        Assert.True(jobs.TryEnqueue(_b));

        Assert.Equal(_a, await jobs.DequeueAsync(ct));
        Assert.True(jobs.TryEnqueue(_a));
        Assert.Equal(_b, await jobs.DequeueAsync(ct));
        Assert.Equal(_a, await jobs.DequeueAsync(ct));
    }

    [Fact]
    public async Task The_worker_drops_a_job_when_a_part_is_missing_and_does_not_throw()
    {
        var worker = new MemoryLoopWorker(new ServiceCollection().BuildServiceProvider(), new MemoryLoopJobs(), new MemoryLoopOptions { ConsolidationEnabled = true });

        await worker.RunOneAsync(_a, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task The_worker_runs_a_queued_job_to_the_end_with_the_registered_parts()
    {
        var vault = new FakeVault();
        vault.Seed(Notes.EpisodePath(_a, Notes.Ulid1), Notes.Text(Bazaar.Server.Constellation.Memory.Notes.MemoryKind.Episodic, Notes.Ulid1, "Turn ended", "Tools: none."));
        var poster = new FakeHomePoster();
        var services = new ServiceCollection();
        services.AddSingleton<Bazaar.Server.Gateway.IModelGateway>(new ScriptedGateway(
            new ModelEvent.TextDelta("{\"operations\":[],\"maintenance_report\":\"Nothing to merge.\"}"),
            new ModelEvent.Done(StopReason.EndTurn, "fake")));
        services.AddSingleton<Bazaar.Server.Constellation.Memory.Consolidation.IEpisodeSource>(
            new VaultEpisodeSource(vault, new Bazaar.Server.Constellation.Memory.Consolidation.Fakes.InMemoryConsolidationCursor(), 200));
        services.AddSingleton<Bazaar.Server.Constellation.Memory.Consolidation.IConsolidationLock>(new Bazaar.Server.Constellation.Memory.Consolidation.Fakes.InMemoryConsolidationLock());
        services.AddSingleton<Bazaar.Server.Constellation.Memory.Write.IMemoryBatchSink>(vault);
        services.AddSingleton<Bazaar.Server.WorkLife.IAgentHomeGcPoster>(poster);
        var worker = new MemoryLoopWorker(services.BuildServiceProvider(), new MemoryLoopJobs(), new MemoryLoopOptions { ConsolidationEnabled = true });

        await worker.RunOneAsync(_a, TestContext.Current.CancellationToken);

        var post = Assert.Single(poster.Posts);
        Assert.Contains("done, nothing to change", post.Text, StringComparison.Ordinal);
    }
}
