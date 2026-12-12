using Bazaar.RyuseiFuda.Kanban;

namespace Bazaar.Server.WorkLife.Handover.Tests;

public sealed class HandoverTextTests
{
    private static readonly DateTimeOffset _at = new(2026, 12, 12, 17, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Order_is_in_progress_review_ready_backlog_and_longest_updated_first()
    {
        var backlog = Cards.Make("b", TaskState.Backlog);
        var ready = Cards.Make("r", TaskState.Ready);
        var newer = Cards.Make("new", TaskState.InProgress, ageMinutes: 1);
        var older = Cards.Make("old", TaskState.InProgress, ageMinutes: 90);
        var review = Cards.Make("rev", TaskState.Review);

        var sorted = HandoverCardOrder.Sort([backlog, ready, newer, older, review]);

        Assert.Equal(["old", "new", "rev", "r", "b"], sorted.Select(c => c.Title));
    }

    [Fact]
    public void Note_lists_cards_blockers_inbox_next_step_and_the_not_done_line()
    {
        var a = Cards.Make("Fix login", TaskState.InProgress);
        var b = Cards.Make("Ship \"beta\"", TaskState.Ready, blockers: "Fix login");

        var text = HandoverText.Note("Charles", _at, HandoverCardOrder.Sort([a, b]), 3, 20);

        Assert.Contains("Handover note for Charles at 2026-12-12 17:00 UTC.", text);
        Assert.Contains($"- \"Fix login\" (In progress, card {a.Id:D})", text);
        Assert.Contains("- \"Ship 'beta'\" (Ready", text);
        Assert.Contains("\"Ship 'beta'\" waits on \"Fix login\"", text);
        Assert.Contains("3 item(s) still pending", text);
        Assert.Contains($"Next step: continue \"Fix login\" (In progress, card {a.Id:D}).", text);
        Assert.EndsWith(HandoverText.NotDoneLine, text);
    }

    [Fact]
    public void Plan_starts_with_the_first_card_and_says_start_for_a_card_not_yet_in_progress()
    {
        var ready = Cards.Make("Write docs", TaskState.Ready);

        var text = HandoverText.Plan("Charles", _at, [ready], 0, 20);

        Assert.Contains("Daily plan for Charles, shift start 2026-12-12 17:00 UTC.", text);
        Assert.Contains($"Start with: start \"Write docs\" (Ready, card {ready.Id:D}).", text);
    }

    [Fact]
    public void Cards_beyond_the_cap_are_counted_not_listed()
    {
        var cards = Enumerable.Range(0, 5).Select(i => Cards.Make($"c{i}", TaskState.Ready, ageMinutes: 10 - i)).ToList();

        var text = HandoverText.Plan("Charles", _at, HandoverCardOrder.Sort(cards), 0, 2);

        Assert.Contains("Open cards (5):", text);
        Assert.Contains("and 3 more.", text);
        Assert.DoesNotContain("\"c4\"", text);
    }

    [Fact]
    public void A_title_with_line_breaks_stays_on_one_line()
    {
        var text = HandoverText.Note("A", _at, [Cards.Make("one\ntwo", TaskState.Ready)], 0, 20);

        Assert.Contains("- \"one two\"", text);
    }

    [Fact]
    public void No_cards_reads_nothing_open()
    {
        Assert.Contains("Open cards: none.", HandoverText.Note("A", _at, [], 0, 20));
        Assert.Equal("nothing open.", HandoverText.Next([], "start"));
    }
}
