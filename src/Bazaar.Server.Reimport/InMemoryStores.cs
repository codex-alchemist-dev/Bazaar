using System.Collections.Concurrent;
using Cdax.Core;

namespace Bazaar.Server.Reimport;

/// <summary>In-memory <see cref="ISnapshotStore"/> for tests and Development. A Postgres store over <c>reimport_snapshot</c> is not built yet.</summary>
public sealed class InMemorySnapshotStore : ISnapshotStore
{
    private readonly ConcurrentDictionary<Guid, ReimportSnapshot> _byToken = new();

    /// <inheritdoc />
    public ValueTask PutAsync(ReimportSnapshot snapshot, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (snapshot.TokenId is { } token)
        {
            _byToken[token] = snapshot;
        }

        return ValueTask.CompletedTask;
    }

    /// <inheritdoc />
    public ValueTask<ReimportSnapshot?> GetByTokenAsync(Guid tokenId, CancellationToken ct) =>
        ValueTask.FromResult(_byToken.TryGetValue(tokenId, out var s) ? s : null);
}

/// <summary>In-memory <see cref="IReimportSessionStore"/> for tests and Development. A Postgres store over the <c>reimport</c> tables is not built yet.</summary>
public sealed class InMemoryReimportSessionStore : IReimportSessionStore
{
    private readonly object _gate = new();
    private readonly Dictionary<Guid, ReimportSession> _sessions = [];
    private readonly Dictionary<Guid, ReimportConflict> _conflicts = [];
    private readonly Dictionary<Guid, IReadOnlyList<PendingWrite>> _pending = [];

    /// <inheritdoc />
    public ValueTask SaveSessionAsync(ReimportSession session, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(session);
        lock (_gate)
        {
            _sessions[session.SessionId] = session with { Conflicts = [] };
        }

        return ValueTask.CompletedTask;
    }

    /// <inheritdoc />
    public ValueTask<ReimportSession?> GetSessionAsync(Guid sessionId, CancellationToken ct)
    {
        lock (_gate)
        {
            return ValueTask.FromResult(_sessions.TryGetValue(sessionId, out var s) ? s : null);
        }
    }

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<ReimportSession>> ListOpenAsync(Principal submittedBy, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(submittedBy);
        lock (_gate)
        {
            IReadOnlyList<ReimportSession> list = [.. _sessions.Values
                .Where(s => s.SubmittedBy == submittedBy && s.State is ReimportSessionState.Diffed or ReimportSessionState.AwaitingReview)
                .OrderByDescending(s => s.CreatedAt)];
            return ValueTask.FromResult(list);
        }
    }

    /// <inheritdoc />
    public ValueTask SaveConflictsAsync(IReadOnlyList<ReimportConflict> conflicts, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(conflicts);
        lock (_gate)
        {
            foreach (var c in conflicts)
            {
                _conflicts[c.ConflictId] = c;
            }
        }

        return ValueTask.CompletedTask;
    }

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<ReimportConflict>> ListConflictsAsync(Guid sessionId, CancellationToken ct)
    {
        lock (_gate)
        {
            IReadOnlyList<ReimportConflict> list = [.. _conflicts.Values.Where(c => c.SessionId == sessionId)
                .OrderBy(c => c.TargetKind, StringComparer.Ordinal).ThenBy(c => c.TargetId, StringComparer.Ordinal).ThenBy(c => c.Field, StringComparer.Ordinal)];
            return ValueTask.FromResult(list);
        }
    }

    /// <inheritdoc />
    public ValueTask<ReimportConflict?> GetConflictAsync(Guid conflictId, CancellationToken ct)
    {
        lock (_gate)
        {
            return ValueTask.FromResult(_conflicts.TryGetValue(conflictId, out var c) ? c : null);
        }
    }

    /// <inheritdoc />
    public ValueTask SavePendingAsync(Guid sessionId, IReadOnlyList<PendingWrite> pending, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(pending);
        lock (_gate)
        {
            _pending[sessionId] = [.. pending];
        }

        return ValueTask.CompletedTask;
    }

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<PendingWrite>> ListPendingAsync(Guid sessionId, CancellationToken ct)
    {
        lock (_gate)
        {
            return ValueTask.FromResult(_pending.TryGetValue(sessionId, out var p) ? p : []);
        }
    }
}
