namespace Bazaar.Server.TeamChat;

/// <summary>
/// Counts the GCs agents start in a UTC day. Process-local, like the Dispatch ledger: a restart forgets it, which can only loosen the cap for the
/// rest of that day (docs/design/93, section 10).
/// </summary>
public sealed class StartLedger(TimeProvider clock)
{
    private readonly object _gate = new();
    private DateOnly _day;
    private readonly Dictionary<Guid, int> _byAgent = [];
    private int _total;

    /// <summary>True and counts the start when both caps have room; false and counts nothing otherwise.</summary>
    public bool TryTake(Guid agentId, int perAgent, int total)
    {
        lock (_gate)
        {
            Roll();
            _byAgent.TryGetValue(agentId, out var mine);
            if (mine >= perAgent || _total >= total)
            {
                return false;
            }

            _byAgent[agentId] = mine + 1;
            _total++;
            return true;
        }
    }

    private readonly HashSet<Guid> _openingPending = [];

    /// <summary>Notes that a chat exists whose opening message was not posted, so a retry of the same call posts it.</summary>
    public void OpeningPending(Guid gcId)
    {
        lock (_gate)
        {
            _openingPending.Add(gcId);
        }
    }

    /// <summary>True once when the chat still needs its opening message.</summary>
    public bool TakeOpening(Guid gcId)
    {
        lock (_gate)
        {
            return _openingPending.Remove(gcId);
        }
    }

    /// <summary>Gives a taken start back, for a call that failed after counting.</summary>
    public void Release(Guid agentId)
    {
        lock (_gate)
        {
            Roll();
            if (_byAgent.TryGetValue(agentId, out var mine) && mine > 0)
            {
                _byAgent[agentId] = mine - 1;
                _total--;
            }
        }
    }

    private void Roll()
    {
        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        if (today != _day)
        {
            _day = today;
            _byAgent.Clear();
            _total = 0;
        }
    }
}
