using Bazaar.Client.Terminal;
using Xunit;

namespace Bazaar.Client.Terminal.Tests;

public sealed class MentionParserTests
{
    private static readonly Guid _charles = Guid.Parse("00000000-0000-7000-8000-000000000002");
    private static readonly Guid _chris = Guid.Parse("00000000-0000-7000-8000-000000000004");

    private static readonly Dictionary<Guid, Speaker> _members = new()
    {
        [_charles] = new Speaker("Charles", true),
        [_chris] = new Speaker("Chris", false),
    };

    [Fact]
    public void A_whole_word_mention_matches_ignoring_case()
    {
        Assert.Equal([_charles], MentionParser.Parse("hi @charles, ready?", _members));
    }

    [Fact]
    public void A_prefix_of_a_longer_name_does_not_match()
    {
        Assert.Empty(MentionParser.Parse("hi @Charlesworth", _members));
    }

    [Fact]
    public void Several_names_and_repeats_give_each_id_once()
    {
        var ids = MentionParser.Parse("@Chris @Charles @Charles", _members);
        Assert.Equal(2, ids.Count);
    }

    [Fact]
    public void No_at_sign_means_no_mention()
    {
        Assert.Empty(MentionParser.Parse("Charles hello", _members));
    }
}
