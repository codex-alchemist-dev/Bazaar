using Bazaar.Server.Gc.Postgres;
using Bazaar.Server.Gc.Read;
using Bazaar.Server.Observatory;

namespace Bazaar.Server.Tests.Gc.Wire;

/// <summary>The cost source prices a message through its turn (doc 01 "Turn link on a message", doc 02 badges), with fakes for the turn lookup and the Observatory.</summary>
public sealed class GcMessageCostSourceTests
{
    private static readonly Guid _gc = Guid.CreateVersion7();
    private static readonly Guid _priced = Guid.CreateVersion7();
    private static readonly Guid _pricedToo = Guid.CreateVersion7();
    private static readonly Guid _unpriced = Guid.CreateVersion7();
    private static readonly Guid _noUsage = Guid.CreateVersion7();
    private static readonly Guid _human = Guid.CreateVersion7();
    private static readonly Guid _turnA = Guid.CreateVersion7();
    private static readonly Guid _turnB = Guid.CreateVersion7();
    private static readonly Guid _turnC = Guid.CreateVersion7();

    private static FakeTurns Turns() => new(new Dictionary<Guid, Guid>
    {
        [_priced] = _turnA,
        [_pricedToo] = _turnA,
        [_unpriced] = _turnB,
        [_noUsage] = _turnC,
    });

    private static FakeObservatory Observatory() => new(new Dictionary<string, CostChip>
    {
        [_turnA.ToString("D")] = new(_turnA.ToString("D"), 3, 900, 0.0042m, false, false),
        [_turnB.ToString("D")] = new(_turnB.ToString("D"), 2, 500, null, false, false),
    });

    [Fact]
    public async Task A_priced_turn_gives_every_message_of_that_turn_its_total_in_usd()
    {
        var costs = await new ObservatoryGcMessageCostSource(Turns(), Observatory())
            .GetCostsAsync(_gc, [_priced, _pricedToo], TestContext.Current.CancellationToken);

        Assert.Equal(2, costs.Count);
        Assert.All(costs.Values, c => Assert.Equal(new GcMessageCost(0.0042m, "usd"), c));
    }

    [Fact]
    public async Task Messages_without_a_turn_an_unpriced_turn_or_no_usage_stay_unknown_not_zero()
    {
        var costs = await new ObservatoryGcMessageCostSource(Turns(), Observatory())
            .GetCostsAsync(_gc, [_unpriced, _noUsage, _human, Guid.CreateVersion7()], TestContext.Current.CancellationToken);

        Assert.Empty(costs);
    }

    [Fact]
    public async Task Each_distinct_turn_is_priced_once_and_the_gc_is_passed_to_the_turn_lookup()
    {
        var turns = Turns();
        var observatory = Observatory();

        await new ObservatoryGcMessageCostSource(turns, observatory)
            .GetCostsAsync(_gc, [_priced, _pricedToo], TestContext.Current.CancellationToken);

        Assert.Equal(_gc, turns.AskedGc);
        Assert.Equal([_turnA.ToString("D")], observatory.Asked);
    }

    [Fact]
    public async Task Without_an_observatory_no_cost_is_known_and_nothing_is_looked_up()
    {
        var turns = Turns();

        var costs = await new ObservatoryGcMessageCostSource(turns, null)
            .GetCostsAsync(_gc, [_priced], TestContext.Current.CancellationToken);

        Assert.Empty(costs);
        Assert.Equal(Guid.Empty, turns.AskedGc);
    }

    private sealed class FakeTurns(Dictionary<Guid, Guid> turns) : IGcMessageTurnSource
    {
        public Guid AskedGc { get; private set; }

        public ValueTask<IReadOnlyDictionary<Guid, Guid>> GetTurnsAsync(Guid gcId, IReadOnlyCollection<Guid> messageIds, CancellationToken ct)
        {
            AskedGc = gcId;
            return ValueTask.FromResult<IReadOnlyDictionary<Guid, Guid>>(
                messageIds.Where(turns.ContainsKey).ToDictionary(id => id, id => turns[id]));
        }
    }

    private sealed class FakeObservatory(Dictionary<string, CostChip> chips) : IObservatoryService
    {
        public List<string> Asked { get; } = [];

        public ValueTask<CostChip?> ChipAsync(string turnId, CancellationToken ct)
        {
            Asked.Add(turnId);
            return ValueTask.FromResult(chips.GetValueOrDefault(turnId));
        }

        public ValueTask<UsageSummary> SummarizeAsync(DateTimeOffset start, DateTimeOffset until, CancellationToken ct) => throw new NotSupportedException();

        public ValueTask<IReadOnlyList<LaneView>> LanesAsync(CancellationToken ct) => throw new NotSupportedException();

        public ValueTask<ObservatoryCard> CardAsync(CancellationToken ct) => throw new NotSupportedException();
    }
}
