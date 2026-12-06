using Bazaar.Client.Abstractions.Panes;
using Bazaar.Client.Panes.Abstractions;
using Bazaar.Client.RyuseiFuda.Board;
using Bazaar.Client.RyuseiFuda.Panes;
using Bazaar.Contracts.Panes;

namespace Bazaar.Client.Core.Tests.Panes;

/// <summary><see cref="KanbanBoardCommandsViewModel"/>: the pane shows the server's answer and never changes the board itself.</summary>
public sealed class KanbanBoardCommandsPaneTests
{
    private static readonly Guid _project = Guid.CreateVersion7();
    private static readonly Guid _a = Guid.CreateVersion7();
    private static readonly Guid _b = Guid.CreateVersion7();

    private static string Model => $$"""
        { "projectId": "{{_project}}", "cards": [ { "id": "{{_a}}", "title": "Design" }, { "id": "{{_b}}", "title": "Build" }, { "id": "bad", "title": "Skipped" } ] }
        """;

    private sealed class FakeClient : IKanbanBoardCommandClient
    {
        public List<string> Calls { get; } = [];
        public CreateBoardResult Create { get; set; } = new CreateBoardResult.Applied(Guid.CreateVersion7());
        public PinCardResult Pin { get; set; } = new PinCardResult.Created(Guid.CreateVersion7());
        public EdgeResult Edge { get; set; } = new EdgeResult.Added();
        public Exception? Failure { get; set; }

        public Task<CreateBoardResult> CreateBoardAsync(string name, Guid? projectId, CancellationToken ct)
        {
            Calls.Add($"create:{name}:{projectId}");
            return Failure is null ? Task.FromResult(Create) : Task.FromException<CreateBoardResult>(Failure);
        }

        public Task<PinCardResult> PinCardAsync(Guid projectId, Guid gcId, Guid messageId, string title, CancellationToken ct)
        {
            Calls.Add($"pin:{title}");
            return Failure is null ? Task.FromResult(Pin) : Task.FromException<PinCardResult>(Failure);
        }

        public Task<EdgeResult> AddEdgeAsync(Guid projectId, Guid blockerId, Guid blockedId, CancellationToken ct)
        {
            Calls.Add($"add:{blockerId}:{blockedId}");
            return Failure is null ? Task.FromResult(Edge) : Task.FromException<EdgeResult>(Failure);
        }

        public Task<EdgeResult> RemoveEdgeAsync(Guid projectId, Guid blockerId, Guid blockedId, CancellationToken ct)
        {
            Calls.Add($"remove:{blockerId}:{blockedId}");
            return Failure is null ? Task.FromResult(Edge) : Task.FromException<EdgeResult>(Failure);
        }
    }

    private static KanbanBoardCommandsViewModel Create(FakeClient? client, string? model = null) =>
        new(PaneRegistryTests.Descriptor(PaneKinds.RyuseiBoardCommands, model ?? Model), client);

    [Fact]
    public void The_pickers_hold_the_cards_of_the_current_board_and_skip_bad_ones()
    {
        var pane = Create(new FakeClient());

        Assert.Equal(_project, pane.ProjectId);
        Assert.Equal(["Design", "Build"], pane.Cards.Select(c => c.Title));
    }

    [Fact]
    public void An_empty_model_gives_an_empty_pane()
    {
        var pane = Create(new FakeClient(), "{}");

        Assert.Null(pane.ProjectId);
        Assert.Empty(pane.Cards);
    }

    [Fact]
    public async Task Create_board_selects_the_new_board_and_clears_the_name_only_after_the_server_applies_it()
    {
        var created = Guid.CreateVersion7();
        var client = new FakeClient { Create = new CreateBoardResult.Applied(created) };
        var pane = Create(client, "{}");
        var raised = 0;
        pane.Applied += (_, _) => raised++;
        pane.BoardName = "Launch";

        await pane.CreateBoardAsync(TestContext.Current.CancellationToken);

        Assert.Equal(created, pane.ProjectId);
        Assert.Equal(string.Empty, pane.BoardName);
        Assert.False(pane.IsError);
        Assert.Equal(1, raised);
        Assert.Empty(pane.Cards);
    }

    [Fact]
    public async Task A_refused_create_keeps_the_fields_and_shows_the_reason()
    {
        var client = new FakeClient { Create = new CreateBoardResult.Invalid("Name is blank.") };
        var pane = Create(client, "{}");
        var raised = 0;
        pane.Applied += (_, _) => raised++;
        pane.BoardName = " ";

        await pane.CreateBoardAsync(TestContext.Current.CancellationToken);

        Assert.Null(pane.ProjectId);
        Assert.Equal(" ", pane.BoardName);
        Assert.True(pane.IsError);
        Assert.Contains("Name is blank.", pane.Message);
        Assert.Equal(0, raised);
    }

    [Fact]
    public async Task Pin_needs_a_board_and_two_ids_and_sends_nothing_without_them()
    {
        var client = new FakeClient();
        var pane = Create(client, "{}");
        pane.PinTitle = "Ship it";

        await pane.PinCardAsync(TestContext.Current.CancellationToken);
        Assert.Contains("board", pane.Message, StringComparison.OrdinalIgnoreCase);

        pane.ProjectId = _project;
        pane.PinGcId = "not an id";
        await pane.PinCardAsync(TestContext.Current.CancellationToken);
        Assert.Contains("ids", pane.Message, StringComparison.OrdinalIgnoreCase);

        Assert.Empty(client.Calls);
        Assert.True(pane.IsError);
    }

    [Fact]
    public async Task Pin_sends_the_card_and_a_refusal_shows_the_server_reason()
    {
        var client = new FakeClient();
        var pane = Create(client);
        pane.PinTitle = "Ship it";
        pane.PinGcId = Guid.CreateVersion7().ToString();
        pane.PinMessageId = Guid.CreateVersion7().ToString();

        client.Pin = new PinCardResult.Refused("The message is in another GC.");
        await pane.PinCardAsync(TestContext.Current.CancellationToken);
        Assert.True(pane.IsError);
        Assert.Contains("The message is in another GC.", pane.Message);
        Assert.Equal("Ship it", pane.PinTitle);

        client.Pin = new PinCardResult.Created(Guid.CreateVersion7());
        await pane.PinCardAsync(TestContext.Current.CancellationToken);
        Assert.False(pane.IsError);
        Assert.Equal(string.Empty, pane.PinTitle);
        Assert.Equal(["pin:Ship it", "pin:Ship it"], client.Calls);
        // The board is never changed locally: the cards stay as the snapshot gave them.
        Assert.Equal(2, pane.Cards.Count);
    }

    [Fact]
    public async Task Add_edge_needs_both_cards_picked()
    {
        var client = new FakeClient();
        var pane = Create(client);
        pane.BlockerId = _a;

        await pane.AddEdgeAsync(TestContext.Current.CancellationToken);

        Assert.True(pane.IsError);
        Assert.Empty(client.Calls);
    }

    [Fact]
    public async Task Add_and_remove_edge_send_the_picked_cards_and_confirm_only_what_the_server_answered()
    {
        var client = new FakeClient();
        var pane = Create(client);
        pane.BlockerId = _a;
        pane.BlockedId = _b;

        await pane.AddEdgeAsync(TestContext.Current.CancellationToken);
        Assert.Equal("Edge added.", pane.Message);

        client.Edge = new EdgeResult.Removed();
        await pane.RemoveEdgeAsync(TestContext.Current.CancellationToken);
        Assert.Equal("Edge removed.", pane.Message);
        Assert.Equal([$"add:{_a}:{_b}", $"remove:{_a}:{_b}"], client.Calls);
    }

    [Fact]
    public async Task A_cycle_refusal_names_the_cards_on_the_cycle()
    {
        var client = new FakeClient { Edge = new EdgeResult.Cycle([_a, _b, _a]) };
        var pane = Create(client);
        pane.BlockerId = _b;
        pane.BlockedId = _a;
        var raised = 0;
        pane.Applied += (_, _) => raised++;

        await pane.AddEdgeAsync(TestContext.Current.CancellationToken);

        Assert.True(pane.IsError);
        Assert.Contains("cycle", pane.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Design → Build → Design", pane.Message);
        Assert.Equal(0, raised);
    }

    [Fact]
    public async Task Every_edge_refusal_is_an_error_message()
    {
        EdgeResult[] refusals =
        [
            new EdgeResult.NotPresent(), new EdgeResult.NotFound(), new EdgeResult.CrossProject(), new EdgeResult.SelfEdge(),
            new EdgeResult.Duplicate(), new EdgeResult.Cycle([]), new EdgeResult.TooManyBlockers(), new EdgeResult.Invalid("Bad cards."),
        ];

        foreach (var refusal in refusals)
        {
            var pane = Create(new FakeClient { Edge = refusal });
            pane.BlockerId = _a;
            pane.BlockedId = _b;

            await pane.AddEdgeAsync(TestContext.Current.CancellationToken);

            Assert.True(pane.IsError, refusal.ToString());
            Assert.False(string.IsNullOrWhiteSpace(pane.Message));
        }
    }

    [Fact]
    public async Task A_wire_failure_leaves_a_generic_message_without_the_server_text()
    {
        var client = new FakeClient { Failure = new HttpRequestException("secret detail") };
        var pane = Create(client);
        pane.BlockerId = _a;
        pane.BlockedId = _b;

        await pane.AddEdgeAsync(TestContext.Current.CancellationToken);

        Assert.True(pane.IsError);
        Assert.DoesNotContain("secret detail", pane.Message);
    }

    [Fact]
    public async Task Without_a_client_every_command_reports_not_connected()
    {
        var pane = Create(null);

        await pane.CreateBoardAsync(TestContext.Current.CancellationToken);

        Assert.False(pane.CanCommand);
        Assert.True(pane.IsError);
        Assert.Contains("not connected", pane.Message);
    }

    [Fact]
    public void The_module_registers_the_kind_with_its_view_and_palette_commands_and_no_ctrl_chords()
    {
        var module = new KanbanBoardCommandsPaneModule();
        var registry = PaneRegistry.Compose([module]);

        Assert.IsType<KanbanBoardCommandsViewModel>(registry.Create(PaneRegistryTests.Descriptor(PaneKinds.RyuseiBoardCommands, Model)));
        Assert.Equal(["ryusei.board.create", "ryusei.board.pin", "ryusei.board.edge"], KanbanBoardCommandsPaneModule.Commands.Select(c => c.Id));
        Assert.All(KanbanBoardCommandsPaneModule.Commands, c => Assert.DoesNotContain("ctrl", c.Mnemonic, StringComparison.OrdinalIgnoreCase));
        Assert.Contains("wire:kanban.write", module.Manifest.Capabilities);
    }
}
