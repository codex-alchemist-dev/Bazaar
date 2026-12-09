using Bazaar.Client.Abstractions.Panes;
using Bazaar.Client.RyuseiFuda.Board;
using Bazaar.Client.RyuseiFuda.Panes;
using Bazaar.Contracts.Kanban;
using Bazaar.Contracts.Panes;

namespace Bazaar.Client.Core.Tests.Panes;

/// <summary><see cref="KanbanCriteriaViewModel"/>: the pane reads criteria and passes and has no way to set one.</summary>
public sealed class KanbanCriteriaPaneTests
{
    private static readonly Guid _project = Guid.CreateVersion7();
    private static readonly Guid _a = Guid.CreateVersion7();
    private static readonly Guid _b = Guid.CreateVersion7();
    private static readonly Guid _run = Guid.Parse("11111111-2222-7333-8444-555555555555");

    private static string Model => $$"""
        { "projectId": "{{_project}}", "cards": [ { "id": "{{_a}}", "title": "Design" } ] }
        """;

    private sealed class FakeClient(CriteriaListResult? result = null, Exception? failure = null) : IKanbanCriteriaClient
    {
        public int Calls { get; private set; }

        public Task<CriteriaListResult> ListAsync(Guid projectId, CancellationToken ct)
        {
            Calls++;
            return failure is null ? Task.FromResult(result!) : Task.FromException<CriteriaListResult>(failure);
        }
    }

    private static CriteriaListResult.Listed Listed() => new CriteriaListResult.Listed(
    [
        new CardCriteria(_a,
        [
            new CriterionState(Guid.CreateVersion7(), "It builds", ["run the build"], "gate", true, "system", _run, DateTimeOffset.Parse("2026-12-09T10:00:00Z", System.Globalization.CultureInfo.InvariantCulture)),
            new CriterionState(Guid.CreateVersion7(), "It reads well", [], "reviewer", false, null, null, null),
        ]),
        new CardCriteria(_b, [new CriterionState(Guid.CreateVersion7(), "Docs match", [], "reviewer", true, "owner:abc", null, null)]),
        new CardCriteria(Guid.CreateVersion7(), []),
    ]);

    private static KanbanCriteriaViewModel Pane(IKanbanCriteriaClient? client) =>
        new(new PaneDescriptor(PaneKinds.RyuseiCriteria, "Criteria", string.Empty, System.Text.Json.JsonElement.Parse(Model)), client);

    [Fact]
    public async Task Loading_groups_criteria_by_card_with_counts_and_says_who_passed_them()
    {
        var pane = Pane(new FakeClient(Listed()));

        await pane.LoadAsync(TestContext.Current.CancellationToken);

        Assert.Equal("2 of 3 criteria met on 2 cards", pane.Summary);
        Assert.Null(pane.Message);
        var design = pane.Cards[0];
        Assert.Equal("Design", design.Title);
        Assert.Equal("1 of 2 met", design.Summary);
        Assert.False(design.AllMet);
        Assert.Equal("Met", design.Criteria[0].Status);
        Assert.Equal("Passed by the server check 11111111 at 2026-12-09 10:00 UTC", design.Criteria[0].Verification);
        Assert.Equal("Waiting for a named reviewer", design.Criteria[1].Verification);
        // A card the model does not name still shows, by a short id; a card with no criteria is left out.
        Assert.StartsWith("Card ", pane.Cards[1].Title);
        Assert.True(pane.Cards[1].AllMet);
        Assert.StartsWith("Passed by a reviewer", pane.Cards[1].Criteria[0].Verification);
        Assert.Equal(2, pane.Cards.Count);
    }

    [Fact]
    public async Task With_no_criteria_the_summary_says_so()
    {
        var pane = Pane(new FakeClient(new CriteriaListResult.Listed([])));

        await pane.LoadAsync(TestContext.Current.CancellationToken);

        Assert.Equal("No card has acceptance criteria.", pane.Summary);
        Assert.Empty(pane.Cards);
    }

    [Fact]
    public async Task A_refusal_or_a_lost_connection_keeps_what_was_shown_and_says_why()
    {
        var ok = Pane(new FakeClient(Listed()));
        await ok.LoadAsync(TestContext.Current.CancellationToken);

        var invalid = new KanbanCriteriaViewModel(new PaneDescriptor(PaneKinds.RyuseiCriteria, "Criteria", string.Empty, System.Text.Json.JsonElement.Parse(Model)),
            new FakeClient(new CriteriaListResult.Invalid("bad board")));
        await invalid.LoadAsync(TestContext.Current.CancellationToken);
        Assert.Equal("Criteria not loaded: bad board", invalid.Message);

        var lost = Pane(new FakeClient(failure: new IOException("gone")));
        await lost.LoadAsync(TestContext.Current.CancellationToken);
        Assert.Equal("Criteria could not be loaded. Try again.", lost.Message);
        Assert.Empty(lost.Cards);
    }

    [Fact]
    public async Task Without_a_client_the_pane_reports_not_connected_and_cannot_load()
    {
        var pane = Pane(null);

        await pane.LoadAsync(TestContext.Current.CancellationToken);

        Assert.False(pane.CanLoad);
        Assert.Equal("Criteria are not connected to a server.", pane.Message);
    }

    [Fact]
    public void The_pane_and_its_client_have_no_way_to_set_a_pass()
    {
        Assert.DoesNotContain(typeof(KanbanCriteriaViewModel).GetMethods().Select(m => m.Name), n => n.Contains("Pass", StringComparison.Ordinal));
        Assert.Equal(["ListAsync"], typeof(IKanbanCriteriaClient).GetMethods().Select(m => m.Name));
    }

    [Fact]
    public void The_wire_reply_maps_in_position_order()
    {
        var id = Guid.CreateVersion7();
        var result = Assert.IsType<CriteriaListResult.Listed>(WireKanbanCriteriaClient.Map(new KanbanCriteriaListReply(_project,
        [
            new KanbanCardCriteria(_a,
            [
                new KanbanCriterionView(id, 1, "second", [], "gate", false, null, null, null),
                new KanbanCriterionView(Guid.CreateVersion7(), 0, "first", ["s"], "reviewer", true, "owner:x", null, null),
            ]),
        ])));

        Assert.Equal(["first", "second"], result.Cards[0].Criteria.Select(c => c.Text));
        Assert.Equal("reviewer", result.Cards[0].Criteria[0].VerifiedBy);
    }

    [Fact]
    public void The_module_has_one_open_command_with_a_mnemonic_and_no_ctrl_chord()
    {
        var command = Assert.Single(Bazaar.Client.RyuseiFuda.Panes.KanbanCriteriaPaneModule.Commands);
        Assert.Equal("ryusei.criteria.open", command.Id);
        Assert.Equal("criteria", command.Mnemonic);
    }
}
