namespace Bazaar.Server.Reputation;

/// <summary>Reads the newest outcome scores for one agent and tag, for the Psych Ward watcher (doc 26, section 1).</summary>
public interface IOutcomeWindowSource
{
    /// <summary>
    /// Returns the x values (0 = failed, 1 = good) of the agent's newest outcomes on the tag, newest first, at most <paramref name="limit"/> of them.
    /// </summary>
    Task<IReadOnlyList<decimal>> ReadRecentAsync(string agentId, string tag, int limit, CancellationToken cancellationToken);
}
