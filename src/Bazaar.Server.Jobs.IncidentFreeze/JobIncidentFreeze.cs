using System.Collections.Concurrent;
using Bazaar.Server.Kodo.Incidents;
using Cdax.Jobs;

namespace Bazaar.Server.Jobs.IncidentFreeze;

/// <summary>
/// The job queue's part of the Kodo incident freeze (doc 46 section 16.3 item 2). While an incident is open the poller claims nothing, so no
/// background job starts; due jobs wait in the store and run when the last incident exits. It is both the <see cref="IKodoFreezeListener"/>
/// the incident module calls and the <see cref="IJobClaimGate"/> the poller asks, over one in-memory set of open incident ids. Applying and
/// releasing are idempotent. A job already running is not interrupted. The set is rebuilt after a restart by the incident module's recovery pass.
/// </summary>
public sealed class JobIncidentFreeze : IKodoFreezeListener, IJobClaimGate
{
    private readonly ConcurrentDictionary<string, byte> _open = new(StringComparer.Ordinal);

    /// <inheritdoc />
    public string Name => "jobs.claim";

    /// <summary>True while at least one incident holds the freeze.</summary>
    public bool IsFrozen => !_open.IsEmpty;

    /// <inheritdoc />
    public ValueTask ApplyAsync(string incidentId, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(incidentId);
        _open[incidentId] = 0;
        return ValueTask.CompletedTask;
    }

    /// <inheritdoc />
    public ValueTask ReleaseAsync(string incidentId, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(incidentId);
        _open.TryRemove(incidentId, out _);
        return ValueTask.CompletedTask;
    }

    /// <inheritdoc />
    public ValueTask<bool> MayClaimAsync(CancellationToken ct) => ValueTask.FromResult(!IsFrozen);
}
