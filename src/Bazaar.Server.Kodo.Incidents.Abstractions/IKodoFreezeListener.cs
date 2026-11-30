namespace Bazaar.Server.Kodo.Incidents;

/// <summary>
/// A module's part of the incident freeze (doc 46 section 16.3 item 2): automatic updates held, configuration changes outside the
/// allowlist refused, agent high-impact actions paused, module installs blocked. A module registers one for what it can hold back; the
/// incident module calls every listener when an incident freezes and again when it closes, so no module is named by Kodo.
/// </summary>
public interface IKodoFreezeListener
{
    /// <summary>A short stable name, used in the journal when the listener fails.</summary>
    string Name { get; }

    /// <summary>Holds back what this module can hold back while <paramref name="incidentId"/> is open. Must be safe to call again.</summary>
    ValueTask ApplyAsync(string incidentId, CancellationToken cancellationToken);

    /// <summary>Lifts the hold. Must be safe to call again and when the hold was never applied.</summary>
    ValueTask ReleaseAsync(string incidentId, CancellationToken cancellationToken);
}
