using Cdax.Core;

namespace Bazaar.Server.ArchiveSync;

/// <summary>In-memory <see cref="IArchiveTargetStore"/> for tests and Development. A Postgres store over <c>archive_sync_target</c> is not built yet.</summary>
public sealed class InMemoryArchiveTargetStore : IArchiveTargetStore
{
    private readonly object _gate = new();
    private readonly Dictionary<string, ArchiveTargetState> _rows = new(StringComparer.Ordinal);

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<ArchiveTargetState>> ListAsync(CancellationToken ct)
    {
        lock (_gate)
        {
            return ValueTask.FromResult<IReadOnlyList<ArchiveTargetState>>([.. _rows.Values.OrderBy(r => r.TargetId, StringComparer.Ordinal)]);
        }
    }

    /// <inheritdoc />
    public ValueTask<ArchiveTargetState?> GetAsync(string targetId, CancellationToken ct)
    {
        lock (_gate)
        {
            return ValueTask.FromResult(_rows.TryGetValue(targetId, out var s) ? s : null);
        }
    }

    /// <inheritdoc />
    public ValueTask SaveAsync(ArchiveTargetState state, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(state);
        lock (_gate)
        {
            _rows[state.TargetId] = state;
        }

        return ValueTask.CompletedTask;
    }

    /// <inheritdoc />
    public ValueTask PauseAsync(string targetId, string reason, CancellationToken ct)
    {
        lock (_gate)
        {
            if (_rows.TryGetValue(targetId, out var s))
            {
                _rows[targetId] = s with { PausedReason = reason };
            }
        }

        return ValueTask.CompletedTask;
    }

    /// <inheritdoc />
    public ValueTask ResumeAsync(string targetId, Principal operatorPrincipal, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(operatorPrincipal);
        lock (_gate)
        {
            if (_rows.TryGetValue(targetId, out var s))
            {
                _rows[targetId] = s with { PausedReason = null };
            }
        }

        return ValueTask.CompletedTask;
    }
}

/// <summary>In-memory <see cref="ISyncCursorStore"/>. A Postgres store over <c>archive_sync_cursor</c> is not built yet.</summary>
public sealed class InMemorySyncCursorStore : ISyncCursorStore
{
    private readonly object _gate = new();
    private readonly Dictionary<(string, string), SyncCursor> _rows = [];

    /// <inheritdoc />
    public ValueTask<SyncCursor?> GetAsync(string targetId, string stream, CancellationToken ct)
    {
        lock (_gate)
        {
            return ValueTask.FromResult(_rows.TryGetValue((targetId, stream), out var c) ? c : null);
        }
    }

    /// <inheritdoc />
    public ValueTask AdvanceAsync(SyncCursor cursor, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(cursor);
        lock (_gate)
        {
            if (!_rows.TryGetValue((cursor.TargetId, cursor.Stream), out var existing) || existing.ConfirmedAt <= cursor.ConfirmedAt)
            {
                _rows[(cursor.TargetId, cursor.Stream)] = cursor;
            }
        }

        return ValueTask.CompletedTask;
    }
}

/// <summary>In-memory <see cref="IArchiveManifestStore"/>. A Postgres store over <c>archive_sync_manifest</c> is not built yet.</summary>
public sealed class InMemoryArchiveManifestStore : IArchiveManifestStore
{
    private readonly object _gate = new();
    private readonly Dictionary<(string, string), ManifestEntry> _rows = [];

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<ManifestEntry>> ListAsync(string targetId, CancellationToken ct)
    {
        lock (_gate)
        {
            return ValueTask.FromResult<IReadOnlyList<ManifestEntry>>([.. _rows.Values.Where(e => e.TargetId == targetId).OrderBy(e => e.ObjectKey, StringComparer.Ordinal)]);
        }
    }

    /// <inheritdoc />
    public ValueTask UpsertAsync(ManifestEntry entry, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(entry);
        lock (_gate)
        {
            _rows[(entry.TargetId, entry.ObjectKey)] = entry;
        }

        return ValueTask.CompletedTask;
    }

    /// <inheritdoc />
    public ValueTask RemoveAsync(string targetId, string objectKey, CancellationToken ct)
    {
        lock (_gate)
        {
            _rows.Remove((targetId, objectKey));
        }

        return ValueTask.CompletedTask;
    }
}

/// <summary>In-memory <see cref="IArchiveSnapshotMap"/>. A Postgres store over <c>archive_sync_snapshot</c> is not built yet.</summary>
public sealed class InMemoryArchiveSnapshotMap : IArchiveSnapshotMap
{
    private readonly object _gate = new();
    private readonly Dictionary<string, IReadOnlyDictionary<string, string>> _rows = new(StringComparer.Ordinal);

    /// <inheritdoc />
    public ValueTask PutAsync(string snapshotId, IReadOnlyDictionary<string, string> perTarget, CancellationToken ct)
    {
        lock (_gate)
        {
            _rows[snapshotId] = new Dictionary<string, string>(perTarget, StringComparer.Ordinal);
        }

        return ValueTask.CompletedTask;
    }

    /// <inheritdoc />
    public ValueTask<IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>>> ListAsync(CancellationToken ct)
    {
        lock (_gate)
        {
            return ValueTask.FromResult<IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>>>(
                new Dictionary<string, IReadOnlyDictionary<string, string>>(_rows, StringComparer.Ordinal));
        }
    }
}
