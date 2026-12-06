using System.Collections.Concurrent;
using Bazaar.Server.Kodo.Incidents;
using Bazaar.Server.Settings;

namespace Bazaar.Server.Settings.IncidentFreeze;

/// <summary>
/// The settings store's part of the Kodo incident freeze (doc 46 section 16.3 item 2). While an incident is open every setting write is
/// refused, except for a key on the incident allowlist (<c>Bazaar:Kodo:Incidents:ConfigAllowlist</c>, empty by default). A refused write
/// stores nothing and is audited as rejected with the reason <see cref="Reason"/>. It is both the <see cref="IKodoFreezeListener"/> the
/// incident module calls and the <see cref="ISettingWriteGate"/> the store asks, over one in-memory set of open incident ids. Applying and
/// releasing are idempotent. Reads are never held. The set is rebuilt after a restart by the incident module's recovery pass.
/// </summary>
public sealed class SettingIncidentFreeze(Func<IReadOnlySet<string>>? allowlist = null) : IKodoFreezeListener, ISettingWriteGate
{
    /// <summary>The refusal reason, a code and never content.</summary>
    public const string Reason = "kodo_incident_freeze";

    private readonly ConcurrentDictionary<string, byte> _open = new(StringComparer.Ordinal);

    /// <inheritdoc />
    public string Name => "settings.write";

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
    public ValueTask<string?> RefusalAsync(string key, string actorId, CancellationToken cancellationToken)
    {
        if (!IsFrozen || (allowlist?.Invoke() is { } allowed && allowed.Contains(key)))
        {
            return ValueTask.FromResult<string?>(null);
        }

        return ValueTask.FromResult<string?>(Reason);
    }
}
