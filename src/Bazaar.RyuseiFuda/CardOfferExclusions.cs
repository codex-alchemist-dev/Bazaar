namespace Bazaar.RyuseiFuda;

/// <summary>
/// A note that an agent should not be offered a card again for a while (docs/design/12, "Resume of stalled In progress cards" [PROPOSED]).
/// The stalled-card timeout writes it when it hands a card back to Ready; Dispatch reads it once per pass before it makes an offer.
/// </summary>
public interface ICardOfferExclusions
{
    /// <summary>Keeps <paramref name="agentId"/> from being offered <paramref name="taskId"/> until <paramref name="until"/>.</summary>
    Task ExcludeAsync(Guid taskId, Guid agentId, DateTimeOffset until, CancellationToken ct);

    /// <summary>The (card, agent) pairs that are excluded at <paramref name="now"/>.</summary>
    Task<IReadOnlySet<(Guid TaskId, Guid AgentId)>> ListActiveAsync(DateTimeOffset now, CancellationToken ct);
}

/// <summary>The in-memory <see cref="ICardOfferExclusions"/>, used by tests and by a host with no database store.</summary>
public sealed class CardOfferExclusions : ICardOfferExclusions
{
    private readonly System.Collections.Concurrent.ConcurrentDictionary<(Guid Task, Guid Agent), DateTimeOffset> _until = new();

    /// <inheritdoc />
    public Task ExcludeAsync(Guid taskId, Guid agentId, DateTimeOffset until, CancellationToken ct)
    {
        _until[(taskId, agentId)] = until;
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task<IReadOnlySet<(Guid TaskId, Guid AgentId)>> ListActiveAsync(DateTimeOffset now, CancellationToken ct)
    {
        IReadOnlySet<(Guid TaskId, Guid AgentId)> active = _until.Where(p => p.Value > now).Select(p => p.Key).ToHashSet();
        return Task.FromResult(active);
    }
}
