using Bazaar.Contracts.Gateway;
using Bazaar.Server.Constellation.Memory.Consolidation;
using Bazaar.Server.Constellation.Memory.Consolidation.Fakes;
using Bazaar.Server.Constellation.Memory.Notes;
using Bazaar.Server.WorkLife;
using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Server.Constellation.MemoryLoop.Tests;

public sealed class ConsolidationServiceTests
{
    private static readonly Guid _agent = Guid.Parse("00000000-0000-0000-0000-0000000000a1");

    private const string _reply =
        "{\"operations\":[{\"op\":\"create_semantic\",\"slug\":\"backoff\",\"title\":\"Backoff\",\"body\":\"Retry with exponential backoff.\"}],"
        + "\"maintenance_report\":\"Merged two turns into one fact.\\nNothing else changed.\"}";

    private sealed class Rig
    {
        public FakeVault Vault { get; } = new();

        public InMemoryConsolidationCursor Cursor { get; } = new();

        public FakeHomePoster Poster { get; } = new();

        public FakeTimeProvider Time { get; } = new(new DateTimeOffset(2026, 12, 13, 10, 0, 0, TimeSpan.Zero));

        public MemoryLoopConsolidationService Service(ScriptedGateway gateway, IConsolidationLock? locks = null) =>
            new(
                new ConsolidationRunner(gateway, new VaultEpisodeSource(Vault, Cursor, 200), locks ?? new InMemoryConsolidationLock(), Vault, Time),
                Poster,
                new MemoryLoopOptions { ConsolidationEnabled = true });

        public void SeedEpisode(string id) =>
            Vault.Seed(Notes.EpisodePath(_agent, id), Notes.Text(MemoryKind.Episodic, id, "Turn ended", "Tools: git.push x1."));
    }

    private static ScriptedGateway Reply(string json) => new(
        new ModelEvent.TextDelta(json),
        new ModelEvent.UsageReported(new GatewayTokenUsage(100, 0, 0, 0, 50, 0)),
        new ModelEvent.Done(StopReason.EndTurn, "fake-model"));

    [Fact]
    public async Task A_run_commits_the_notes_marks_the_episodes_consumed_and_posts_a_visible_report()
    {
        var rig = new Rig();
        rig.SeedEpisode(Notes.Ulid1);
        rig.SeedEpisode(Notes.Ulid2);
        var ct = TestContext.Current.CancellationToken;

        var report = await rig.Service(Reply(_reply)).RunAsync(_agent, ct);

        Assert.Equal(ConsolidationStatus.Completed, report.Status);
        Assert.Equal(1, report.AcceptedCount);
        Assert.Contains(rig.Vault.Files.Keys, k => k.StartsWith($"agents/{_agent:D}/memory/semantic/", StringComparison.Ordinal));
        Assert.Equal(Notes.Ulid2, await rig.Cursor.GetAsync(_agent.ToString("D"), ct));

        var post = Assert.Single(rig.Poster.Posts);
        Assert.Equal(_agent, post.Agent);
        Assert.StartsWith($"consolidation:{_agent:D}:", post.Key, StringComparison.Ordinal);
        Assert.Contains("Memory consolidation: done, notes committed.", post.Text, StringComparison.Ordinal);
        Assert.Contains("Episodes read: 2", post.Text, StringComparison.Ordinal);
        Assert.Contains("1 accepted, 0 rejected", post.Text, StringComparison.Ordinal);
        Assert.Contains("Written by the consolidation model, quoted as data:", post.Text, StringComparison.Ordinal);
        Assert.Contains("> Merged two turns into one fact.", post.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_second_run_with_no_new_episodes_makes_no_model_call_and_posts_nothing()
    {
        var rig = new Rig();
        rig.SeedEpisode(Notes.Ulid1);
        var ct = TestContext.Current.CancellationToken;
        await rig.Service(Reply(_reply)).RunAsync(_agent, ct);
        rig.Poster.Posts.Clear();
        var gateway = Reply(_reply);

        var report = await rig.Service(gateway).RunAsync(_agent, ct);

        Assert.Equal(0, gateway.Calls);
        Assert.Equal(0, report.EpisodeCount);
        Assert.Empty(rig.Poster.Posts);
    }

    [Fact]
    public async Task A_failed_model_call_is_reported_in_the_gc_and_leaves_the_episodes_for_the_next_run()
    {
        var rig = new Rig();
        rig.SeedEpisode(Notes.Ulid1);
        var ct = TestContext.Current.CancellationToken;
        var gateway = new ScriptedGateway(new ModelEvent.Failure("not_allowed", "route denied"));

        var report = await rig.Service(gateway).RunAsync(_agent, ct);

        Assert.Equal(ConsolidationStatus.GatewayFailed, report.Status);
        Assert.Null(await rig.Cursor.GetAsync(_agent.ToString("D"), ct));
        var post = Assert.Single(rig.Poster.Posts);
        Assert.Contains("stopped, the model call failed", post.Text, StringComparison.Ordinal);
        Assert.Contains("nothing committed", post.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_malformed_reply_is_reported_and_commits_nothing()
    {
        var rig = new Rig();
        rig.SeedEpisode(Notes.Ulid1);

        var report = await rig.Service(Reply("not json")).RunAsync(_agent, TestContext.Current.CancellationToken);

        Assert.Equal(ConsolidationStatus.MalformedOutput, report.Status);
        Assert.DoesNotContain(rig.Vault.Files.Keys, k => k.Contains("/semantic/", StringComparison.Ordinal));
        Assert.Contains("not usable", Assert.Single(rig.Poster.Posts).Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_rejected_operation_is_listed_with_its_reasons()
    {
        var rig = new Rig();
        rig.SeedEpisode(Notes.Ulid1);
        var bad = "{\"operations\":[{\"op\":\"create_semantic\",\"slug\":\"leak\",\"title\":\"Key\",\"body\":\"api_key = sk-ant-api03-AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA\"}],\"maintenance_report\":\"x\"}";

        var report = await rig.Service(Reply(bad)).RunAsync(_agent, TestContext.Current.CancellationToken);

        Assert.Single(report.Rejected);
        Assert.Contains("Rejected #0 create_semantic", Assert.Single(rig.Poster.Posts).Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_run_while_another_holds_the_lock_is_skipped_and_said_so()
    {
        var rig = new Rig();
        rig.SeedEpisode(Notes.Ulid1);
        var locks = new InMemoryConsolidationLock();
        using var held = await locks.TryAcquireAsync(_agent.ToString("D"), TestContext.Current.CancellationToken);
        var gateway = Reply(_reply);

        var report = await rig.Service(gateway, locks).RunAsync(_agent, TestContext.Current.CancellationToken);

        Assert.Equal(ConsolidationStatus.SkippedLocked, report.Status);
        Assert.Equal(0, gateway.Calls);
        Assert.Contains("skipped, another run holds the lock", Assert.Single(rig.Poster.Posts).Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_post_that_fails_is_tried_once_more_with_the_same_key()
    {
        var rig = new Rig();
        rig.SeedEpisode(Notes.Ulid1);
        rig.Poster.Outcomes.Enqueue(HomeGcPostOutcome.Failed);

        await rig.Service(Reply(_reply)).RunAsync(_agent, TestContext.Current.CancellationToken);

        Assert.Equal(2, rig.Poster.Posts.Count);
        Assert.Equal(rig.Poster.Posts[0].Key, rig.Poster.Posts[1].Key);
    }

    [Fact]
    public async Task A_poster_that_throws_does_not_fail_the_run()
    {
        var rig = new Rig();
        rig.SeedEpisode(Notes.Ulid1);
        var service = new MemoryLoopConsolidationService(
            new ConsolidationRunner(Reply(_reply), new VaultEpisodeSource(rig.Vault, rig.Cursor, 200), new InMemoryConsolidationLock(), rig.Vault, rig.Time),
            new ThrowingPoster(),
            new MemoryLoopOptions { ConsolidationEnabled = true });

        var report = await service.RunAsync(_agent, TestContext.Current.CancellationToken);

        Assert.Equal(ConsolidationStatus.Completed, report.Status);
    }

    [Fact]
    public void The_report_text_lists_at_most_five_rejections_and_quotes_model_text_line_by_line()
    {
        var rejected = Enumerable.Range(0, 7).Select(i => new RejectedOperation(i, "create_semantic", null, ["too-large"])).ToList();
        var report = new ConsolidationReport(
            ConsolidationStatus.Completed, 3, 1, 0, rejected, "line one\nline two", null, null, 120, true, null);

        var text = MaintenanceReportText.Compose(report);

        Assert.Equal(5, text.Split('\n').Count(l => l.StartsWith("Rejected #", StringComparison.Ordinal)));
        Assert.Contains("and 2 more rejected.", text, StringComparison.Ordinal);
        Assert.Contains("(1 quarantined, left out)", text, StringComparison.Ordinal);
        Assert.Contains("Tokens: 120 (estimated).", text, StringComparison.Ordinal);
        Assert.Contains("> line one\n> line two", text, StringComparison.Ordinal);
    }

    private sealed class ThrowingPoster : IAgentHomeGcPoster
    {
        public Task<HomeGcPostOutcome> PostAsync(Guid agentId, string clientMessageId, string text, CancellationToken ct) =>
            throw new InvalidOperationException("gc down");
    }
}
