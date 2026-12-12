namespace Bazaar.Server.Constellation.Memory.Consolidation.Fakes;

/// <summary>In-memory <see cref="IConsolidationCursor"/> for tests.</summary>
public sealed class InMemoryConsolidationCursor : IConsolidationCursor
{
    private readonly object _sync = new();
    private readonly Dictionary<string, string> _cursors = new(StringComparer.Ordinal);

    /// <inheritdoc />
    public Task<string?> GetAsync(string agentId, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrEmpty(agentId);
        lock (_sync)
        {
            return Task.FromResult(_cursors.GetValueOrDefault(agentId));
        }
    }

    /// <inheritdoc />
    public Task AdvanceAsync(string agentId, string episodeId, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrEmpty(agentId);
        ArgumentException.ThrowIfNullOrEmpty(episodeId);
        lock (_sync)
        {
            if (!_cursors.TryGetValue(agentId, out var current) || string.CompareOrdinal(episodeId, current) > 0)
            {
                _cursors[agentId] = episodeId;
            }
        }

        return Task.CompletedTask;
    }
}
