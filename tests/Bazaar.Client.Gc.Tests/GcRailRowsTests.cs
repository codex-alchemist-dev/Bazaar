using System.Globalization;

namespace Bazaar.Client.Gc.Tests;

/// <summary>What a rail row says, without a view (doc 100 section 4, Rail; doc 101 section 1.1).</summary>
public sealed class GcRailRowsTests
{
    private static readonly DateTimeOffset _now = RailFixture.Now;

    private static GcListItemViewModel Row(
        bool dm = false,
        int members = 3,
        int? unread = null,
        DateTimeOffset? last = null,
        GcLastMessage? message = null,
        bool pinned = false,
        int mentions = 0,
        string title = "general",
        GcAgentState? state = null) =>
        new(Guid.NewGuid(), title, dm ? "dm" : "general", dm, dm ? "DM" : "group", members, unread, last, false)
        {
            LastMessage = message,
            IsPinned = pinned,
            MentionCount = mentions,
            AgentState = state,
        };

    [Fact]
    public void The_preview_is_the_last_message_as_name_colon_text_on_one_line()
    {
        var row = Row(last: _now, message: new GcLastMessage("Charles", "Staging is green.\n\nShip   it?"));

        Assert.Equal("Charles: Staging is green. Ship it?", GcRailRows.Preview(row));
    }

    [Fact]
    public void Without_a_last_message_the_preview_falls_back_to_what_the_server_sent()
    {
        Assert.Equal(GcRailRows.NoMessagesYet, GcRailRows.Preview(Row(last: null)));
        Assert.Equal("3 members", GcRailRows.Preview(Row(last: _now)));
        Assert.Equal("1 member", GcRailRows.Preview(Row(members: 1, last: _now)));
        Assert.Null(GcRailRows.Preview(Row(dm: true, members: 2, last: _now)));
    }

    [Fact]
    public void A_preview_with_no_author_is_the_text_alone()
    {
        Assert.Equal("Build finished", GcRailRows.Preview(Row(last: _now, message: new GcLastMessage(" ", "Build finished"))));
    }

    [Theory]
    [InlineData(null, 0, GcUnreadPill.None)]
    [InlineData(0, 0, GcUnreadPill.None)]
    [InlineData(3, 0, GcUnreadPill.Plain)]
    [InlineData(3, 1, GcUnreadPill.Mention)]
    [InlineData(null, 2, GcUnreadPill.Mention)]
    public void Mentions_take_the_accent_pill_and_other_unread_the_neutral_one(int? unread, int mentions, GcUnreadPill expected)
    {
        Assert.Equal(expected, GcRailRows.Pill(Row(unread: unread, mentions: mentions)));
    }

    [Fact]
    public void The_pill_count_is_capped_and_never_below_the_mentions()
    {
        Assert.Equal(string.Empty, GcRailRows.PillText(Row(unread: 0)));
        Assert.Equal("7", GcRailRows.PillText(Row(unread: 7)));
        Assert.Equal("99", GcRailRows.PillText(Row(unread: 99)));
        Assert.Equal("99+", GcRailRows.PillText(Row(unread: 128)));
        Assert.Equal("2", GcRailRows.PillText(Row(unread: null, mentions: 2)));
    }

    [Fact]
    public void Agent_states_read_as_sentence_case_words()
    {
        Assert.Equal("Working", GcRailRows.StateName(GcAgentState.Working));
        Assert.Equal("Idle", GcRailRows.StateName(GcAgentState.Idle));
        Assert.Equal("Waiting on you", GcRailRows.StateName(GcAgentState.WaitingOnYou));
    }

    [Fact]
    public void Sections_are_pinned_then_direct_messages_then_groups_and_only_when_non_empty()
    {
        var sections = GcRailRows.Sections(RailFixture.Rows());

        Assert.Equal([GcRailSectionKind.Pinned, GcRailSectionKind.DirectMessages, GcRailSectionKind.Groups], sections.Select(s => s.Kind));
        Assert.Equal(["Pinned", "Direct messages", "Groups"], sections.Select(s => s.Label));
        Assert.Equal([RailFixture.Launch], sections[0].Items.Select(i => i.GcId));
        Assert.All(sections[1].Items, i => Assert.True(i.IsDirectMessage));
        Assert.All(sections[2].Items, i => Assert.False(i.IsDirectMessage));

        var groupsOnly = GcRailRows.Sections([Row(last: _now)]);
        Assert.Equal([GcRailSectionKind.Groups], groupsOnly.Select(s => s.Kind));
        Assert.Empty(GcRailRows.Sections([]));
    }

    [Fact]
    public void Inside_a_section_the_latest_activity_comes_first_and_silent_chats_last_with_ties_kept_in_order()
    {
        var silent = Row(title: "silent", last: null);
        var old = Row(title: "old", last: _now.AddDays(-2));
        var tieA = Row(title: "tie a", last: _now.AddMinutes(-5));
        var tieB = Row(title: "tie b", last: _now.AddMinutes(-5));
        var latest = Row(title: "latest", last: _now.AddMinutes(-1));

        var groups = GcRailRows.Sections([silent, old, tieA, tieB, latest]).Single();

        Assert.Equal(["latest", "tie a", "tie b", "old", "silent"], groups.Items.Select(i => i.Title));
    }

    [Fact]
    public void A_row_describes_itself_in_words_with_a_relative_time()
    {
        var rows = RailFixture.Rows();
        var charles = rows.Single(r => r.GcId == RailFixture.Charles);
        var juno = rows.Single(r => r.GcId == RailFixture.Juno);
        var ops = rows.Single(r => r.GcId == RailFixture.Ops);

        Assert.Equal("Charles, Waiting on you, 2 unread, mentions you, 3 min", GcListView.Describe(charles, _now));
        Assert.Equal("Juno, Idle, yesterday", GcListView.Describe(juno, _now));
        Assert.Equal("Ops alerts, 99+ unread, 41 min", GcListView.Describe(ops, _now));
        Assert.DoesNotContain(" · ", GcListView.Describe(charles, _now), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(GcAgentState.Working, "color.health.healthy.background")]
    [InlineData(GcAgentState.WaitingOnYou, "color.health.degraded.background")]
    [InlineData(GcAgentState.Idle, "color.text.muted")]
    public void Each_agent_state_has_its_own_dot_colour_token(GcAgentState state, string token)
    {
        Assert.Equal(token, GcListView.StateToken(state));
    }

    [Fact]
    public void A_dm_peer_takes_the_one_member_hue_of_their_id()
    {
        var id = Guid.Parse("0196a6f0-0000-7000-8000-000000000599", CultureInfo.InvariantCulture);
        var peer = new GcRailMember(id, "Charles", true);

        Assert.Equal(Bazaar.Client.Abstractions.MemberHue.IndexOf(id), peer.HueIndex);
        Assert.InRange(peer.HueIndex, 0, 11);
    }
}
