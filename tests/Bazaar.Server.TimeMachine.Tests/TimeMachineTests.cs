using System.Runtime.CompilerServices;
using Bazaar.Contracts.Gc;
using Bazaar.Server.Gc;
using Bazaar.Server.Gc.Read;

namespace Bazaar.Server.TimeMachine.Tests;

internal sealed class FakeLog : IGcLogReader, IGcReadAccess
{
    public Guid GcId { get; } = Guid.NewGuid();

    public List<GcEvent> Events { get; } = [];

    /// <summary>Per-viewer grants; a viewer not listed is denied.</summary>
    public Dictionary<Guid, GcReadGrant> Grants { get; } = [];

    public int Appends { get; private set; }

    /// <summary>When set, the head the log reports, so a test can make the log look truncated.</summary>
    public long? HeadOverride { get; set; }

    /// <summary>The <c>afterSeq</c> of every read, in order.</summary>
    public List<long> ReadStarts { get; } = [];

    public ValueTask<GcReadGrant> GetGrantAsync(Guid gcId, GcPrincipal viewer, CancellationToken ct) =>
        ValueTask.FromResult(gcId == GcId && Grants.TryGetValue(viewer.Id, out var g) ? g : GcReadGrant.Denied);

    public Task<long> GetHeadSeqAsync(Guid gcId, CancellationToken ct) => Task.FromResult(HeadOverride ?? (Events.Count == 0 ? 0L : Events[^1].Seq));

    public async IAsyncEnumerable<GcEvent> ReadAsync(
        Guid gcId, long afterSeq, int limit, GcPrincipal viewer, [EnumeratorCancellation] CancellationToken ct)
    {
        var grant = await GetGrantAsync(gcId, viewer, ct);
        if (!grant.Allowed)
            throw new GcAccessDeniedException(gcId);
        ReadStarts.Add(afterSeq);
        foreach (var e in Events.Where(e => e.Seq > afterSeq && (grant.FromSeq is null || e.Seq >= grant.FromSeq) && (grant.ThroughSeq is null || e.Seq <= grant.ThroughSeq)).Take(limit))
            yield return e;
    }

    public GcEvent Message(Guid messageId, int version, string text, Guid? author = null)
    {
        var e = new GcEvent(
            GcId, Events.Count + 1L, Guid.NewGuid(), version == 1 ? GcEventKinds.Message : GcEventKinds.MessageEdit,
            AuthorKind.Human, author ?? Guid.NewGuid(), SourceTrust.MemberHuman, false, null, messageId, version, null, null,
            "{\"text\":\"" + text + "\"}", DateTimeOffset.UnixEpoch.AddMinutes(Events.Count));
        Events.Add(e);
        return e;
    }

    public GcEvent Quarantine(long target)
    {
        var e = new GcEvent(
            GcId, Events.Count + 1L, Guid.NewGuid(), GcEventKinds.Quarantine, AuthorKind.System, Guid.NewGuid(),
            SourceTrust.System, false, null, null, null, target, null, null, DateTimeOffset.UnixEpoch);
        Events.Add(e);
        return e;
    }
}

public class ReplayProjectorTests
{
    private static readonly GcPrincipal _owner = new(Guid.NewGuid(), PrincipalKind.Owner, "Owner");
    private static readonly GcPrincipal _outsider = new(Guid.NewGuid(), PrincipalKind.Human, "Outsider");

    private static FakeLog Log()
    {
        var log = new FakeLog();
        log.Grants[_owner.Id] = GcReadGrant.Full;
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        log.Message(a, 1, "a1");
        log.Message(b, 1, "b1");
        log.Message(a, 2, "a2");
        log.Message(b, 2, "b2");
        log.Message(Guid.NewGuid(), 1, "c1");
        return log;
    }

    [Fact]
    public async Task Rebuild_from_zero_equals_live_state_at_N()
    {
        var log = Log();
        var projector = new ReplayProjector(log, log);

        var frame = await projector.ProjectAsync(new ReplayCursor(log.GcId, 3), _owner, CancellationToken.None);

        Assert.Equal(3, frame.EffectiveSeq);
        Assert.False(frame.Clamped);
        // Live state at 3: a at v2, b at v1, and the later edit and message are absent.
        Assert.Equal(2, frame.Messages.Count);
        Assert.Contains("a2", frame.Messages[0].PayloadJson);
        Assert.Equal(2, frame.Messages[0].Version);
        Assert.True(frame.Messages[0].Edited);
        Assert.Contains("b1", frame.Messages[1].PayloadJson);

        // The full replay matches folding the whole log directly.
        var full = await projector.ProjectAsync(new ReplayCursor(log.GcId, 5), _owner, CancellationToken.None);
        var expected = log.Events.Where(e => e.MessageId is not null).GroupBy(e => e.MessageId)
            .Select(g => g.MaxBy(e => e.Version)!.PayloadJson).ToHashSet();
        Assert.Equal(expected, full.Messages.Select(m => m.PayloadJson).ToHashSet());
    }

    [Fact]
    public async Task A_skipped_seq_in_the_log_fails_loud()
    {
        var log = Log();
        log.Events.RemoveAt(2); // seq 3 is lost
        var projector = new ReplayProjector(log, log);

        var ex = await Assert.ThrowsAsync<ReplayGapException>(() =>
            projector.ProjectAsync(new ReplayCursor(log.GcId, 5), _owner, CancellationToken.None));

        Assert.Equal(3, ex.ExpectedSeq);
        Assert.Equal(4, ex.ActualSeq);
    }

    [Fact]
    public async Task A_log_that_ends_before_its_head_fails_loud()
    {
        var log = Log();
        log.HeadOverride = 8; // the head says 8 events, the log holds 5
        var projector = new ReplayProjector(log, log);

        var ex = await Assert.ThrowsAsync<ReplayGapException>(() =>
            projector.ProjectAsync(new ReplayCursor(log.GcId, 8), _owner, CancellationToken.None));

        Assert.Equal(6, ex.ExpectedSeq);
        Assert.Null(ex.ActualSeq);
    }

    [Fact]
    public async Task A_gap_before_the_requested_seq_does_not_fail_a_frame_that_stops_earlier()
    {
        var log = Log();
        log.Events.RemoveAt(3); // seq 4 is lost, but a frame at 3 never reads it
        var projector = new ReplayProjector(log, log);

        var frame = await projector.ProjectAsync(new ReplayCursor(log.GcId, 3), _owner, CancellationToken.None);

        Assert.Equal(3, frame.EffectiveSeq);
    }

    [Fact]
    public async Task A_grant_that_starts_late_is_not_a_gap()
    {
        var log = Log();
        var guest = new GcPrincipal(Guid.NewGuid(), PrincipalKind.Human, "Guest");
        log.Grants[guest.Id] = new GcReadGrant(true, null, 3);
        var projector = new ReplayProjector(log, log);

        var frame = await projector.ProjectAsync(new ReplayCursor(log.GcId, 2), guest, CancellationToken.None);

        Assert.Empty(frame.Messages);
    }

    [Fact]
    public async Task Dm_is_hidden_from_non_members()
    {
        var log = Log();
        var projector = new ReplayProjector(log, log);

        await Assert.ThrowsAsync<GcAccessDeniedException>(() =>
            projector.ProjectAsync(new ReplayCursor(log.GcId, 5), _outsider, CancellationToken.None));
    }

    [Fact]
    public async Task Seq_above_the_grant_is_clamped_to_the_grant()
    {
        var log = Log();
        var left = new GcPrincipal(Guid.NewGuid(), PrincipalKind.Human, "Left");
        log.Grants[left.Id] = GcReadGrant.Through(2);
        var projector = new ReplayProjector(log, log);

        var frame = await projector.ProjectAsync(new ReplayCursor(log.GcId, 5), left, CancellationToken.None);

        Assert.Equal(2, frame.EffectiveSeq);
        Assert.True(frame.Clamped);
        Assert.Equal(2, frame.Messages.Count);
        Assert.All(frame.Messages, m => Assert.Equal(1, m.Version));
    }

    [Fact]
    public async Task Missing_sources_degrade_to_unavailable()
    {
        var log = Log();
        var projector = new ReplayProjector(log, log, kanban: new ThrowingKanban(), souls: new FixedSouls());

        var frame = await projector.ProjectAsync(new ReplayCursor(log.GcId, 5), _owner, CancellationToken.None);

        Assert.False(frame.Kanban.IsAvailable);
        Assert.False(frame.Vault.IsAvailable);
        Assert.False(frame.Reputation.IsAvailable);
        Assert.True(frame.Souls.IsAvailable);
        Assert.Single(frame.Souls.Value!);
        Assert.Equal(3, frame.Messages.Count);
    }

    [Fact]
    public async Task Quarantined_version_is_dropped_for_agents_and_flagged_for_others()
    {
        var log = Log();
        var agent = new GcPrincipal(Guid.NewGuid(), PrincipalKind.Agent, "Agent");
        log.Grants[agent.Id] = GcReadGrant.Full;
        log.Quarantine(5);
        var projector = new ReplayProjector(log, log);

        var asAgent = await projector.ProjectAsync(new ReplayCursor(log.GcId, 6), agent, CancellationToken.None);
        var asOwner = await projector.ProjectAsync(new ReplayCursor(log.GcId, 6), _owner, CancellationToken.None);

        Assert.Equal(2, asAgent.Messages.Count);
        Assert.Equal(3, asOwner.Messages.Count);
        Assert.Single(asOwner.Messages, m => m.Quarantined);
    }

    [Fact]
    public async Task A_quarantined_message_stays_quarantined_after_it_is_edited()
    {
        var log = Log();
        var agent = new GcPrincipal(Guid.NewGuid(), PrincipalKind.Agent, "Agent");
        log.Grants[agent.Id] = GcReadGrant.Full;
        // Events 1..5: a1 (seq 1), b1, a2 (seq 3), b2, c1. Quarantine a's first version, then edit a again.
        log.Quarantine(1);
        var edited = log.Message(log.Events[0].MessageId!.Value, 3, "a3");
        var projector = new ReplayProjector(log, log);

        var asAgent = await projector.ProjectAsync(new ReplayCursor(log.GcId, edited.Seq), agent, CancellationToken.None);
        var asOwner = await projector.ProjectAsync(new ReplayCursor(log.GcId, edited.Seq), _owner, CancellationToken.None);

        Assert.DoesNotContain(asAgent.Messages, m => m.MessageId == edited.MessageId);
        Assert.Equal(2, asAgent.Messages.Count);
        var flagged = Assert.Single(asOwner.Messages, m => m.Quarantined);
        Assert.Equal(edited.MessageId, flagged.MessageId);
        Assert.Equal(3, flagged.Version);
    }

    [Fact]
    public async Task A_message_whose_event_carries_quarantined_trust_is_dropped_for_agents_in_every_version()
    {
        var log = Log();
        var agent = new GcPrincipal(Guid.NewGuid(), PrincipalKind.Agent, "Agent");
        log.Grants[agent.Id] = GcReadGrant.Full;
        var id = Guid.NewGuid();
        log.Events.Add(log.Events[0] with { Seq = log.Events.Count + 1L, EventId = Guid.NewGuid(), MessageId = id, Version = 1, SourceTrust = SourceTrust.Quarantined });
        var last = log.Message(id, 2, "edited");
        var projector = new ReplayProjector(log, log);

        var asAgent = await projector.ProjectAsync(new ReplayCursor(log.GcId, last.Seq), agent, CancellationToken.None);

        Assert.DoesNotContain(asAgent.Messages, m => m.MessageId == id);
    }

    [Fact]
    public async Task Scrubbing_forward_continues_from_the_last_fold_instead_of_reading_from_seq_zero()
    {
        var log = Log();
        var projector = new ReplayProjector(log, log);

        var first = await projector.ProjectAsync(new ReplayCursor(log.GcId, 3), _owner, CancellationToken.None);
        log.ReadStarts.Clear();
        var second = await projector.ProjectAsync(new ReplayCursor(log.GcId, 5), _owner, CancellationToken.None);

        Assert.Equal(2, first.Messages.Count);
        Assert.Equal(3, second.Messages.Count);
        Assert.Equal([3L], log.ReadStarts);
    }

    [Fact]
    public async Task A_frame_built_from_a_checkpoint_equals_one_folded_from_scratch()
    {
        var log = Log();
        var warm = new ReplayProjector(log, log);
        await warm.ProjectAsync(new ReplayCursor(log.GcId, 2), _owner, CancellationToken.None);
        await warm.ProjectAsync(new ReplayCursor(log.GcId, 4), _owner, CancellationToken.None);

        var fromCheckpoint = await warm.ProjectAsync(new ReplayCursor(log.GcId, 5), _owner, CancellationToken.None);
        var fromScratch = await new ReplayProjector(log, log).ProjectAsync(new ReplayCursor(log.GcId, 5), _owner, CancellationToken.None);

        Assert.Equal(fromScratch.Messages, fromCheckpoint.Messages);
    }

    [Fact]
    public async Task Scrubbing_backward_never_uses_a_checkpoint_from_later_in_the_log()
    {
        var log = Log();
        var projector = new ReplayProjector(log, log);
        await projector.ProjectAsync(new ReplayCursor(log.GcId, 5), _owner, CancellationToken.None);

        var back = await projector.ProjectAsync(new ReplayCursor(log.GcId, 2), _owner, CancellationToken.None);

        Assert.Equal(2, back.Messages.Count);
        Assert.All(back.Messages, m => Assert.True(m.VersionSeq <= 2));
    }

    [Fact]
    public async Task A_narrower_grant_does_not_reuse_what_a_wider_grant_folded()
    {
        var log = Log();
        var projector = new ReplayProjector(log, log);
        await projector.ProjectAsync(new ReplayCursor(log.GcId, 5), _owner, CancellationToken.None);

        log.Grants[_owner.Id] = new GcReadGrant(true, 2);
        var narrow = await projector.ProjectAsync(new ReplayCursor(log.GcId, 5), _owner, CancellationToken.None);

        Assert.Equal(2, narrow.EffectiveSeq);
        Assert.All(narrow.Messages, m => Assert.True(m.VersionSeq <= 2));
    }

    private sealed class ThrowingKanban : IKanbanReplaySource
    {
        public Task<IReadOnlyList<ReplayTask>> GetAsync(Guid gcId, long seq, GcPrincipal viewer, CancellationToken ct) =>
            throw new InvalidOperationException("boom");
    }

    private sealed class FixedSouls : ISoulReplaySource
    {
        public Task<IReadOnlyList<ReplaySoulVersion>> GetAsync(Guid gcId, long seq, GcPrincipal viewer, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<ReplaySoulVersion>>([new ReplaySoulVersion(Guid.NewGuid(), 3)]);
    }
}

public class ForkServiceTests
{
    private static readonly GcPrincipal _owner = new(Guid.NewGuid(), PrincipalKind.Owner, "Owner");

    private sealed class CountingProvisioner : IForkTargetProvisioner
    {
        public int Calls { get; private set; }

        public Task<ForkTarget> ProvisionAsync(Guid requestId, Guid sourceGcId, long effectiveSeq, GcPrincipal requester, CancellationToken ct)
        {
            Calls++;
            return Task.FromResult(new ForkTarget(Guid.NewGuid(), "abc123"));
        }
    }

    private static (ForkService Service, FakeLog Log, InMemoryForkLinkStore Store, CountingProvisioner Provisioner) Make()
    {
        var log = new FakeLog();
        log.Grants[_owner.Id] = GcReadGrant.Full;
        for (var i = 0; i < 5; i++)
            log.Message(Guid.NewGuid(), 1, "m" + i);
        var store = new InMemoryForkLinkStore();
        var provisioner = new CountingProvisioner();
        return (new ForkService(log, log, store, provisioner), log, store, provisioner);
    }

    [Fact]
    public async Task Fork_writes_no_messages_and_one_link()
    {
        var (service, log, store, _) = Make();
        var before = log.Events.Count;

        var result = await service.ForkAsync(new ForkRequest(Guid.NewGuid(), log.GcId, 3, _owner), CancellationToken.None);

        Assert.True(result.Created);
        Assert.Equal(before, log.Events.Count);
        Assert.Equal(3, result.Link.SourceSeq);
        Assert.Equal("abc123", result.Link.VaultCommit);
        Assert.Single(await store.ListBySourceAsync(log.GcId, CancellationToken.None));
    }

    [Fact]
    public async Task A_fork_leaves_the_source_frame_and_log_unchanged()
    {
        var (service, log, _, _) = Make();
        var projector = new ReplayProjector(log, log);
        var cursor = new ReplayCursor(log.GcId, 5);
        var before = await projector.ProjectAsync(cursor, _owner, CancellationToken.None);
        var eventsBefore = log.Events.ToArray();

        await service.ForkAsync(new ForkRequest(Guid.NewGuid(), log.GcId, 3, _owner), CancellationToken.None);
        var after = await projector.ProjectAsync(cursor, _owner, CancellationToken.None);

        Assert.Equal(eventsBefore, log.Events);
        Assert.Equal(before.Messages, after.Messages);
        Assert.Equal(0, log.Appends);
    }

    [Fact]
    public async Task Fork_is_idempotent_on_source_seq_and_request_id()
    {
        var (service, log, store, provisioner) = Make();
        var request = new ForkRequest(Guid.NewGuid(), log.GcId, 3, _owner);

        var first = await service.ForkAsync(request, CancellationToken.None);
        var second = await service.ForkAsync(request, CancellationToken.None);
        var other = await service.ForkAsync(request with { RequestId = Guid.NewGuid() }, CancellationToken.None);

        Assert.True(first.Created);
        Assert.False(second.Created);
        Assert.Equal(first.Link.NewGcId, second.Link.NewGcId);
        Assert.NotEqual(first.Link.NewGcId, other.Link.NewGcId);
        Assert.Equal(2, provisioner.Calls);
        Assert.Equal(2, (await store.ListBySourceAsync(log.GcId, CancellationToken.None)).Count);
    }

    [Fact]
    public async Task Fork_clamps_seq_to_the_grant_and_refuses_non_members()
    {
        var (service, log, _, provisioner) = Make();
        var left = new GcPrincipal(Guid.NewGuid(), PrincipalKind.Human, "Left");
        log.Grants[left.Id] = GcReadGrant.Through(2);
        var stranger = new GcPrincipal(Guid.NewGuid(), PrincipalKind.Human, "Stranger");

        var result = await service.ForkAsync(new ForkRequest(Guid.NewGuid(), log.GcId, 99, left), CancellationToken.None);

        Assert.Equal(2, result.Link.SourceSeq);
        await Assert.ThrowsAsync<GcAccessDeniedException>(() =>
            service.ForkAsync(new ForkRequest(Guid.NewGuid(), log.GcId, 1, stranger), CancellationToken.None));
        Assert.Equal(1, provisioner.Calls);
    }
}
