using System.Collections.Concurrent;
using Bazaar.Server.VmEnvironment.Abstractions;

namespace Bazaar.Server.VmEnvironment;

/// <summary>The default wait list store: process-local. With it a restart forgets the waiting agents (the Postgres provider keeps them).</summary>
public sealed class InMemoryEnvironmentWaitlistStore : IEnvironmentWaitlistStore
{
    private readonly ConcurrentDictionary<Guid, int> _passes = new();

    /// <inheritdoc />
    public Task EnqueueAsync(Guid agentId, CancellationToken ct)
    {
        _passes[agentId] = 0;
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<Guid>> ListPendingAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<Guid>>([.. _passes.Keys]);

    /// <inheritdoc />
    public Task<bool> CountPassAsync(Guid agentId, int maxPasses, CancellationToken ct)
    {
        if (!_passes.TryGetValue(agentId, out var used))
            return Task.FromResult(false);
        if (used + 1 >= maxPasses)
        {
            _passes.TryRemove(agentId, out _);
            return Task.FromResult(false);
        }

        _passes[agentId] = used + 1;
        return Task.FromResult(true);
    }

    /// <inheritdoc />
    public Task RemoveAsync(Guid agentId, CancellationToken ct)
    {
        _passes.TryRemove(agentId, out _);
        return Task.CompletedTask;
    }
}
