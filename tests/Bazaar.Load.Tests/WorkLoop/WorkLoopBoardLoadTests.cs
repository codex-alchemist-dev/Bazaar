using System.Diagnostics;
using System.Reflection;
using Bazaar.Load.Tests.Support;
using Bazaar.RyuseiFuda.Dispatch;
using Bazaar.RyuseiFuda.Kanban;
using Bazaar.RyuseiFuda.Kanban.Data;
using Bazaar.RyuseiFuda.PeerReview;
using Bazaar.RyuseiFuda.Revive;

namespace Bazaar.Load.Tests.WorkLoop;

/// <summary>
/// The work-loop passes at 10x (docs/design/09 WP5 to WP10, docs/design/12 "Dispatch", "Revive", "Peer review"; weekly audit Y16): ten times the
/// agents, boards and cards of the planning profile. Each pass reads the boards in a fixed, small number of store statements that does not grow with the number of
/// boards or cards, and a backlog larger than the per-pass cap is read in capped pages instead of in full.
/// </summary>
public sealed class WorkLoopBoardLoadTests
{
    private static readonly int _agents = LoadProfile.Tenfold(LoadProfile.Agents);
    private static readonly int _boards = LoadProfile.Tenfold(LoadProfile.IntendedGcs);
    private static readonly int _cardsPerBoard = 20;

    /// <summary>An in-memory board store that counts every call. Only the reads the work-loop passes use are implemented.</summary>
    public class CountingStore : DispatchProxy
    {
        public List<TaskRecord> Tasks { get; } = [];

        public Dictionary<string, int> Calls { get; } = [];

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            ArgumentNullException.ThrowIfNull(targetMethod);
            Calls[targetMethod.Name] = Calls.GetValueOrDefault(targetMethod.Name) + 1;
            switch (targetMethod.Name)
            {
                case nameof(IKanbanTaskStore.ListByStateAsync):
                    return Task.FromResult<IReadOnlyList<TaskRecord>>(ListByState((TaskStateQuery)args![0]!));
                case nameof(IKanbanTaskStore.ListOwnersInStateAsync):
                    var projects = (IReadOnlyCollection<Guid>)args![0]!;
                    var state = (TaskState)args[1]!;
                    return Task.FromResult<IReadOnlyList<Guid>>([.. Tasks.Where(t => t.State == state && t.OwnerAgentId is not null && (projects.Count == 0 || projects.Contains(t.ProjectId))).Select(t => t.OwnerAgentId!.Value).Distinct()]);
                case nameof(IKanbanTaskStore.ListLinksAsync):
                    return Task.FromResult<IReadOnlyList<TaskLink>>([]);
                default:
                    throw new NotSupportedException($"{targetMethod.Name} is not a read the work-loop passes may make.");
            }
        }

        private List<TaskRecord> ListByState(TaskStateQuery q)
        {
            IEnumerable<TaskRecord> rows = Tasks.Where(t => t.State == q.State && (q.ProjectIds.Count == 0 || q.ProjectIds.Contains(t.ProjectId)));
            if (q.UnownedOnly)
            {
                rows = rows.Where(t => t.OwnerAgentId is null);
            }

            if (q.UnblockedOnly)
            {
                rows = rows.Where(t => !t.Title.StartsWith("blocked", StringComparison.Ordinal));
            }

            rows = q.OldestUpdateFirst ? rows.OrderBy(t => t.UpdatedAt).ThenBy(t => t.Id) : rows.OrderBy(t => t.CreatedAt).ThenBy(t => t.Id);
            return [.. rows.Take(q.Limit)];
        }
    }

    private static (TaskService Service, CountingStore Store, IReadOnlyList<Guid> Agents) Build()
    {
        var store = DispatchProxy.Create<IKanbanTaskStore, CountingStore>();
        var counting = (CountingStore)(object)store;
        var agents = Enumerable.Range(0, _agents).Select(_ => Guid.CreateVersion7()).ToList();
        var origin = DateTimeOffset.UnixEpoch.AddDays(20000);
        var n = 0;
        for (var b = 0; b < _boards; b++)
        {
            var project = Guid.CreateVersion7();
            for (var c = 0; c < _cardsPerBoard; c++, n++)
            {
                // 40% Ready and unowned (a tenth of them blocked), 10% In progress (owned), 10% Review, the rest Done.
                var slot = c % 10;
                var (state, owner, title) = slot switch
                {
                    < 3 => (TaskState.Ready, (Guid?)null, "ready"),
                    3 => (TaskState.Ready, null, "blocked"),
                    4 => (TaskState.InProgress, agents[n % agents.Count], "work"),
                    5 => (TaskState.Review, agents[n % agents.Count], "review"),
                    _ => (TaskState.Done, agents[n % agents.Count], "done"),
                };
                counting.Tasks.Add(new TaskRecord(
                    Guid.CreateVersion7(), project, title, state, owner, default, Guid.CreateVersion7(), null, null, null, null, 1, origin.AddSeconds(n), origin.AddSeconds(n)));
            }
        }

        return (new TaskService(store), counting, agents);
    }

    [Fact]
    public async Task A_dispatch_pass_reads_the_boards_in_two_capped_statements_whatever_the_number_of_boards_and_cards()
    {
        var (service, store, agents) = Build();
        var world = new DispatchWorld(service, null!, null!, null!, null, maxCards: 500);
        var watch = Stopwatch.StartNew();

        var (cards, busy) = await world.ReadBoardsAsync([], TestContext.Current.CancellationToken);

        watch.Stop();
        Assert.Equal(2, store.Calls.Values.Sum());
        Assert.Equal(1, store.Calls[nameof(IKanbanTaskStore.ListByStateAsync)]);
        Assert.Equal(1, store.Calls[nameof(IKanbanTaskStore.ListOwnersInStateAsync)]);
        Assert.Equal(500, cards.Count);
        Assert.All(cards, c => Assert.DoesNotContain(store.Tasks, t => t.Id == c.TaskId && t.Title == "blocked"));
        Assert.True(busy.Count <= agents.Count);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), $"dispatch read took {watch.Elapsed}");
        Console.WriteLine($"dispatch: {_boards} boards, {store.Tasks.Count} cards, {_agents} agents: 2 statements, {cards.Count} cards, {busy.Count} busy agents in {watch.ElapsedMilliseconds} ms");
    }

    [Fact]
    public async Task A_revive_pass_reads_the_boards_in_one_capped_statement_with_the_longest_idle_cards_first()
    {
        var (service, store, _) = Build();
        var world = new ReviveWorld(service, null!, null!, null, maxCards: 100);

        var cards = await world.ReadInProgressAsync([], TestContext.Current.CancellationToken);

        Assert.Equal(1, store.Calls.Values.Sum());
        Assert.Equal(100, cards.Count);
        Assert.Equal(cards.OrderBy(c => c.UpdatedAt).Select(c => c.TaskId), cards.Select(c => c.TaskId));
    }

    [Fact]
    public async Task A_peer_review_pass_reads_the_review_cards_in_one_capped_statement_plus_one_links_read_per_card_it_returns()
    {
        var (service, store, _) = Build();
        var world = new PeerReviewWorld(service, null!, null!, null!, null, maxCards: 50);

        var cards = await world.ReadReviewCardsAsync([], TestContext.Current.CancellationToken);

        Assert.Equal(50, cards.Count);
        Assert.Equal(1, store.Calls[nameof(IKanbanTaskStore.ListByStateAsync)]);
        Assert.Equal(50, store.Calls[nameof(IKanbanTaskStore.ListLinksAsync)]);
        Assert.Equal(51, store.Calls.Values.Sum());
    }

    [Fact]
    public async Task A_served_board_list_narrows_the_read_to_those_boards()
    {
        var (service, store, _) = Build();
        var one = store.Tasks[0].ProjectId;
        var world = new DispatchWorld(service, null!, null!, null!, null, maxCards: 500);

        var (cards, _) = await world.ReadBoardsAsync([one], TestContext.Current.CancellationToken);

        Assert.Equal(store.Tasks.Count(t => t.ProjectId == one && t.State == TaskState.Ready && t.Title == "ready"), cards.Count);
        Assert.All(cards, c => Assert.Equal(one, c.ProjectId));
    }
}
