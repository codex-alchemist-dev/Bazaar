using Bazaar.Server.Gateway.Usage;
using Bazaar.Server.WorkLife;

namespace Bazaar.Server.WorkLife.Reports;

/// <summary>
/// The pure core of the shift cost report (doc 09, WP11): attributes each <c>usage_hour</c> row to in-shift and off-shift time and
/// totals the buckets. It reads no clock and does no I/O. Cost comes from <c>price</c>, which the caller wires to the Observatory
/// calculator; a row with no price adds nothing to cost and is counted as unpriced, never as zero cost.
/// </summary>
internal static class ShiftCostAnalyzer
{
    private const string _noSchedule = "no schedule";

    /// <summary>
    /// Totals <paramref name="rows"/> for <paramref name="agents"/> over the hour-aligned window.
    /// </summary>
    /// <param name="agents">The agent ids in scope, compared ignoring case.</param>
    /// <param name="schedules">Schedule per agent id (the <c>D</c> form of the guid), compared ignoring case.</param>
    /// <param name="rows">Usage rows in the window; rows of other agents are ignored.</param>
    /// <param name="price">Estimated cost of a whole row, or null when unpriced.</param>
    /// <param name="accepted">Accepted items for the agents, or null with <paramref name="acceptedReason"/> when unavailable.</param>
    public static ShiftCostBody Analyze(
        IReadOnlyCollection<string> agents,
        IReadOnlyDictionary<string, AgentSchedule> schedules,
        IReadOnlyList<UsageHourRow> rows,
        Func<UsageHourRow, decimal?> price,
        DateTimeOffset from,
        DateTimeOffset until,
        int? accepted,
        string acceptedReason)
    {
        var perAgent = new SortedDictionary<string, AgentAcc>(StringComparer.Ordinal);
        foreach (var agent in agents)
        {
            var key = agent.ToLowerInvariant();
            if (perAgent.ContainsKey(key))
            {
                continue;
            }

            var acc = new AgentAcc(agent);
            if (schedules.TryGetValue(agent, out var schedule))
            {
                acc.Spans = ShiftWindowExpander.OnShiftSpans(schedule, from, until);
                acc.HasSchedule = true;
            }

            perAgent[key] = acc;
        }

        var straddling = 0;
        foreach (var row in rows)
        {
            if (!perAgent.TryGetValue(row.AgentId.ToLowerInvariant(), out var acc))
            {
                continue;
            }

            var cost = price(row);
            if (!acc.HasSchedule)
            {
                acc.Unscheduled.Add(row, cost, 1m);
                continue;
            }

            var inside = ShiftWindowExpander.HourFractionInside(acc.Spans, row.Hour);
            if (inside is > 0m and < 1m)
            {
                straddling++;
            }

            if (inside > 0m)
            {
                acc.InShift.Add(row, cost, inside);
            }

            if (inside < 1m)
            {
                acc.OffShift.Add(row, cost, 1m - inside);
            }
        }

        var agentRows = new List<AgentShiftCost>(perAgent.Count);
        var inTotal = new Bucket();
        var offTotal = new Bucket();
        var unTotal = new Bucket();
        var shifts = 0;
        decimal hours = 0m;
        foreach (var acc in perAgent.Values)
        {
            var count = acc.Spans.Count;
            var spanHours = acc.Spans.Sum(s => (decimal)s.Length.Ticks) / TimeSpan.TicksPerHour;
            shifts += count;
            hours += spanHours;
            inTotal.Merge(acc.InShift);
            offTotal.Merge(acc.OffShift);
            unTotal.Merge(acc.Unscheduled);
            agentRows.Add(new AgentShiftCost(
                acc.AgentId, acc.HasSchedule, count, spanHours, acc.InShift.Freeze(), acc.OffShift.Freeze(), acc.Unscheduled.Freeze(),
                PerShift(acc.InShift, count, acc.HasSchedule)));
        }

        var total = new Bucket();
        total.Merge(inTotal);
        total.Merge(offTotal);
        total.Merge(unTotal);
        var totalFrozen = total.Freeze();

        var acceptedMeasure = accepted is { } n
            ? Measure.Of(n)
            : Measure.Unavailable(acceptedReason);
        return new ShiftCostBody(
            shifts,
            hours,
            straddling,
            inTotal.Freeze(),
            offTotal.Freeze(),
            unTotal.Freeze(),
            totalFrozen,
            PerShift(inTotal, shifts, shifts > 0 || agentRows.Any(a => a.HasSchedule)),
            acceptedMeasure,
            PerItem(totalFrozen, accepted, acceptedReason),
            agentRows);
    }

    private static Measure PerShift(Bucket inShift, int shifts, bool hasSchedule)
    {
        if (!hasSchedule)
        {
            return Measure.Unavailable(_noSchedule);
        }

        if (shifts == 0)
        {
            return Measure.Unavailable("no shifts in the window");
        }

        var cost = inShift.CostUsd;
        return cost is null
            ? Measure.Unavailable("every in-shift row is unpriced")
            : Measure.Of(cost.Value / shifts, inShift.UnpricedCalls > 0m);
    }

    private static Measure PerItem(UsageBucket total, int? accepted, string reason)
    {
        if (accepted is null)
        {
            return Measure.Unavailable(reason);
        }

        if (accepted == 0)
        {
            return Measure.Unavailable("no accepted items in the window");
        }

        return total.CostUsd is null
            ? Measure.Unavailable("every row is unpriced")
            : Measure.Of(total.CostUsd.Value / accepted.Value, total.UnpricedCalls > 0m);
    }

    private sealed class AgentAcc(string agentId)
    {
        public string AgentId { get; } = agentId;

        public bool HasSchedule { get; set; }

        public IReadOnlyList<Span> Spans { get; set; } = [];

        public Bucket InShift { get; } = new();

        public Bucket OffShift { get; } = new();

        public Bucket Unscheduled { get; } = new();
    }

    /// <summary>A mutable running total for one bucket.</summary>
    private sealed class Bucket
    {
        private decimal _calls;
        private decimal _errors;
        private decimal _estimated;
        private decimal _unpriced;
        private decimal _cost;
        private bool _anyPriced;
        private decimal _cacheRead;
        private decimal _inputSide;

        public decimal UnpricedCalls => _unpriced;

        public decimal? CostUsd => _unpriced > 0m && !_anyPriced ? null : _cost;

        public void Add(UsageHourRow row, decimal? cost, decimal fraction)
        {
            _calls += row.Calls * fraction;
            _errors += row.ErrorCalls * fraction;
            _estimated += row.EstimatedCalls * fraction;
            _cacheRead += row.Tokens.CacheRead * fraction;
            _inputSide += (row.Tokens.Input + row.Tokens.CacheWrite5m + row.Tokens.CacheWrite1h + row.Tokens.CacheRead) * fraction;
            if (cost is { } c)
            {
                _cost += c * fraction;
                _anyPriced = true;
            }
            else
            {
                _unpriced += row.Calls * fraction;
            }
        }

        public void Merge(Bucket other)
        {
            _calls += other._calls;
            _errors += other._errors;
            _estimated += other._estimated;
            _unpriced += other._unpriced;
            _cost += other._cost;
            _anyPriced |= other._anyPriced;
            _cacheRead += other._cacheRead;
            _inputSide += other._inputSide;
        }

        public UsageBucket Freeze() =>
            new(_calls, _errors, _estimated, _unpriced, CostUsd, _inputSide > 0m ? _cacheRead / _inputSide : null);
    }
}
