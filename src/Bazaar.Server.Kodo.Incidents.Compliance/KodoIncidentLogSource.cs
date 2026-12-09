using Bazaar.Server.Compliance;

namespace Bazaar.Server.Kodo.Incidents.Compliance;

/// <summary>
/// The compliance report's incident log (doc 48 section 12): the Kodo incident log (doc 46 section 16.3), which hold every incident-mode
/// entry with its severity, opening time and phase. Counts only: titles, causes, openers and evidence never leave this class. An incident is
/// counted in the range when its opening time is at or after <c>from</c> and before <c>until</c>; it is still open until it is resolved or closed.
/// </summary>
public sealed class KodoIncidentLogSource(IIncidentLogReader reader) : IIncidentLogSource
{
    /// <inheritdoc />
    public async Task<IncidentLogSummary> SummariseAsync(DateTimeOffset from, DateTimeOffset until, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(reader);
        var total = 0;
        var open = 0;
        var bySeverity = new Dictionary<string, int>(StringComparer.Ordinal);
        await foreach (var entry in reader.ReadAllAsync(ct).ConfigureAwait(false))
        {
            if (entry.OpenedAt < from || entry.OpenedAt >= until)
                continue;
            total++;
            if (entry.IsOpen)
                open++;
            bySeverity[entry.Severity] = bySeverity.GetValueOrDefault(entry.Severity) + 1;
        }

        return new IncidentLogSummary(total, open, bySeverity);
    }
}
