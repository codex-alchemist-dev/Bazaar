using Bazaar.Contracts.Gc;
using Bazaar.RyuseiFuda.Kanban;

namespace Bazaar.Server.WorkLife.Handover.Tests;

public sealed class HandoverPosterTests
{
    private static readonly Guid _agent = Guid.Parse("00000000-0000-0000-0000-00000000beef");
    private static readonly DateTimeOffset _at = new(2026, 12, 12, 17, 0, 0, TimeSpan.Zero);

    private static (GcHandoverPoster Poster, FakeWriter Writer, FakeCodec Codec) Make(HandoverOptions? options = null, params HandoverCard[] cards)
    {
        var writer = new FakeWriter();
        var codec = new FakeCodec();
        return (new GcHandoverPoster(new FakeCards(cards), writer, codec, new FakeAgents(), options ?? new HandoverOptions()), writer, codec);
    }

    [Fact]
    public async Task Note_goes_to_the_origin_gc_of_the_first_card_as_a_system_message_sealed_under_the_agent()
    {
        var (poster, writer, codec) = Make(null, Cards.Make("later", TaskState.Ready, Cards.Gc2), Cards.Make("now", TaskState.InProgress, Cards.Gc1));
        var episode = Guid.NewGuid();

        var outcome = await poster.PostNoteAsync(_agent, episode, _at, CancellationToken.None);

        Assert.Equal(HandoverPostOutcome.Posted, outcome);
        var request = Assert.Single(writer.Appended);
        Assert.Equal(Cards.Gc1, request.GcId);
        Assert.Equal(GcEventKinds.Message, request.Kind);
        Assert.Equal(AuthorKind.System, request.AuthorKind);
        Assert.Equal(Guid.Empty, request.AuthorId);
        Assert.Equal(SourceTrust.System, request.SourceTrust);
        Assert.Equal($"handover:{_agent:D}:{episode:D}", request.ClientMsgId);
        Assert.Equal(_agent, Assert.Single(codec.Sealed).Author);
    }

    [Fact]
    public async Task Plan_key_is_the_agent_and_the_shift_start_instant()
    {
        var (poster, writer, _) = Make(null, Cards.Make("x", TaskState.Ready));

        await poster.PostPlanAsync(_agent, _at, CancellationToken.None);

        Assert.Equal($"plan:{_agent:D}:20261212170000", Assert.Single(writer.Appended).ClientMsgId);
    }

    [Fact]
    public async Task No_open_card_posts_nothing()
    {
        var (poster, writer, _) = Make();

        Assert.Equal(HandoverPostOutcome.Nothing, await poster.PostPlanAsync(_agent, _at, CancellationToken.None));
        Assert.Empty(writer.Appended);
    }

    [Fact]
    public async Task A_missing_origin_gc_falls_back_to_the_configured_one()
    {
        var fallback = Guid.NewGuid();
        var (poster, writer, _) = Make(new HandoverOptions { FallbackGcId = fallback }, Cards.Make("x", TaskState.Ready, Cards.Gc1));
        writer.MissingGcs.Add(Cards.Gc1);

        Assert.Equal(HandoverPostOutcome.Posted, await poster.PostPlanAsync(_agent, _at, CancellationToken.None));
        Assert.Equal(fallback, Assert.Single(writer.Appended).GcId);
    }

    [Fact]
    public async Task A_missing_origin_gc_with_no_fallback_posts_nothing_and_does_not_throw()
    {
        var (poster, writer, _) = Make(null, Cards.Make("x", TaskState.Ready, Cards.Gc1));
        writer.MissingGcs.Add(Cards.Gc1);

        Assert.Equal(HandoverPostOutcome.Nothing, await poster.PostNoteAsync(_agent, Guid.NewGuid(), _at, CancellationToken.None));
    }
}
