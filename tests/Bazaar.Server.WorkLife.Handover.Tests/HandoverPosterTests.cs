using Bazaar.Contracts.Gc;
using Bazaar.RyuseiFuda.Kanban;
using Bazaar.Server.Gc.Create;
using Bazaar.Server.GcPing;

namespace Bazaar.Server.WorkLife.Handover.Tests;

public sealed class HandoverPosterTests
{
    private static readonly Guid _agent = Guid.Parse("00000000-0000-0000-0000-00000000beef");
    private static readonly DateTimeOffset _at = new(2026, 12, 12, 17, 0, 0, TimeSpan.Zero);

    private static (GcHandoverPoster Poster, FakeWriter Writer, FakeCodec Codec, FakeEnsurer Ensurer) Make(Guid? owner = null, params HandoverCard[] cards)
    {
        var writer = new FakeWriter();
        var codec = new FakeCodec();
        var ensurer = new FakeEnsurer();
        return (new GcHandoverPoster(new FakeCards(cards), writer, codec, new FakeAgents(), ensurer, new HandoverOptions(), new FakeOwner(owner)), writer, codec, ensurer);
    }

    [Fact]
    public async Task Note_goes_to_the_agents_fixed_home_gc_as_a_system_message_sealed_under_the_agent()
    {
        var (poster, writer, codec, _) = Make(null, Cards.Make("later", TaskState.Ready, Cards.Gc2), Cards.Make("now", TaskState.InProgress, Cards.Gc1));
        var episode = Guid.NewGuid();

        var outcome = await poster.PostNoteAsync(_agent, episode, _at, WrapUpOutcome.Ran, CancellationToken.None);

        Assert.Equal(HandoverPostOutcome.Posted, outcome);
        var request = Assert.Single(writer.Appended);
        Assert.Equal(HandoverHomeGc.IdFor(_agent), request.GcId);
        Assert.Equal(GcEventKinds.Message, request.Kind);
        Assert.Equal(AuthorKind.System, request.AuthorKind);
        Assert.Equal(Guid.Empty, request.AuthorId);
        Assert.Equal(SourceTrust.System, request.SourceTrust);
        Assert.Equal($"handover:{_agent:D}:{episode:D}", request.ClientMsgId);
        var sealedText = Assert.Single(codec.Sealed);
        Assert.Equal(_agent, sealedText.Author);
        Assert.EndsWith(HandoverText.RanLine, sealedText.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Another_modules_text_goes_to_the_same_home_gc_as_the_system_with_its_own_key_and_lists_no_cards()
    {
        var (poster, writer, codec, ensurer) = Make(null, Cards.Make("now", TaskState.InProgress, Cards.Gc1));
        var outcome = await poster.PostAsync(_agent, "consolidation:x", "Memory consolidation: done.", CancellationToken.None);

        Assert.Equal(HomeGcPostOutcome.Posted, outcome);
        var request = Assert.Single(writer.Appended);
        Assert.Equal(HandoverHomeGc.IdFor(_agent), request.GcId);
        Assert.Equal(AuthorKind.System, request.AuthorKind);
        Assert.Equal(SourceTrust.System, request.SourceTrust);
        Assert.Equal("consolidation:x", request.ClientMsgId);
        Assert.Equal("Memory consolidation: done.", Assert.Single(codec.Sealed).Text);
        Assert.Single(ensurer.Requests);
    }

    [Fact]
    public async Task Another_modules_text_is_Nothing_when_the_home_gc_is_missing()
    {
        var (poster, writer, _, _) = Make(null);
        writer.MissingGcs.Add(HandoverHomeGc.IdFor(_agent));

        Assert.Equal(HomeGcPostOutcome.Nothing, await poster.PostAsync(_agent, "k", "text", CancellationToken.None));
    }

    private sealed class RecordingPinger : IGcPinger
    {
        public List<(Guid Gc, Guid SealAs, string Key, IReadOnlyList<PingPart> Parts)> Posts { get; } = [];

        public Task<Bazaar.Server.Agents.Turns.Posting.GcMentionRoster> MembersAsync(Guid gcId, CancellationToken ct) => throw new NotSupportedException();

        public Task<PingResult> PostAsync(Guid gcId, Guid sealAsAgentId, string key, IReadOnlyList<PingPart> parts, CancellationToken ct)
        {
            Posts.Add((gcId, sealAsAgentId, key, parts));
            return Task.FromResult(new PingResult(true, false, 1, [sealAsAgentId], []));
        }

        public Task<bool> JoinAsync(Guid gcId, Guid principalId, string key, CancellationToken ct) => throw new NotSupportedException();
    }

    [Fact]
    public async Task A_mentioning_post_is_one_visible_line_in_the_home_gc_that_pings_the_agent()
    {
        var pinger = new RecordingPinger();
        var ensurer = new FakeEnsurer();
        var poster = new GcHandoverPoster(new FakeCards(), new FakeWriter(), new FakeCodec(), new FakeAgents(), ensurer, new HandoverOptions(), new FakeOwner(null), pinger: () => pinger);

        var outcome = await poster.PostMentioningAsync(_agent, "guard:x", "the loop guard stopped this agent.", CancellationToken.None);

        Assert.Equal(HomeGcPostOutcome.Posted, outcome);
        var post = Assert.Single(pinger.Posts);
        Assert.Equal(HandoverHomeGc.IdFor(_agent), post.Gc);
        Assert.Equal("guard:x", post.Key);
        Assert.Equal(_agent, Assert.IsType<MentionPart>(post.Parts[0]).PrincipalId);
        Assert.Contains("loop guard stopped", Assert.IsType<TextPart>(post.Parts[1]).Value, StringComparison.Ordinal);
        Assert.Single(ensurer.Requests);
    }

    [Fact]
    public async Task A_mentioning_post_is_Nothing_without_a_pinger()
    {
        var (poster, writer, _, _) = Make(null);

        Assert.Equal(HomeGcPostOutcome.Nothing, await poster.PostMentioningAsync(_agent, "k", "text", CancellationToken.None));
        Assert.Empty(writer.Appended);
    }

    [Fact]
    public void The_home_gc_id_is_stable_per_agent_and_differs_between_agents()
    {
        Assert.Equal(HandoverHomeGc.IdFor(_agent), HandoverHomeGc.IdFor(_agent));
        Assert.NotEqual(HandoverHomeGc.IdFor(_agent), HandoverHomeGc.IdFor(Guid.NewGuid()));
    }

    [Fact]
    public async Task The_home_gc_is_made_once_with_the_agent_and_the_owner_as_members()
    {
        var owner = Guid.NewGuid();
        var (poster, _, _, ensurer) = Make(owner, Cards.Make("x", TaskState.Ready));

        await poster.PostPlanAsync(_agent, _at, CancellationToken.None);
        await poster.PostPlanAsync(_agent, _at.AddDays(1), CancellationToken.None);

        var request = Assert.Single(ensurer.Requests);
        Assert.Equal(HandoverHomeGc.IdFor(_agent), request.GcId);
        Assert.Equal("Charles: handover", request.Title);
        Assert.Equal([_agent, owner], request.Members);
        Assert.Equal(GcCreationRules.TypeKey, request.TypeKey);
    }

    [Fact]
    public async Task With_no_owner_the_agent_is_the_only_member()
    {
        var (poster, _, _, ensurer) = Make(null);

        await poster.PostPlanAsync(_agent, _at, CancellationToken.None);

        Assert.Equal([_agent], Assert.Single(ensurer.Requests).Members);
    }

    [Fact]
    public async Task Plan_key_is_the_agent_and_the_shift_start_instant()
    {
        var (poster, writer, _, _) = Make(null, Cards.Make("x", TaskState.Ready));

        await poster.PostPlanAsync(_agent, _at, CancellationToken.None);

        Assert.Equal($"plan:{_agent:D}:20261212170000", Assert.Single(writer.Appended).ClientMsgId);
    }

    [Fact]
    public async Task An_agent_with_no_open_card_still_gets_its_plan_in_the_home_gc()
    {
        var (poster, writer, codec, _) = Make();

        Assert.Equal(HandoverPostOutcome.Posted, await poster.PostPlanAsync(_agent, _at, CancellationToken.None));
        Assert.Equal(HandoverHomeGc.IdFor(_agent), Assert.Single(writer.Appended).GcId);
        Assert.Contains("Open cards: none.", Assert.Single(codec.Sealed).Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_refused_home_gc_posts_nothing_and_does_not_throw()
    {
        var (poster, writer, _, ensurer) = Make(null, Cards.Make("x", TaskState.Ready));
        ensurer.Throws = new GcCreateRefusedException("no");

        Assert.Equal(HandoverPostOutcome.Nothing, await poster.PostNoteAsync(_agent, Guid.NewGuid(), _at, WrapUpOutcome.Skipped, CancellationToken.None));
        Assert.Empty(writer.Appended);
    }

    [Fact]
    public async Task An_archived_or_missing_home_gc_posts_nothing()
    {
        var (poster, writer, _, _) = Make(null, Cards.Make("x", TaskState.Ready));
        writer.MissingGcs.Add(HandoverHomeGc.IdFor(_agent));

        Assert.Equal(HandoverPostOutcome.Nothing, await poster.PostPlanAsync(_agent, _at, CancellationToken.None));
    }
}
