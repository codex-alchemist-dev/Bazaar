using Bazaar.Client.Chat;
using Bazaar.Client.Chat.Abstractions;
using Bazaar.Contracts.Wire;

namespace Bazaar.Client.Chat.Tests;

/// <summary>Mention spans, suggestions and transcript runs (docs/design/01 "Mentions"); pure, no wire.</summary>
public class ChatMentionsTests
{
    private static readonly Guid _claude = Guid.Parse("0196a6f0-0000-7000-8000-00000000c1a0");
    private static readonly Guid _claudette = Guid.Parse("0196a6f0-0000-7000-8000-00000000c1a1");
    private static readonly Guid _dom = Guid.Parse("0196a6f0-0000-7000-8000-00000000d0d0");
    private static readonly Guid _reviewer = Guid.Parse("0196a6f0-0000-7000-8000-00000000e000");

    private static IReadOnlyList<KeyValuePair<Guid, ChatMember>> Members()
    {
        var roster = new ChatRosterDictionary();
        roster.Replace(
        [
            new GcMemberItem(_claude, "Claude", "agent", "member"),
            new GcMemberItem(_claudette, "Claudette", "agent", "member"),
            new GcMemberItem(_dom, "Dom-tron", "human", "member"),
            new GcMemberItem(_reviewer, "Code Reviewer", "agent", "member"),
            new GcMemberItem(Guid.NewGuid(), null, "agent", "member"),
        ]);
        return roster.Members();
    }

    [Fact]
    public void A_typed_name_becomes_a_span_over_exactly_the_mention()
    {
        var spans = ChatMentions.Compose("@Claude do X", Members());

        var span = Assert.Single(spans);
        Assert.Equal((0, 7, _claude), (span.Start, span.Length, span.PrincipalId));
    }

    [Fact]
    public void The_longest_name_wins_and_a_longer_word_is_not_a_shorter_mention()
    {
        var both = ChatMentions.Compose("@Claudette and @Claude", Members());
        Assert.Equal([_claudette, _claude], both.Select(s => s.PrincipalId));

        // "@Claudex" continues the word, so it names nobody.
        Assert.Empty(ChatMentions.Compose("@Claudex hi", Members()));
    }

    [Fact]
    public void A_name_with_a_space_and_a_name_with_a_dash_both_match_without_regard_to_case()
    {
        var spans = ChatMentions.Compose("ping @code reviewer, and (@DOM-TRON)", Members());

        Assert.Equal([_reviewer, _dom], spans.Select(s => s.PrincipalId));
        Assert.Equal("@code reviewer", "ping @code reviewer, and (@DOM-TRON)".Substring(spans[0].Start, spans[0].Length));
    }

    [Fact]
    public void An_at_inside_a_word_such_as_an_email_address_is_not_a_mention()
    {
        Assert.Empty(ChatMentions.Compose("write to me@Claude.example", Members()));
    }

    [Fact]
    public void Offsets_count_utf16_units_so_an_emoji_before_the_mention_counts_as_two()
    {
        const string Text = "\U0001F600 @Claude";
        var span = Assert.Single(ChatMentions.Compose(Text, Members()));

        Assert.Equal(3, span.Start);
        Assert.Equal("@Claude", Text.Substring(span.Start, span.Length));
    }

    [Fact]
    public void An_empty_roster_composes_nothing()
    {
        Assert.Empty(ChatMentions.Compose("@Claude", []));
    }

    [Fact]
    public void Typing_an_at_offers_everyone_named_and_a_prefix_narrows_it()
    {
        var all = ChatMentions.Suggest("hey @", Members());
        Assert.Equal(4, all.Matches.Count);
        Assert.Equal(4, all.Start);

        var narrowed = ChatMentions.Suggest("hey @cla", Members());
        Assert.Equal(["Claude", "Claudette"], narrowed.Matches.Select(m => m.Name));
        Assert.All(narrowed.Matches, m => Assert.True(m.IsAgent));
    }

    [Fact]
    public void Nothing_is_offered_when_no_mention_is_being_typed()
    {
        Assert.Empty(ChatMentions.Suggest("no mention here", Members()).Matches);
        Assert.Empty(ChatMentions.Suggest("me@cla", Members()).Matches);
        Assert.Empty(ChatMentions.Suggest("@zzz", Members()).Matches);
        Assert.Empty(ChatMentions.Suggest("@Claude hello", Members()).Matches);
    }

    [Fact]
    public void Accepting_a_suggestion_replaces_the_token_with_the_name_and_a_space()
    {
        var (start, matches) = ChatMentions.Suggest("hey @cla", Members());

        Assert.Equal("hey @Claude ", ChatMentions.Accept("hey @cla", start, matches[0]));
    }

    [Fact]
    public void A_posted_message_splits_into_plain_and_mention_runs_for_the_recorded_names()
    {
        var runs = ChatMentions.Segments("ping @Claude, then @Dom-tron: ok", ["Claude", "Dom-tron"]);

        Assert.Equal(["ping ", "@Claude", ", then ", "@Dom-tron", ": ok"], runs.Select(r => r.Text));
        Assert.Equal([false, true, false, true, false], runs.Select(r => r.IsMention));
    }

    [Fact]
    public void Text_that_names_nobody_recorded_stays_one_plain_run()
    {
        var runs = ChatMentions.Segments("@Someone else", ["Claude"]);

        Assert.Equal(new ChatTextSegment("@Someone else", false), Assert.Single(runs));
    }

    [Fact]
    public void The_timeline_marks_a_recorded_mention_in_the_line_it_builds()
    {
        var roster = new ChatRosterDictionary();
        roster.Replace([new GcMemberItem(_claude, "Claude", "agent", "member")]);
        var timeline = new ChatTimeline(roster, "me", TimeZoneInfo.Utc);
        var gc = Guid.NewGuid();
        timeline.Apply(new WireGcMessage(gc, 1, 1, Guid.NewGuid(), _dom, "@Claude look", DateTimeOffset.UnixEpoch, false, [_claude], null));

        var line = Assert.Single(timeline.Lines());
        Assert.Equal(["@Claude", " look"], line.Segments.Select(r => r.Text));
        Assert.True(line.Segments[0].IsMention);
        // Two builds of the same message compare equal, so a refresh does not look like an edit.
        Assert.Equal(line, Assert.Single(timeline.Lines()));
    }
}
