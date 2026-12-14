namespace Bazaar.RyuseiFuda.Dispatch;

/// <summary>What one pass did, for the log and the tests.</summary>
public sealed record DispatchPassResult(int Offered, int Withdrawn, int Claimed);

/// <summary>
/// The dispatch pass (docs/design/12, "Dispatch of unassigned Ready cards" [PROPOSED]). It offers each unassigned Ready card to one eligible
/// idle agent by assigning it, withdraws offers that are not claimed in time, and keeps the backoff and cap ledger in memory.
/// Passes are serialised, and a stale version makes a second assign of the same card a Conflict, so one card never has two claimants.
/// </summary>
public sealed class DispatchPass(IDispatchWorld world, DispatchOptions options, TimeProvider time, ICardOfferExclusions? exclusions = null, Func<double>? random = null) : IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<Guid, Offer> _open = [];
    private readonly Dictionary<Guid, List<DateTimeOffset>> _offersByAgent = [];
    private readonly Dictionary<(Guid Task, Guid Agent), Miss> _pairMisses = [];
    private readonly Dictionary<Guid, Miss> _agentMisses = [];
    private IReadOnlySet<(Guid TaskId, Guid AgentId)> _excluded = new HashSet<(Guid, Guid)>();

    /// <inheritdoc />
    public void Dispose() => _gate.Dispose();

    /// <summary>Cards currently offered and not yet claimed.</summary>
    public int OpenOffers => _open.Count;

    /// <summary>Runs one pass.</summary>
    public async Task<DispatchPassResult> RunAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var now = time.GetUtcNow();
            var (claimed, withdrawn) = await SettleOffersAsync(now, ct).ConfigureAwait(false);
            var offered = await OfferAsync(now, ct).ConfigureAwait(false);
            return new DispatchPassResult(offered, withdrawn, claimed);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<(int Claimed, int Withdrawn)> SettleOffersAsync(DateTimeOffset now, CancellationToken ct)
    {
        int claimed = 0, withdrawn = 0;
        foreach (var offer in _open.Values.ToList())
        {
            var card = await world.GetCardAsync(offer.TaskId, ct).ConfigureAwait(false);
            if (card is null || !card.IsReady || card.OwnerAgentId != offer.AgentId)
            {
                // Taken (moved on), reassigned by someone else, or gone: the offer is over and was no miss.
                _open.Remove(offer.TaskId);
                if (card is { IsReady: false } && card.OwnerAgentId == offer.AgentId)
                {
                    claimed++;
                    _agentMisses.Remove(offer.AgentId);
                    _pairMisses.Remove((offer.TaskId, offer.AgentId));
                }

                continue;
            }

            if (now - offer.At < options.OfferTimeout)
            {
                continue;
            }

            // Unclaimed in time. Withdraw only the offer we can prove is ours: same assignee, same version we left.
            _open.Remove(offer.TaskId);
            if (card.Version != offer.Version)
            {
                continue;
            }

            var (result, _) = await world.AssignAsync(offer.TaskId, null, offer.Version, ct).ConfigureAwait(false);
            if (result == DispatchAssignResult.Applied)
            {
                withdrawn++;
                RecordMiss(offer, now);
            }
        }

        return (claimed, withdrawn);
    }

    private void RecordMiss(Offer offer, DateTimeOffset now)
    {
        _pairMisses[(offer.TaskId, offer.AgentId)] = Next(_pairMisses.GetValueOrDefault((offer.TaskId, offer.AgentId)), now);
        _agentMisses[offer.AgentId] = Next(_agentMisses.GetValueOrDefault(offer.AgentId), now);
    }

    private Miss Next(Miss? previous, DateTimeOffset now)
    {
        var count = (previous?.Count ?? 0) + 1;
        var seconds = options.BackoffBase.TotalSeconds * Math.Pow(2, Math.Min(count - 1, 30));
        var hold = TimeSpan.FromSeconds(Math.Min(seconds, options.BackoffMax.TotalSeconds) * (1 + options.BackoffJitter * (random ?? Random.Shared.NextDouble)()));
        return new Miss(count, now + hold);
    }

    private async Task<int> OfferAsync(DateTimeOffset now, CancellationToken ct)
    {
        if (_open.Count >= options.MaxOpenOffers)
        {
            return 0;
        }

        var (cards, busy) = await world.ReadBoardsAsync(options.ProjectIds, ct).ConfigureAwait(false);
        if (cards.Count == 0)
        {
            return 0;
        }

        _excluded = exclusions is null ? _excluded : await exclusions.ListActiveAsync(now, ct).ConfigureAwait(false);
        var agents = await world.ListActiveAgentsAsync(ct).ConfigureAwait(false);
        var roles = options.EligibleRoles.Count == 0 ? null : options.EligibleRoles.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var pool = agents.Where(a => roles is null || (a.Role is not null && roles.Contains(a.Role))).ToList();
        var holders = _open.Values.Select(o => o.AgentId).ToHashSet();
        var idleCache = new Dictionary<Guid, bool>();
        var offered = 0;

        foreach (var card in cards.OrderBy(c => c.CreatedAt).ThenBy(c => c.TaskId))
        {
            if (offered >= options.MaxOffersPerPass || _open.Count >= options.MaxOpenOffers)
            {
                break;
            }

            if (_open.ContainsKey(card.TaskId))
            {
                continue;
            }

            var ranked = pool
                .Where(a => !busy.Contains(a.AgentId) && !holders.Contains(a.AgentId) && CanBeOffered(a.AgentId, card.TaskId, now))
                .OrderBy(a => OffersInLastHour(a.AgentId, now))
                .ThenBy(a => LastOffer(a.AgentId))
                .ThenBy(a => a.AgentId);

            foreach (var agent in ranked)
            {
                if (!world.WakeAllowed(agent.AgentId) ||
                    !await world.IsMemberAsync(card.OriginGcId, agent.AgentId, ct).ConfigureAwait(false) ||
                    !await IsIdleAsync(agent.AgentId, idleCache, ct).ConfigureAwait(false))
                {
                    continue;
                }

                var (result, version) = await world.AssignAsync(card.TaskId, agent.AgentId, card.Version, ct).ConfigureAwait(false);
                if (result == DispatchAssignResult.Applied && version is { } v)
                {
                    _open[card.TaskId] = new Offer(card.TaskId, agent.AgentId, v, now);
                    holders.Add(agent.AgentId);
                    if (!_offersByAgent.TryGetValue(agent.AgentId, out var list))
                    {
                        _offersByAgent[agent.AgentId] = list = [];
                    }

                    list.Add(now);
                    offered++;
                }

                // Applied, or lost the race (Conflict) or refused: either way this card is done for this pass.
                break;
            }
        }

        return offered;
    }

    private bool CanBeOffered(Guid agentId, Guid taskId, DateTimeOffset now)
    {
        if (_excluded.Contains((taskId, agentId)))
        {
            return false;
        }

        if (_pairMisses.TryGetValue((taskId, agentId), out var pair) && pair.Until > now)
        {
            return false;
        }

        if (_agentMisses.TryGetValue(agentId, out var held) && held.Count >= options.MaxMissesInARow && held.Until > now)
        {
            return false;
        }

        return OffersInLastHour(agentId, now) < options.MaxOffersPerAgentPerHour;
    }

    private async Task<bool> IsIdleAsync(Guid agentId, Dictionary<Guid, bool> cache, CancellationToken ct)
    {
        if (!cache.TryGetValue(agentId, out var idle))
        {
            idle = !await world.HasDueInboxAsync(agentId, ct).ConfigureAwait(false);
            cache[agentId] = idle;
        }

        return idle;
    }

    private int OffersInLastHour(Guid agentId, DateTimeOffset now)
    {
        if (!_offersByAgent.TryGetValue(agentId, out var list))
        {
            return 0;
        }

        list.RemoveAll(t => now - t >= TimeSpan.FromHours(1));
        return list.Count;
    }

    private DateTimeOffset LastOffer(Guid agentId) =>
        _offersByAgent.TryGetValue(agentId, out var list) && list.Count > 0 ? list[^1] : DateTimeOffset.MinValue;

    private sealed record Offer(Guid TaskId, Guid AgentId, long Version, DateTimeOffset At);

    private sealed record Miss(int Count, DateTimeOffset Until);
}
