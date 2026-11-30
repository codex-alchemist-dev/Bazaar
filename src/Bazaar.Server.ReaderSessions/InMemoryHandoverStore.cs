using System.Collections.Concurrent;
using Bazaar.Server.Security.Readers;

namespace Bazaar.Server.ReaderSessions;

/// <summary>In-memory hand-over rows. The default when no provider is composed; rows are lost on restart (the Postgres provider keeps them).</summary>
public sealed class InMemoryHandoverStore : IHandoverStore
{
    private readonly ConcurrentDictionary<Guid, HandoverRecord> _rows = new();

    /// <inheritdoc />
    public Task SaveAsync(HandoverRecord record, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(record);
        if (!_rows.TryAdd(record.HandoverId, record))
        {
            throw new InvalidOperationException("A hand-over with that id is already stored.");
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task<HandoverRecord?> GetAsync(Guid handoverId, CancellationToken ct) =>
        Task.FromResult(_rows.TryGetValue(handoverId, out var row) ? row : null);

    /// <inheritdoc />
    public Task<bool> ReleaseAsync(Guid handoverId, OwnerPrincipal owner, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(owner);
        while (_rows.TryGetValue(handoverId, out var row) && row.Status == HandoverStatus.Quarantined)
        {
            if (_rows.TryUpdate(handoverId, row with { Status = HandoverStatus.Released }, row))
            {
                return Task.FromResult(true);
            }
        }

        return Task.FromResult(false);
    }
}
