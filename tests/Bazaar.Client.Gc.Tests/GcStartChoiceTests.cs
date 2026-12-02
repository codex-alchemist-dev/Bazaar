using Bazaar.Contracts.Wire;

namespace Bazaar.Client.Gc.Tests;

public sealed class GcStartChoiceTests
{
    private static readonly Guid _a = Guid.Parse("0196a6f0-0000-7000-8000-000000000301");
    private static readonly Guid _b = Guid.Parse("0196a6f0-0000-7000-8000-000000000302");
    private static readonly Guid _gone = Guid.Parse("0196a6f0-0000-7000-8000-000000000303");

    private static GcListReply Reply(Guid? defaultGc) => new(
        [new GcListItem(_a, "general", "general", 2, 5, null), new GcListItem(_b, string.Empty, "dm", 2, 3, null)],
        false,
        defaultGc);

    [Fact]
    public void The_server_default_opens_when_nothing_is_remembered()
    {
        Assert.Equal(_a, GcStartChoice.Pick(Reply(_a), null));
    }

    [Fact]
    public void A_remembered_gc_still_in_the_list_wins_over_the_default()
    {
        Assert.Equal(_b, GcStartChoice.Pick(Reply(_a), _b));
    }

    [Fact]
    public void A_remembered_gc_the_person_has_left_falls_back_to_the_default()
    {
        Assert.Equal(_a, GcStartChoice.Pick(Reply(_a), _gone));
    }

    [Fact]
    public void Nothing_to_open_when_the_server_names_no_default()
    {
        Assert.Null(GcStartChoice.Pick(Reply(null), null));
    }

    [Fact]
    public void The_start_up_choice_is_the_remembered_chat_and_makes_no_server_call()
    {
        var remembered = Guid.NewGuid();
        Assert.Equal(remembered, GcStartChoice.ChooseCached(remembered));
        Assert.Null(GcStartChoice.ChooseCached(null));
    }
}
