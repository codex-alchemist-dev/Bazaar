using Bazaar.Server.Constellation.Memory.Notes;
using Bazaar.Server.Constellation.Memory.Trust;
using Bazaar.Server.Vault.Access;
using Bazaar.Erasure.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Server.Constellation.MemoryInbox.Tests;

public sealed class InboxTests
{
    private const string _id1 = "01JAAAAAAAAAAAAAAAAAAAAAA1";
    private const string _id2 = "01JAAAAAAAAAAAAAAAAAAAAAA2";
    private readonly FakeVault _vault = new();
    private readonly FakeStore _store = new();
    private readonly FakeHomePoster _poster = new();
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 13, 3, 0, 0, TimeSpan.Zero));
    private readonly string _agent = Notes.Agent.ToString("D");

    private static MemoryInboxOptions Options() => new() { DreamingEnabled = true };

    private InboxService Service() => new(_store, _vault, _poster, null, _time);

    private DreamingPass Dream(string reply, MemoryInboxOptions? options = null)
    {
        var gateway = new ScriptedGateway(reply);
        var o = options ?? Options();
        return new DreamingPass(gateway, _vault, _store, Service(), _poster, o, _time);
    }

    private void SeedTwoNotes()
    {
        _vault.Seed(Notes.Semantic("tea"), Notes.Text(MemoryKind.Semantic, _id1, "Tea", "Owner likes tea."));
        _vault.Seed(Notes.Semantic("tea-too"), Notes.Text(MemoryKind.Semantic, _id2, "Tea again", "Owner likes tea a lot."));
    }

    [Fact]
    public async Task Dreaming_holds_candidates_writes_nothing_and_says_so_in_the_home_gc()
    {
        SeedTwoNotes();
        var tea = Notes.Semantic("tea");
        var dup = Notes.Semantic("tea-too");
        var reply = $$"""
            {"proposals":[
              {"op":"merge_duplicates","path":"{{tea}}","drop_path":"{{dup}}","title":"Tea","body":"Owner likes tea.","reason":"same fact"},
              {"op":"failure_lesson","slug":"missed-standup","title":"Missed the standup","body":"Set a reminder.","reason":"episode"},
              {"op":"rewrite","path":"agents/other/memory/semantic/x.md","body":"x"}],
             "summary":"two duplicates"}
            """;

        await Dream(reply).RunAsync(Notes.Agent, TestContext.Current.CancellationToken);

        Assert.Equal(0, _vault.Commits);
        Assert.Equal(3, _store.Items.Count);
        Assert.All(_store.Items, i => Assert.Equal(InboxStatus.Pending, i.Status));
        Assert.Contains(_store.Items, i => i.Kind == InboxKind.FailureLesson && i.Op == InboxOp.Create && i.BaseVersion is null);
        Assert.Contains(_store.Items, i => i.Op == InboxOp.Deprecate && i.TargetPath == dup);
        var announce = Assert.Single(_poster.Posts, p => p.Key.StartsWith("inbox:", StringComparison.Ordinal));
        Assert.Equal(Notes.Agent, announce.Agent);
        Assert.Contains("3 candidate(s)", announce.Text);
        Assert.Contains("\"Missed the standup\"", announce.Text);
        var report = Assert.Single(_poster.Posts, p => p.Key.StartsWith("dreaming:", StringComparison.Ordinal));
        Assert.Contains("1 proposal(s) dropped", report.Text);
        Assert.Contains("Written by the dreaming model, quoted as data", report.Text);
    }

    [Fact]
    public async Task Dreaming_items_are_t1_and_tainted()
    {
        SeedTwoNotes();
        var reply = $$"""{"proposals":[{"op":"rewrite","path":"{{Notes.Semantic("tea")}}","body":"Better.","reason":"r"}]}""";

        await Dream(reply).RunAsync(Notes.Agent, TestContext.Current.CancellationToken);

        var item = Assert.Single(_store.Items);
        Assert.True(item.Tainted);
        var doc = NoteDocument.Parse(item.NoteText).Document!;
        Assert.Equal(MemoryTier.UntrustedDerived, doc.Note.Trust);
        Assert.Equal(2, doc.Note.Version);
        Assert.Equal(1, item.BaseVersion);
    }

    [Fact]
    public async Task Dreaming_is_off_by_default_and_respects_min_hours_and_the_pending_cap()
    {
        SeedTwoNotes();
        var gateway = new ScriptedGateway("""{"proposals":[]}""");
        var off = new DreamingPass(gateway, _vault, _store, Service(), _poster, new MemoryInboxOptions(), _time);
        await off.RunAsync(Notes.Agent, TestContext.Current.CancellationToken);
        Assert.Equal(0, gateway.Calls);

        _store.Items.Add(Pending("existing"));
        var recent = new DreamingPass(gateway, _vault, _store, Service(), _poster, Options(), _time);
        await recent.RunAsync(Notes.Agent, TestContext.Current.CancellationToken);
        Assert.Equal(0, gateway.Calls);

        _time.Advance(TimeSpan.FromHours(25));
        var capped = new DreamingPass(gateway, _vault, _store, Service(), _poster, Options() with { MaxPendingPerAgent = 1 }, _time);
        await capped.RunAsync(Notes.Agent, TestContext.Current.CancellationToken);
        Assert.Equal(0, gateway.Calls);
        Assert.Contains(_poster.Posts, p => p.Text.Contains("skipped", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Malformed_reply_proposes_nothing_and_reports()
    {
        SeedTwoNotes();
        await Dream("not json").RunAsync(Notes.Agent, TestContext.Current.CancellationToken);
        Assert.Empty(_store.Items);
        Assert.Contains(_poster.Posts, p => p.Text.Contains("malformed", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Promote_writes_the_note_at_the_owners_tier_and_says_so()
    {
        SeedTwoNotes();
        await Dream($$"""{"proposals":[{"op":"rewrite","path":"{{Notes.Semantic("tea")}}","body":"Better.","reason":"r"}]}""").RunAsync(Notes.Agent, TestContext.Current.CancellationToken);
        var item = _store.Items.Single();

        var outcome = await Service().PromoteAsync(item.Id, MemoryTier.OwnerPromoted, "owner-1", TestContext.Current.CancellationToken);

        Assert.Equal(InboxDecisionOutcome.Done, outcome);
        var written = NoteDocument.Parse(_vault.Files[item.TargetPath]).Document!;
        Assert.Equal(MemoryTier.OwnerPromoted, written.Note.Trust);
        Assert.Equal("Better.", written.Body.Trim());
        Assert.Contains("owner owner-1 to T3", _vault.Trailers.Single());
        Assert.Contains(_poster.Posts, p => p.Key == $"inbox:{item.Id:D}:promoted" && p.Text.Contains("T3", StringComparison.Ordinal));
        Assert.Equal(InboxDecisionOutcome.NotPending, await Service().PromoteAsync(item.Id, MemoryTier.AgentVerified, "owner-1", TestContext.Current.CancellationToken));
        Assert.Equal(1, _vault.Commits);
    }

    [Fact]
    public async Task Promote_of_a_moved_base_is_stale_and_writes_nothing()
    {
        SeedTwoNotes();
        await Dream($$"""{"proposals":[{"op":"rewrite","path":"{{Notes.Semantic("tea")}}","body":"Better.","reason":"r"}]}""").RunAsync(Notes.Agent, TestContext.Current.CancellationToken);
        var item = _store.Items.Single();
        _vault.Seed(item.TargetPath, Notes.Text(MemoryKind.Semantic, _id1, "Tea", "Changed meanwhile.", version: 5));

        var outcome = await Service().PromoteAsync(item.Id, MemoryTier.AgentVerified, "owner-1", TestContext.Current.CancellationToken);

        Assert.Equal(InboxDecisionOutcome.Stale, outcome);
        Assert.Equal(0, _vault.Commits);
        Assert.Equal(InboxStatus.Stale, _store.Items.Single().Status);
        Assert.Contains(_poster.Posts, p => p.Key == $"inbox:{item.Id:D}:stale");
    }

    [Fact]
    public async Task A_failed_commit_leaves_the_item_pending()
    {
        SeedTwoNotes();
        await Dream($$"""{"proposals":[{"op":"rewrite","path":"{{Notes.Semantic("tea")}}","body":"Better.","reason":"r"}]}""").RunAsync(Notes.Agent, TestContext.Current.CancellationToken);
        _vault.FailCommits = true;

        var outcome = await Service().PromoteAsync(_store.Items.Single().Id, MemoryTier.AgentVerified, "owner-1", TestContext.Current.CancellationToken);

        Assert.Equal(InboxDecisionOutcome.CommitFailed, outcome);
        Assert.Equal(InboxStatus.Pending, _store.Items.Single().Status);
    }

    [Fact]
    public async Task Reject_writes_nothing_and_quotes_the_reason_in_the_home_gc()
    {
        var item = Pending("Idea");
        _store.Items.Add(item);

        var outcome = await Service().RejectAsync(item.Id, "not true", "owner-1", TestContext.Current.CancellationToken);

        Assert.Equal(InboxDecisionOutcome.Done, outcome);
        Assert.Equal(0, _vault.Commits);
        Assert.Contains(_poster.Posts, p => p.Key == $"inbox:{item.Id:D}:rejected" && p.Text.Contains("\"not true\"", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Expiry_makes_old_pending_items_stale()
    {
        _store.Items.Add(Pending("Old") with { CreatedAt = _time.GetUtcNow().AddDays(-40) });
        _store.Items.Add(Pending("New"));

        var n = await Service().ExpireAsync(30, TestContext.Current.CancellationToken);

        Assert.Equal(1, n);
        Assert.Equal(InboxStatus.Pending, _store.Items.Single(i => i.Title == "New").Status);
    }

    [Fact]
    public async Task Erase_replaces_notes_with_tombstones_removes_held_items_and_says_so()
    {
        SeedTwoNotes();
        _vault.Seed(Notes.Episode("2026-11-01", "01JAAAAAAAAAAAAAAAAAAAAAB1"), Notes.Text(MemoryKind.Episodic, "01JAAAAAAAAAAAAAAAAAAAAAB1", "ep", "turn"));
        _vault.Seed(Notes.Episode("2026-12-10", "01JAAAAAAAAAAAAAAAAAAAAAB2"), Notes.Text(MemoryKind.Episodic, "01JAAAAAAAAAAAAAAAAAAAAAB2", "ep", "turn"));
        _store.Items.Add(Pending("x") with { TargetPath = Notes.Semantic("tea") });
        var eraser = new MemoryEraser(_vault, _store, _poster, null, null, Options(), _time);

        var all = await eraser.EraseAsync(new EraseOrder(Notes.Agent, null, null, true), "owner-1", TestContext.Current.CancellationToken);

        Assert.Equal(EraseStatus.Erased, all.Status);
        Assert.Equal(4, all.Notes);
        Assert.Equal(1, all.InboxItems);
        Assert.All(_vault.Files.Values, text =>
        {
            var note = NoteDocument.Parse(text).Document!;
            Assert.Equal("[erased]", note.Body.Trim());
            Assert.Equal(MemoryNoteStatus.Deprecated, note.Note.Status);
            Assert.Equal(MemoryTier.Quarantined, note.Note.Trust);
        });
        var post = Assert.Single(_poster.Posts);
        Assert.StartsWith("erase:", post.Key, StringComparison.Ordinal);
        Assert.Contains("git history", post.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("tea", post.Text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Erase_by_date_touches_only_older_episodes()
    {
        _vault.Seed(Notes.Episode("2026-11-01", "01JAAAAAAAAAAAAAAAAAAAAAB1"), Notes.Text(MemoryKind.Episodic, "01JAAAAAAAAAAAAAAAAAAAAAB1", "ep", "turn"));
        var keep = Notes.Episode("2026-12-10", "01JAAAAAAAAAAAAAAAAAAAAAB2");
        var keepText = Notes.Text(MemoryKind.Episodic, "01JAAAAAAAAAAAAAAAAAAAAAB2", "ep", "turn");
        _vault.Seed(keep, keepText);
        var eraser = new MemoryEraser(_vault, _store, _poster, null, null, Options(), _time);

        var result = await eraser.EraseAsync(new EraseOrder(Notes.Agent, null, new DateOnly(2026, 12, 1), false), "owner-1", TestContext.Current.CancellationToken);

        Assert.Equal(1, result.Notes);
        Assert.Equal(keepText, _vault.Files[keep]);
    }

    [Fact]
    public async Task Erase_refuses_a_bad_order_a_path_outside_the_area_a_hold_and_too_many_notes()
    {
        SeedTwoNotes();
        var ct = TestContext.Current.CancellationToken;
        var plain = new MemoryEraser(_vault, _store, _poster, null, null, Options(), _time);
        Assert.Equal(EraseStatus.BadOrder, (await plain.EraseAsync(new EraseOrder(Notes.Agent, null, null, false), "o", ct)).Status);
        Assert.Equal(EraseStatus.BadOrder, (await plain.EraseAsync(new EraseOrder(Notes.Agent, ["company/memory/semantic/x.md"], null, false), "o", ct)).Status);
        Assert.Equal(EraseStatus.BadOrder, (await plain.EraseAsync(new EraseOrder(Notes.Agent, [Notes.Semantic("tea")], null, true), "o", ct)).Status);

        var held = new MemoryEraser(_vault, _store, _poster, null, new FakeHolds(new ActiveLegalHold(Guid.NewGuid(), "company", "x")), Options(), _time);
        Assert.Equal(EraseStatus.Held, (await held.EraseAsync(new EraseOrder(Notes.Agent, null, null, true), "o", ct)).Status);

        var small = new MemoryEraser(_vault, _store, _poster, null, null, Options() with { MaxEraseNotes = 1 }, _time);
        Assert.Equal(EraseStatus.TooMany, (await small.EraseAsync(new EraseOrder(Notes.Agent, null, null, true), "o", ct)).Status);
        Assert.Equal(0, _vault.Commits);
        Assert.Empty(_poster.Posts);
    }

    private InboxItem Pending(string title) => new(
        Guid.NewGuid(), _agent, InboxOp.Rewrite, InboxKind.Patch, Notes.Semantic("zzz"), 1, "x", title, [], true, "r", "run", InboxStatus.Pending, null, null, null, _time.GetUtcNow());
}
