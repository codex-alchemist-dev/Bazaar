using Bazaar.Server.Constellation.Memory.Notes;
using Bazaar.Server.Constellation.Memory.Tools;
using Bazaar.Server.Constellation.Memory.Write;
using Bazaar.Server.Presence.Sources.Abstractions;
using Bazaar.Server.Vault.Access;
using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Server.Constellation.MemoryLoop.Tests;

public sealed class EpisodeSinkTests
{
    private static readonly Guid _agent = Guid.Parse("00000000-0000-0000-0000-0000000000a1");
    private static readonly Guid _gc = Guid.Parse("00000000-0000-0000-0000-0000000000b1");
    private static readonly DateTimeOffset _now = new(2026, 12, 13, 10, 5, 0, TimeSpan.Zero);

    private sealed class Rig : IDisposable
    {
        public FakeVault Vault { get; } = new();

        public FakeTimeProvider Time { get; } = new(_now);

        public MemoryToolService Service { get; }

        public RecordingSink Inner { get; } = new();

        public MemoryLoopEpisodeSink Sink { get; }

        public Rig(bool withService = true)
        {
            Service = new MemoryToolService(
                Vault,
                new MemoryWriteQueueRegistry(Vault, new InMemoryMemorySpool(), Time, 3600, 20),
                new VaultPathAccess(new StaticProjectMembership(new Dictionary<string, ProjectMembers>())),
                new InMemoryMemoryAccessLog(),
                Time);
            Sink = new MemoryLoopEpisodeSink(Inner, () => withService ? Service : null, Time);
        }

        public void Dispose() => Service.Dispose();
    }

    private sealed class RecordingSink : ITurnActivitySink
    {
        public List<TurnActivityKind> Seen { get; } = [];

        public ValueTask OnTurnActivityAsync(TurnActivity activity, CancellationToken ct)
        {
            Seen.Add(activity.Kind);
            return ValueTask.CompletedTask;
        }
    }

    private static TurnActivity Event(Guid turn, TurnActivityKind kind, string? tool = null, Guid? gc = null) =>
        new(_agent, _now, kind, turn, gc, TurnGcKind.Other, null, null, tool);

    [Fact]
    public async Task A_turn_end_queues_one_episode_note_with_the_gc_pointer_and_tool_counts()
    {
        using var rig = new Rig();
        var turn = Guid.NewGuid();
        var ct = TestContext.Current.CancellationToken;

        await rig.Sink.OnTurnActivityAsync(Event(turn, TurnActivityKind.TurnStarted, gc: _gc), ct);
        await rig.Sink.OnTurnActivityAsync(Event(turn, TurnActivityKind.ToolStarted, "kanban.move"), ct);
        await rig.Sink.OnTurnActivityAsync(Event(turn, TurnActivityKind.ToolStarted, "kanban.move"), ct);
        await rig.Sink.OnTurnActivityAsync(Event(turn, TurnActivityKind.ToolStarted, "git.push"), ct);
        await rig.Sink.OnTurnActivityAsync(Event(turn, TurnActivityKind.TurnEnded), ct);
        await rig.Service.FlushTurnAsync(_agent.ToString("D"), ct);

        Assert.Equal(1, rig.Vault.Commits);
        var (path, text) = Assert.Single(rig.Vault.Files);
        Assert.StartsWith($"agents/{_agent:D}/memory/episodes/2026-12-13/", path, StringComparison.Ordinal);
        var note = NoteDocument.Parse(text).Document!;
        Assert.Equal(MemoryKind.Episodic, note.Note.Kind);
        Assert.DoesNotContain(':', note.Note.Title);
        Assert.Equal("Turn ended 2026-12-13 1005 UTC", note.Note.Title);
        Assert.Equal("memory-episode", note.Note.Type);
        Assert.Equal([turn.ToString("D")], note.Note.Origin!.Messages);
        Assert.Contains(_gc.ToString("D"), note.Body, StringComparison.Ordinal);
        Assert.Contains("git.push x1, kanban.move x2", note.Body, StringComparison.Ordinal);
        Assert.Equal(
            [TurnActivityKind.TurnStarted, TurnActivityKind.ToolStarted, TurnActivityKind.ToolStarted, TurnActivityKind.ToolStarted, TurnActivityKind.TurnEnded],
            rig.Inner.Seen);
    }

    [Fact]
    public async Task A_turn_with_no_gc_and_no_tool_writes_no_note()
    {
        using var rig = new Rig();
        var ct = TestContext.Current.CancellationToken;

        await rig.Sink.OnTurnActivityAsync(Event(Guid.NewGuid(), TurnActivityKind.TurnEnded), ct);
        await rig.Service.FlushTurnAsync(_agent.ToString("D"), ct);

        Assert.Empty(rig.Vault.Files);
    }

    [Fact]
    public async Task Without_the_memory_service_the_turn_still_ends_and_the_inner_sink_still_hears_it()
    {
        using var rig = new Rig(withService: false);
        var turn = Guid.NewGuid();

        await rig.Sink.OnTurnActivityAsync(Event(turn, TurnActivityKind.ToolStarted, "x"), TestContext.Current.CancellationToken);
        await rig.Sink.OnTurnActivityAsync(Event(turn, TurnActivityKind.TurnEnded), TestContext.Current.CancellationToken);

        Assert.Equal([TurnActivityKind.ToolStarted, TurnActivityKind.TurnEnded], rig.Inner.Seen);
        Assert.Empty(rig.Vault.Files);
    }

    [Fact]
    public async Task The_episode_is_stored_as_a_system_note_with_no_taint()
    {
        using var rig = new Rig();
        var turn = Guid.NewGuid();
        var ct = TestContext.Current.CancellationToken;
        await rig.Sink.OnTurnActivityAsync(Event(turn, TurnActivityKind.ToolStarted, "web.fetch"), ct);
        await rig.Sink.OnTurnActivityAsync(Event(turn, TurnActivityKind.TurnEnded), ct);
        await rig.Service.FlushTurnAsync(_agent.ToString("D"), ct);

        var note = NoteDocument.Parse(Assert.Single(rig.Vault.Files).Value).Document!.Note;
        Assert.Equal(Bazaar.Server.Security.Taint.ContentTrust.System, note.SourceTrust);
        Assert.False(note.Tainted);
        Assert.Equal(Bazaar.Server.Constellation.Memory.Trust.MemoryTier.AgentVerified, note.Trust);
    }

    [Fact]
    public void The_body_holds_ids_times_and_tool_names_only()
    {
        var body = EpisodeNoteComposer.Body(Guid.Empty, _now, _gc, "project", new Dictionary<string, int> { ["a.b"] = 2 });

        Assert.Contains("GC: " + _gc.ToString("D") + " (project)", body, StringComparison.Ordinal);
        Assert.Contains("Tools: a.b x2.", body, StringComparison.Ordinal);
        Assert.Contains("Tools: none.", EpisodeNoteComposer.Body(Guid.Empty, _now, null, null, new Dictionary<string, int>()), StringComparison.Ordinal);
    }
}
