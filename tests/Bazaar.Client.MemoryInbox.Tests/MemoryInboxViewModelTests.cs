using Bazaar.Client.Org;

namespace Bazaar.Client.MemoryInbox.Tests;

public sealed class MemoryInboxViewModelTests
{
    private sealed class Org : IOrgSnapshotSource
    {
        public Task<OrgSnapshot> GetSnapshotAsync(CancellationToken cancellationToken) =>
            Task.FromResult(new OrgSnapshot([], [new OrgAgentSummary(FakeInboxPort.FakeAgent, "Ada")], []));
    }

    private static readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_list_defaults_to_pending_and_a_filter_change_asks_the_server_again()
    {
        var port = new FakeInboxPort();
        port.Add("Merge two notes");
        port.Add("Old one", status: "rejected");
        var model = new MemoryInboxViewModel(port, new Org());

        await model.LoadAsync(_ct);
        Assert.Equal(["Merge two notes"], model.Items.Select(i => i.Title));

        await model.SetStatusFilterAsync("rejected", _ct);
        Assert.Equal(["Old one"], model.Items.Select(i => i.Title));
        await model.SetStatusFilterAsync("all", _ct);
        Assert.Equal(2, model.Items.Count);
        Assert.Contains("list agent= status=", port.Calls.Last());
        Assert.Equal("Ada", model.AgentName(FakeInboxPort.FakeAgent));
    }

    [Fact]
    public async Task An_empty_pending_list_says_nothing_waits_and_403_and_404_are_said_in_words()
    {
        var port = new FakeInboxPort();
        var model = new MemoryInboxViewModel(port);
        await model.LoadAsync(_ct);
        Assert.Contains("Nothing is waiting", model.ListNotice, StringComparison.Ordinal);

        port.ListStatus = InboxCallStatus.NotOwner;
        await model.LoadAsync(_ct);
        Assert.Equal(MemoryInboxViewModel.NotOwnerText, model.ListNotice);
        port.ListStatus = InboxCallStatus.NotServed;
        await model.LoadAsync(_ct);
        Assert.Equal(MemoryInboxViewModel.NotServedText, model.ListNotice);
    }

    [Fact]
    public async Task Selecting_shows_the_proposed_text_and_a_line_diff_against_the_current_note()
    {
        var port = new FakeInboxPort();
        var item = port.Add("Tighten", text: "a\nB\nc", current: "a\nb\nc");
        var model = new MemoryInboxViewModel(port);
        await model.LoadAsync(_ct);

        await model.SelectAsync(item, _ct);

        Assert.Equal("a\nB\nc", model.Detail!.ProposedText);
        Assert.Equal(" a|-b|+B| c", string.Join('|', model.Diff.Select(d => d.Mark + d.Text)));
    }

    [Fact]
    public void A_create_has_no_current_text_so_every_line_is_added_and_an_identical_note_has_no_change_marks()
    {
        Assert.All(MemoryInboxViewModel.Diff_(null, "x\ny"), d => Assert.Equal('+', d.Mark));
        Assert.All(MemoryInboxViewModel.Diff_("x\ny\n", "x\ny"), d => Assert.Equal(' ', d.Mark));
    }

    [Fact]
    public async Task Promote_sends_the_tier_once_reloads_and_keeps_the_decided_item_open()
    {
        var port = new FakeInboxPort();
        var item = port.Add("Tighten");
        var model = new MemoryInboxViewModel(port);
        await model.LoadAsync(_ct);
        await model.SelectAsync(item, _ct);
        Assert.True(model.CanDecide);

        await model.PromoteAsync("T3", _ct);

        Assert.Equal(["promote T3"], port.Calls.Where(c => c.StartsWith("promote", StringComparison.Ordinal)));
        Assert.Contains("is written to", model.ActionNotice, StringComparison.Ordinal);
        Assert.Equal("promoted", model.Selected!.Status);
        Assert.False(model.CanDecide);
        Assert.Empty(model.Items);

        await model.PromoteAsync("T2", _ct);
        Assert.Single(port.Calls, c => c.StartsWith("promote", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_bad_tier_is_never_sent()
    {
        var port = new FakeInboxPort();
        var item = port.Add("Tighten");
        var model = new MemoryInboxViewModel(port);
        await model.LoadAsync(_ct);
        await model.SelectAsync(item, _ct);
        await model.PromoteAsync("T4", _ct);
        Assert.DoesNotContain(port.Calls, c => c.StartsWith("promote", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_stale_answer_says_nothing_was_written_and_the_item_lists_as_stale()
    {
        var port = new FakeInboxPort { PromoteStatus = InboxCallStatus.Stale };
        var item = port.Add("Tighten");
        var model = new MemoryInboxViewModel(port);
        await model.LoadAsync(_ct);
        await model.SelectAsync(item, _ct);

        await model.PromoteAsync("T2", _ct);

        Assert.Contains("nothing was written", model.ActionNotice, StringComparison.Ordinal);
        Assert.Equal("stale", model.Selected!.Status);
        await model.SetStatusFilterAsync("stale", _ct);
        Assert.Single(model.Items);
    }

    [Fact]
    public async Task Reject_sends_the_typed_reason_and_a_decided_item_offers_no_decision()
    {
        var port = new FakeInboxPort();
        var item = port.Add("Tighten");
        var model = new MemoryInboxViewModel(port) { RejectReason = "  wrong claim " };
        await model.LoadAsync(_ct);
        await model.SelectAsync(item, _ct);
        model.RejectReason = "wrong claim";

        await model.RejectAsync(_ct);

        Assert.Contains("reject wrong claim", port.Calls);
        Assert.Contains("Nothing was written", model.ActionNotice, StringComparison.Ordinal);
        Assert.False(model.CanDecide);
    }

    [Fact]
    public async Task Erase_needs_an_agent_and_one_selector_and_sends_nothing_until_the_name_is_typed()
    {
        var port = new FakeInboxPort();
        var model = new MemoryInboxViewModel(port, new Org());
        await model.LoadAsync(_ct);
        model.OpenErase();

        model.PreviewErase();
        Assert.False(model.ErasePreviewing);
        Assert.Contains("Pick the agent", model.EraseNotice, StringComparison.Ordinal);

        model.SetEraseAgent(FakeInboxPort.FakeAgent);
        model.PreviewErase();
        Assert.Contains("at least one note path", model.EraseNotice, StringComparison.Ordinal);

        model.ErasePathsText = "agents/a/memory/semantic/x.md\n\n  agents/a/memory/lessons/y.md  ";
        model.PreviewErase();
        Assert.True(model.ErasePreviewing);
        Assert.Contains("2 note(s) of Ada", model.ErasePreviewText(), StringComparison.Ordinal);
        Assert.Contains("git history", model.ErasePreviewText(), StringComparison.Ordinal);

        // Not confirmed: the button is off and a press sends nothing.
        Assert.False(model.CanConfirmErase);
        await model.ConfirmEraseAsync(_ct);
        model.EraseConfirmText = "ada";
        Assert.False(model.CanConfirmErase);
        Assert.DoesNotContain("erase", port.Calls);

        model.EraseConfirmText = "Ada";
        Assert.True(model.CanConfirmErase);
        await model.ConfirmEraseAsync(_ct);

        Assert.Equal(["agents/a/memory/semantic/x.md", "agents/a/memory/lessons/y.md"], port.LastErase!.Paths);
        Assert.Contains("Erased 3 note(s) and removed 1 held item(s)", model.EraseNotice, StringComparison.Ordinal);
        Assert.Contains("01234567", model.EraseNotice, StringComparison.Ordinal);
        Assert.False(model.ErasePreviewing);
    }

    [Fact]
    public async Task Changing_the_order_after_the_preview_ends_the_preview()
    {
        var model = new MemoryInboxViewModel(new FakeInboxPort(), new Org());
        await model.LoadAsync(_ct);
        model.OpenErase();
        model.SetEraseAgent(FakeInboxPort.FakeAgent);
        model.SetEraseMode(EraseMode.All);
        model.PreviewErase();
        Assert.True(model.ErasePreviewing);
        Assert.Contains("every note in Ada's private memory", model.ErasePreviewText(), StringComparison.Ordinal);

        model.SetEraseMode(EraseMode.EpisodesBefore);
        Assert.False(model.ErasePreviewing);
        model.PreviewErase();
        Assert.Contains("yyyy-MM-dd", model.EraseNotice, StringComparison.Ordinal);
        model.EraseBeforeText = "2026-12-01";
        model.PreviewErase();
        Assert.Contains("older than 2026-12-01", model.ErasePreviewText(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(InboxCallStatus.Held, "legal hold")]
    [InlineData(InboxCallStatus.TooMany, "more notes than one order")]
    [InlineData(InboxCallStatus.BadRequest, "malformed or outside")]
    [InlineData(InboxCallStatus.CommitFailed, "commit failed")]
    public async Task A_refused_erase_says_so_and_changes_nothing(InboxCallStatus status, string words)
    {
        var port = new FakeInboxPort { EraseAnswer = new EraseOutcome(status, 0, 0, 0, null, "Detail from the server.") };
        var model = new MemoryInboxViewModel(port, new Org());
        await model.LoadAsync(_ct);
        model.OpenErase();
        model.SetEraseAgent(FakeInboxPort.FakeAgent);
        model.SetEraseMode(EraseMode.All);
        model.PreviewErase();
        model.EraseConfirmText = "Ada";

        await model.ConfirmEraseAsync(_ct);

        Assert.Contains(words, model.EraseNotice, StringComparison.OrdinalIgnoreCase);
        Assert.False(model.ErasePreviewing);
    }
}
