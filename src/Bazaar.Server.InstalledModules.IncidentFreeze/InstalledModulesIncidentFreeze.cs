using System.Collections.Concurrent;
using Bazaar.InstalledModules;
using Bazaar.Server.Kodo.Incidents;

namespace Bazaar.Server.InstalledModules.IncidentFreeze;

/// <summary>
/// The install set's part of the Kodo incident freeze (doc 46 section 16.3 item 2: module installs are blocked). While an incident is open
/// every install, uninstall and selection change is refused and the preview says <see cref="Reason"/>; nothing is committed. It is both the
/// <see cref="IKodoFreezeListener"/> the incident module calls and the <see cref="IInstalledModulesGate"/> the install service asks, over
/// one in-memory set of open incident ids. Applying and releasing are idempotent. Reading the install set is never held. The set is rebuilt
/// after a restart by the incident module's recovery pass.
/// </summary>
public sealed class InstalledModulesIncidentFreeze : IKodoFreezeListener, IInstalledModulesGate
{
    /// <summary>The refusal reason, a code and never content.</summary>
    public const string Reason = "kodo_incident_freeze";

    private readonly ConcurrentDictionary<string, byte> _open = new(StringComparer.Ordinal);

    /// <inheritdoc />
    public string Name => "installed-modules.change";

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
    public string? Refusal() => IsFrozen ? Reason : null;
}
