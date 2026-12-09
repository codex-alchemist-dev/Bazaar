namespace Bazaar.Server.Kodo.Incidents;

/// <summary>One incident as the compliance counts need it: when it opened, its severity name and whether it is still open. No title, cause or actor.</summary>
/// <param name="OpenedAt">When the incident was opened.</param>
/// <param name="Severity">The severity name (<c>Info</c>, <c>Warning</c> or <c>Critical</c>).</param>
/// <param name="IsOpen">False once the incident is resolved or closed.</param>
public sealed record IncidentLogEntry(DateTimeOffset OpenedAt, string Severity, bool IsOpen);

/// <summary>Reads the incident log as count facts (doc 46 section 16.3). An implementation fails closed: a record it cannot read throws, it is never skipped.</summary>
public interface IIncidentLogReader
{
    /// <summary>Every incident, in incident-number order.</summary>
    IAsyncEnumerable<IncidentLogEntry> ReadAllAsync(CancellationToken ct = default);
}
