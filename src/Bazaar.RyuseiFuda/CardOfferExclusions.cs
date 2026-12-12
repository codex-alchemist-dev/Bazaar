namespace Bazaar.RyuseiFuda;

/// <summary>
/// A short-lived note that an agent should not be offered a card again (docs/design/12, "Resume of stalled In progress cards" [PROPOSED]).
/// The stalled-card timeout writes it when it hands a card back to Ready; Dispatch reads it before an offer. In memory: a restart forgets it.
/// </summary>
public interface ICardOfferExclusions
{
    /// <summary>Keeps <paramref name="agentId"/> from being offered <paramref name="taskId"/> until <paramref name="until"/>.</summary>
    void Exclude(Guid taskId, Guid agentId, DateTimeOffset until);

    /// <summary>Whether the agent is excluded from the card at <paramref name="now"/>.</summary>
    bool IsExcluded(Guid taskId, Guid agentId, DateTimeOffset now);
}

/// <summary>The in-memory <see cref="ICardOfferExclusions"/>.</summary>
public sealed class CardOfferExclusions : ICardOfferExclusions
{
    private readonly System.Collections.Concurrent.ConcurrentDictionary<(Guid Task, Guid Agent), DateTimeOffset> _until = new();

    /// <inheritdoc />
    public void Exclude(Guid taskId, Guid agentId, DateTimeOffset until) => _until[(taskId, agentId)] = until;

    /// <inheritdoc />
    public bool IsExcluded(Guid taskId, Guid agentId, DateTimeOffset now)
    {
        if (!_until.TryGetValue((taskId, agentId), out var until))
        {
            return false;
        }

        if (until > now)
        {
            return true;
        }

        _until.TryRemove((taskId, agentId), out _);
        return false;
    }
}
