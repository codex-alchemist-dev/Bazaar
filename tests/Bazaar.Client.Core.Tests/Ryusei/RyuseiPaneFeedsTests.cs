using System.Text.Json;
using Bazaar.Client.Abstractions.Panes;
using Bazaar.Client.Abstractions.Server;
using Bazaar.Client.Abstractions.Wire;
using Bazaar.Client.PaneFeeds;
using Bazaar.Client.RyuseiFuda;
using Bazaar.Client.RyuseiFuda.Feeds;
using Bazaar.Client.RyuseiFuda.Panes;
using Bazaar.Contracts.Kanban;
using Bazaar.Contracts.Panes;
using Bazaar.Contracts.Ryusei;
using Bazaar.Contracts.Wire;

namespace Bazaar.Client.Core.Tests.Ryusei;

/// <summary>The RyuseiFuda pane feeds: the model each feed returns is the one the real view model reads (doc 12, doc 38).</summary>
public sealed class RyuseiPaneFeedsTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly Guid _project = Guid.CreateVersion7();

    /// <summary>Answers each request with a canned reply, and records what was asked, without a socket.</summary>
    private sealed class FakeSession : IWireSession
    {
        public List<(string Type, object Payload)> Sent { get; } = [];
        public object? Reply { get; set; }

        public Task<T> RunAsync<T>(Func<IWireRequester, CancellationToken, Task<T>> work, CancellationToken cancellationToken) =>
            work(new Requester(this), cancellationToken);

        private sealed class Requester(FakeSession session) : IWireRequester
        {
            public Task<TResponse> RequestAsync<TRequest, TResponse>(string type, TRequest payload, CancellationToken cancellationToken = default)
            {
                session.Sent.Add((type, payload!));
                return Task.FromResult((TResponse)session.Reply!);
            }
        }
    }

    [Fact]
    public async Task The_kanban_feed_asks_for_the_board_and_the_pane_shows_its_cards_in_their_columns()
    {
        var blocker = Guid.CreateVersion7();
        var cardId = Guid.CreateVersion7();
        var session = new FakeSession
        {
            Reply = new KanbanBoardSnapshot(_project,
            [
                new KanbanBoardCard(cardId, "Ship the feed", "in_progress", null, [blocker], ["Write the schema"], Revision: 3),
                new KanbanBoardCard(Guid.CreateVersion7(), "Plan", "backlog", null, [], [], Revision: 1),
            ]),
        };

        var model = await new KanbanBoardPaneFeed(_project, session).LoadModelAsync(Ct);

        var sent = Assert.Single(session.Sent);
        Assert.Equal(WireTypes.BoardSnapshot, sent.Type);
        Assert.Equal(_project, ((KanbanBoardRequest)sent.Payload).ProjectId);
        var pane = new KanbanPaneViewModel(new PaneDescriptor(PaneKinds.Kanban, "RyuseiFuda · Board", string.Empty, model));
        Assert.Equal(0, pane.SkippedTaskCount);
        Assert.Equal(5, pane.Columns.Count);
        var card = Assert.Single(pane.Columns[2].Cards);
        Assert.Equal(cardId, card.Id);
        Assert.True(card.IsBlocked);
    }

    [Fact]
    public async Task The_schedule_feed_turns_each_trigger_chip_into_a_row_the_schedule_pane_reads()
    {
        var triggerId = Guid.CreateVersion7();
        var fire = new DateTimeOffset(2026, 11, 30, 9, 0, 0, TimeSpan.Zero);
        var session = new FakeSession
        {
            Reply = new RyuseiTriggerListReply(_project,
            [
                new RyuseiTriggerChip(triggerId, null, "timer", "active", fire, "Check the build", 2),
            ]),
        };

        var model = await new TriggerSchedulePaneFeed(_project, session).LoadModelAsync(Ct);

        Assert.Equal(WireTypes.RyuseiList, Assert.Single(session.Sent).Type);
        Assert.Equal(1, model.GetProperty("triggers").GetArrayLength());
        var row = model.GetProperty("triggers")[0];
        Assert.Equal(triggerId.ToString(), row.GetProperty("id").GetString());
        Assert.Equal("timer", row.GetProperty("kind").GetString());
        Assert.Equal("Check the build", row.GetProperty("purpose").GetString());
        Assert.Equal(0, row.GetProperty("targetNames").GetArrayLength());

        // The schedule pane reads the same model without a PaneModelException.
        _ = new RyuseiSchedulePaneViewModel(new PaneDescriptor(PaneKinds.RyuseiSchedule, "RyuseiFuda · Schedule", string.Empty, model));
    }

    [Fact]
    public void Without_a_project_only_the_empty_models_are_used_and_no_ryusei_feed_is_registered()
    {
        var endpoint = new ServerEndpoint(new Uri("http://127.0.0.1:8080/"));

        var feeds = RyuseiFudaPaneFeeds.Add(new PaneModelFeeds(), endpoint, "linux", projectId: null, (e, cursors, id, cls, build) => EndpointWireClient.Create(e, cursors, id, cls, build));

        Assert.False(feeds.Has(PaneKinds.Kanban));
        Assert.False(feeds.Has(PaneKinds.RyuseiSchedule));
        Assert.False(feeds.Has(PaneKinds.Roadmap));
        Assert.False(feeds.Has(PaneKinds.Workday));
    }

    [Fact]
    public void With_a_project_the_kanban_and_schedule_feeds_are_registered_and_roadmap_and_workday_are_not()
    {
        var endpoint = new ServerEndpoint(new Uri("http://127.0.0.1:8080/"));

        var feeds = ServerPaneFeeds.Create(endpoint, "windows", _project);

        Assert.True(feeds.Has(PaneKinds.Kanban));
        Assert.True(feeds.Has(PaneKinds.RyuseiSchedule));
        Assert.True(feeds.Has(PaneKinds.Org));
        Assert.False(feeds.Has(PaneKinds.Roadmap));
        Assert.False(feeds.Has(PaneKinds.Workday));
    }

    [Fact]
    public void Every_ryusei_pane_has_a_valid_empty_model_that_its_view_model_reads_without_error()
    {
        var kanban = new KanbanPaneViewModel(new PaneDescriptor(PaneKinds.Kanban, "b", string.Empty, PaneEmptyModels.For(PaneKinds.Kanban)));
        var roadmap = new RoadmapPaneViewModel(new PaneDescriptor(PaneKinds.Roadmap, "r", string.Empty, PaneEmptyModels.For(PaneKinds.Roadmap)));
        var workday = new WorkdayPaneViewModel(new PaneDescriptor(PaneKinds.Workday, "w", string.Empty, PaneEmptyModels.For(PaneKinds.Workday)));
        var schedule = new RyuseiSchedulePaneViewModel(new PaneDescriptor(PaneKinds.RyuseiSchedule, "s", string.Empty, PaneEmptyModels.For(PaneKinds.RyuseiSchedule)));

        Assert.Equal(5, kanban.Columns.Count);
        Assert.Empty(roadmap.Phases);
        Assert.Empty(workday.Owners);
        Assert.NotNull(schedule.Schedule);
    }

    [Fact]
    public void Other_pane_kinds_keep_the_bare_empty_object()
    {
        var model = PaneEmptyModels.For(PaneKinds.Terminal);

        Assert.Equal(JsonValueKind.Object, model.ValueKind);
        Assert.Empty(model.EnumerateObject());
    }

    [Fact]
    public void The_org_pane_has_an_empty_model_with_empty_lists_not_the_bare_object()
    {
        var model = PaneEmptyModels.For(PaneKinds.Org);

        Assert.Equal(0, model.GetProperty("projects").GetArrayLength());
        Assert.Equal(0, model.GetProperty("agents").GetArrayLength());
        Assert.Equal(0, model.GetProperty("edges").GetArrayLength());
    }
}
