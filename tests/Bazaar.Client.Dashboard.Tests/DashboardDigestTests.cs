using Bazaar.Client.Abstractions.Panes;
using Bazaar.Contracts.Panes;

namespace Bazaar.Client.Dashboard.Tests;

/// <summary>The dashboard's sentences, queue order and counts (doc 101 section 1.1, "Sentences over metrics").</summary>
public class DashboardDigestTests
{
    private static string Relative(DateTimeOffset when, DateTimeOffset now) => (now - when).TotalHours >= 12 ? "yesterday" : "3 min";

    private static DashboardDigest Digest(string json) => DashboardDigest.From(Samples.Pane(json), Samples.Now, Relative);

    [Theory]
    [InlineData(WaitingKind.Approval, "the staging deploy", "Charles asks you to approve the staging deploy")]
    [InlineData(WaitingKind.Review, "the theme applier pull request", "Charles asks you to review the theme applier pull request")]
    [InlineData(WaitingKind.Decision, "the release codename", "Charles needs your decision on the release codename")]
    [InlineData(WaitingKind.Mention, "release planning", "Charles mentioned you in release planning")]
    [InlineData(WaitingKind.Card, "the Android push card", "Charles put the Android push card in Review for you")]
    [InlineData(WaitingKind.Account, "the forum", "Charles needs you to create an account on the forum")]
    [InlineData(WaitingKind.Ward, "a loop-guard trip", "Charles is in the Psych Ward after a loop-guard trip")]
    public void An_item_with_an_actor_reads_actor_verb_object(WaitingKind kind, string subject, string sentence)
    {
        var item = new WaitingItem(kind, subject, "Charles", 3, true);

        Assert.Equal(sentence, item.Sentence);
        Assert.Equal(sentence["Charles ".Length..], item.Predicate);
    }

    [Fact]
    public void The_model_text_replaces_the_built_predicate()
    {
        var item = new WaitingItem(WaitingKind.Other, string.Empty, "Mira", Text: "wants a word about the roadmap");

        Assert.Equal("Mira wants a word about the roadmap", item.Sentence);
    }

    [Theory]
    [InlineData(WaitingKind.Approval, 1, "1 approval is waiting for your answer")]
    [InlineData(WaitingKind.Approval, 3, "3 approvals are waiting for your answer")]
    [InlineData(WaitingKind.Card, 2, "2 cards are waiting in Review")]
    [InlineData(WaitingKind.Ward, 1, "1 agent is in the Psych Ward")]
    [InlineData(WaitingKind.Mention, 2, "You have 2 unread mentions")]
    public void A_count_with_no_actor_is_a_whole_sentence(WaitingKind kind, int count, string sentence)
    {
        Assert.Equal(sentence, new WaitingItem(kind, "label", Count: count, IsCount: true).Sentence);
    }

    [Fact]
    public void Each_kind_takes_the_key_of_an_existing_command_or_none()
    {
        Assert.Equal("pulls", new WaitingItem(WaitingKind.Review, "x").Keys);
        Assert.Equal("kanban", new WaitingItem(WaitingKind.Card, "x").Keys);
        Assert.Equal("council", new WaitingItem(WaitingKind.Decision, "x").Keys);
        Assert.Equal("unread", new WaitingItem(WaitingKind.Mention, "x").Keys);
        Assert.Null(new WaitingItem(WaitingKind.Approval, "x").Keys);
        Assert.Equal("approve", new WaitingItem(WaitingKind.Approval, "x", KeysOverride: "approve").Keys);
        Assert.Equal(PaneKinds.PullRequests, new WaitingItem(WaitingKind.Review, "x").PaneKind);
        Assert.Equal(PaneKinds.Kanban, new WaitingItem(WaitingKind.Card, "x").PaneKind);
        Assert.Equal(PaneKinds.Council, new WaitingItem(WaitingKind.Decision, "x").PaneKind);
        Assert.Null(new WaitingItem(WaitingKind.Mention, "x").PaneKind);
    }

    [Fact]
    public void The_queue_puts_urgent_first_then_blocking_kinds_then_the_longest_waiting()
    {
        var digest = Digest(Samples.Full);

        // Approval and decision block work; of those the decision (07:00) has waited longer than the approval (08:48). Then the card
        // (yesterday) and the review; the mention is last.
        Assert.Equal(["Grace", "Charles", "Alan", "Ada", "Linus Pauling"], digest.Queue.Select(i => i.Actor));
        Assert.Equal(5, digest.QueueCount);

        var urgent = WaitingItem.Order([new WaitingItem(WaitingKind.Approval, "a"), new WaitingItem(WaitingKind.Mention, "m", Urgent: true)]);
        Assert.Equal(WaitingKind.Mention, urgent[0].Kind);
    }

    [Fact]
    public void Without_a_waiting_list_the_queue_is_built_from_the_awaiting_you_counts_and_mentions()
    {
        var digest = Digest("{\"sections\":" + Samples.ServerSections + "}");

        Assert.Equal(
            ["2 approvals are waiting for your answer", "1 card is waiting in Review", "1 agent is in the Psych Ward", "You have 2 unread mentions"],
            digest.Queue.Select(i => i.Sentence));
        // The zero account requests are left out; the count is the sum of what waits.
        Assert.Equal(6, digest.QueueCount);
        Assert.DoesNotContain(digest.Sections, s => s.Title == DashboardDigest.AwaitingYouTitle);
    }

    [Fact]
    public void The_calm_sections_follow_in_order_as_sentences_with_small_figures()
    {
        var digest = Digest(Samples.Full);

        Assert.Equal(["While you were away", "Agents and board", "Build health", "Usage"], digest.Sections.Select(s => s.Title));
        var away = digest.Sections[0];
        Assert.Equal(["37 unread"], away.Figures);
        Assert.Equal("37 unread messages in 4 chats.", away.Sentences.Single().Text);
        Assert.Equal(["Mira Okafor", "Ada"], away.Lines.Select(l => l.Actor));

        var agents = digest.Sections[1];
        Assert.Equal(["2 ready", "3 in progress", "2 in review"], agents.Figures);
        Assert.Equal(
            [
                "3 agents are on shift and 1 is resting.",
                "1 agent is wrapping up and 1 is on vacation.",
                "4 cards were finished since you were last here.",
                "The loop guard tripped once since you were last here.",
                "The last planning round was yesterday.",
                "No handover note has been written yet.",
            ],
            agents.Sentences.Select(s => s.Text));

        var health = digest.Sections[2];
        Assert.Equal(HealthState.Warning, health.Health);
        Assert.Equal("Warning", health.HealthWord);
        Assert.Equal("1 of 5 projects has alerts, and 92% of 48 builds passed.", health.Sentences.Single().Text);

        var usage = digest.Sections[3];
        Assert.Equal("412 calls and 1,240,000 tokens so far today, an estimated $3.18.", usage.Sentences[0].Text);
        Assert.Equal(["412", "1,240,000", "$3.18"], usage.Sentences[0].Pieces.Where(p => p.IsMachineValue).Select(p => p.Text));
        Assert.Equal("1 lane is near its limit.", usage.Sentences[1].Text);
    }

    [Theory]
    [InlineData(0, 0, "no builds recorded", HealthState.NoData, "No projects are tracked yet.")]
    [InlineData(3, 0, "no builds recorded", HealthState.NoData, "No builds ran in the health window across 3 projects.")]
    [InlineData(1, 10, "100%", HealthState.Healthy, "100% of 10 builds passed in the health window across 1 project.")]
    public void Build_health_says_its_state_in_a_word_and_a_sentence(int projects, int builds, string rate, HealthState state, string sentence)
    {
        var json = $$"""{"sections":[{"title":"Build health","items":[{"label":"Projects tracked","value":"{{projects}}"},{"label":"Projects with alerts","value":"0"},{"label":"Builds in window","value":"{{builds}}"},{"label":"Build pass rate","value":"{{rate}}"}]}]}""";

        var health = Digest(json).Sections.Single();

        Assert.Equal(state, health.Health);
        Assert.Equal(sentence, health.Sentences.Single().Text);
    }

    [Theory]
    [InlineData("unknown", "3 calls and 900 tokens so far today, at a cost not yet known.")]
    [InlineData("$1.20 est. (partial)", "3 calls and 900 tokens so far today, at least $1.20.")]
    public void Usage_cost_reads_as_words_around_the_figure(string cost, string sentence)
    {
        var json = $$"""{"sections":[{"title":"Usage today","items":[{"label":"Calls today","value":"3"},{"label":"Tokens today","value":"900"},{"label":"Estimated cost today","value":"{{cost}}"}]}]}""";

        Assert.Equal(sentence, Digest(json).Sections.Single().Sentences.Single().Text);
    }

    [Fact]
    public void Caught_up_chats_and_no_calls_read_as_calm_sentences()
    {
        var json = """{"sections":[{"title":"Unread and mentions","items":[{"label":"Unread GCs","value":"0"},{"label":"Unread messages","value":"0"},{"label":"Unread mentions","value":"0"}]},{"title":"Usage today","items":[{"label":"Calls today","value":"0"},{"label":"Tokens today","value":"0"},{"label":"Lanes near limit","value":"0"}]}]}""";

        var digest = Digest(json);

        Assert.Empty(digest.Queue);
        Assert.Equal("You are caught up on every chat.", digest.Sections[0].Sentences.Single().Text);
        Assert.Empty(digest.Sections[0].Figures);
        Assert.Equal(["No model calls yet today.", "No lane is near its limit."], digest.Sections[1].Sentences.Select(s => s.Text));
    }

    [Theory]
    [InlineData(WaitingKind.Approval, "the staging deploy", "The staging deploy needs your approval")]
    [InlineData(WaitingKind.Mention, "release planning", "You were mentioned in release planning")]
    public void A_listed_item_with_no_actor_reads_from_its_subject(WaitingKind kind, string subject, string sentence)
    {
        Assert.Equal(sentence, new WaitingItem(kind, subject).Sentence);
        Assert.Equal("Staging needs a yes", new WaitingItem(kind, subject, Text: "Staging needs a yes").Sentence);
    }

    [Fact]
    public void A_listed_queue_keeps_the_counts_of_kinds_it_does_not_hold()
    {
        var json = "{\"sections\":" + Samples.ServerSections + ""","waiting":[{"kind":"approval","actor":"Charles","hue":3,"subject":"the staging deploy"}]}""";

        var queue = Digest(json).Queue;

        // The listed approval replaces the approval count; the card, ward and mention counts stay.
        Assert.Equal(
            ["Charles asks you to approve the staging deploy", "1 card is waiting in Review", "1 agent is in the Psych Ward", "You have 2 unread mentions"],
            queue.Select(i => i.Sentence));
    }

    [Theory]
    [InlineData("""[{"label":"Unread GCs","value":"3"}]""", "3 chats have unread messages.")]
    [InlineData("""[{"label":"Unread messages","value":"12"}]""", "12 unread messages.")]
    [InlineData("""[{"label":"Unread GCs","value":"0"},{"label":"Unread messages","value":"0"}]""", "You are caught up on every chat.")]
    public void Caught_up_needs_every_unread_count_to_be_zero(string items, string sentence)
    {
        var json = "{\"sections\":[{\"title\":\"Unread and mentions\",\"items\":" + items + "}]}";

        Assert.Equal(sentence, Digest(json).Sections.Single().Sentences.Single().Text);
    }

    [Fact]
    public void Every_work_loop_figure_finds_a_sentence()
    {
        var json = """{"sections":[{"title":"Work loop","items":[{"label":"On shift","value":"2"},{"label":"Off shift","value":"3"},{"label":"Resume wakes since last seen","value":"2"},{"label":"Planning rounds since last seen","value":"1"},{"label":"Last planning round","value":"never"},{"label":"Last handover note","value":"2026-12-13 08:57 UTC"}]}]}""";

        Assert.Equal(
            [
                "2 agents are on shift.",
                "3 agents are off shift.",
                "2 agents were woken to resume work since you were last here.",
                "1 planning round ran since you were last here.",
                "No planning round has run yet.",
                "The last handover note was written 3 min ago.",
            ],
            Digest(json).Sections.Single().Sentences.Select(s => s.Text));
    }

    [Fact]
    public void A_section_the_client_does_not_know_keeps_its_figures()
    {
        var digest = Digest("""{"sections":[{"title":"Observatory","items":[{"label":"Probes","value":"7"}]}]}""");

        var other = digest.Sections.Single();
        Assert.Equal("Observatory", other.Title);
        Assert.Equal(new DashboardItem("Probes", "7"), other.Rows!.Single());
    }

    [Fact]
    public void An_empty_model_is_an_empty_digest()
    {
        Assert.True(Digest(Samples.Empty).IsEmpty);
    }

    [Fact]
    public void The_model_reads_the_optional_lists()
    {
        var pane = Samples.Pane(Samples.Full);

        Assert.Equal(5, pane.Waiting!.Count);
        var approval = pane.Waiting.Single(i => i.Kind == WaitingKind.Approval);
        Assert.Equal(("Charles", 3, true), (approval.Actor, approval.Hue, approval.IsAgent));
        Assert.Equal(Samples.At("2026-12-13T08:48:00Z"), approval.At);
        Assert.Equal(2, pane.Away!.Count);
        Assert.Equal(3, pane.Agents!.Count);
        Assert.Null(Samples.Pane(Samples.Empty).Waiting);
    }

    [Theory]
    [InlineData("""{"sections":[],"waiting":{}}""")]
    [InlineData("""{"sections":[],"waiting":[{"kind":"approval"}]}""")]
    [InlineData("""{"sections":[],"waiting":[{"kind":"approval","subject":"x","at":"soon"}]}""")]
    [InlineData("""{"sections":[],"agents":[{"actor":"A"}]}""")]
    public void A_malformed_list_is_a_pane_model_error(string json)
    {
        Assert.Throws<PaneModelException>(() => Samples.Pane(json));
    }

    [Fact]
    public void Open_reports_the_item_and_asks_the_opener()
    {
        WaitingItem? opened = null;
        WaitingItem? seen = null;
        var pane = Samples.Pane(Samples.Full, item => { opened = item; return true; });
        pane.Opened += (_, item) => seen = item;
        var item = pane.Waiting![0];

        Assert.True(pane.Open(item));
        Assert.Same(item, opened);
        Assert.Same(item, seen);
        Assert.False(Samples.Pane(Samples.Full).Open(item));
    }
}
