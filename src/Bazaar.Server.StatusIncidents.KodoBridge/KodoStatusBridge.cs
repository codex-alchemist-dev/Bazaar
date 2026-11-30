using System.Security.Cryptography;
using System.Text;
using Bazaar.Server.Kodo;
using Bazaar.Server.StatusIncidents.Abstractions;
using Cdax.Kodo.Contracts;

namespace Bazaar.Server.StatusIncidents.KodoBridge;

/// <summary>
/// Turns Kodo's read-only status snapshot into the two consumer-side ports of the status module (doc 77 sections 4.1, 6.2 and 8.2):
/// component signals (<see cref="IPublicStatusSource"/>) and incident suggestions (<see cref="IIncidentSuggestionSource"/>).
/// Kodo detects and journals; this bridge only reads. It never exits an incident (that stays human, with step-up, doc 46 section 16.3).
/// A suggestion carries categories, a severity and a fingerprint only: no Kodo title, cause code, timeline entry or probe text is
/// copied, because those are internal and may carry untrusted content (doc 77 section 6.2, doc 15 taint).
/// </summary>
/// <remarks>
/// Silence is never read as health. A disabled Kodo, no snapshot yet, or a snapshot older than <see cref="KodoAdminViews.DefaultStaleAfter"/>
/// gives no signal (the aggregator then shows the component as degraded with "status unknown") and no suggestion, and in particular never
/// a "resolved" suggestion. Kodo's incident mode (overall state <c>frozen</c>) is the only incident Kodo's snapshot exposes, so it is the
/// one the bridge maps (the same derivation as <see cref="KodoAdminViews"/>).
/// </remarks>
public sealed class KodoStatusBridge(IKodoStatusSource kodo, TimeProvider clock) : IPublicStatusSource, IIncidentSuggestionSource
{
    /// <summary>The internal reference of the one incident the snapshot derives. It never leaves the server (doc 77 section 6.2).</summary>
    public const string IncidentRef = KodoAdminViews.IncidentModeId;

    private readonly object _gate = new();
    private IReadOnlyList<string>? _lastCategories;
    private IncidentImpact _lastSeverity = IncidentImpact.Major;

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<ComponentSignal>> ReadSignalsAsync(CancellationToken ct)
    {
        var snapshot = Fresh();
        if (snapshot is null)
        {
            return ValueTask.FromResult<IReadOnlyList<ComponentSignal>>([]);
        }

        var at = snapshot.Status.AsOf;
        IReadOnlyList<ComponentSignal> signals = snapshot.Components
            .Select(c => new ComponentSignal(ComponentSourceKinds.KodoCategory, c.Id, MapState(c.State), at))
            .ToList();
        return ValueTask.FromResult(signals);
    }

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<IncidentSuggestion>> ReadSuggestionsAsync(CancellationToken ct)
    {
        var snapshot = Fresh();
        if (snapshot is null)
        {
            return ValueTask.FromResult<IReadOnlyList<IncidentSuggestion>>([]);
        }

        var fingerprint = Fingerprint();
        lock (_gate)
        {
            if (string.Equals(snapshot.Status.State, "frozen", StringComparison.OrdinalIgnoreCase))
            {
                var affected = snapshot.Components
                    .Where(c => MapState(c.State) != SignalState.Operational)
                    .Select(c => c.Id)
                    .Order(StringComparer.Ordinal)
                    .ToList();
                _lastCategories = affected;
                _lastSeverity = Severity(snapshot);
                return ValueTask.FromResult<IReadOnlyList<IncidentSuggestion>>(
                    [new IncidentSuggestion(fingerprint, IncidentRef, _lastSeverity, affected, Resolved: false)]);
            }

            // Left incident mode: suggest "resolved" for the categories the open suggestion named. Re-emitting is idempotent in the
            // status module, so a failed or delayed handling is retried on the next tick. After a restart nothing is remembered and
            // the resolved note is not suggested (a human posts it).
            return ValueTask.FromResult<IReadOnlyList<IncidentSuggestion>>(_lastCategories is { Count: > 0 } last
                ? [new IncidentSuggestion(fingerprint, IncidentRef, _lastSeverity, last, Resolved: true)]
                : []);
        }
    }

    /// <summary>Kodo wire colour to a signal (doc 77 section 8.2). Anything unrecognised is unknown, never operational.</summary>
    public static SignalState MapState(string? wire) => wire?.Trim().ToLowerInvariant() switch
    {
        "green" => SignalState.Operational,
        "amber" => SignalState.Degraded,
        "red" => SignalState.Outage,
        _ => SignalState.Unknown,
    };

    private static IncidentImpact Severity(KodoStatusSnapshotDto snapshot)
    {
        var anyRed = snapshot.Components.Any(c => MapState(c.State) == SignalState.Outage);
        var underlyingFailing = string.Equals(snapshot.Status.UnderlyingState, "failing", StringComparison.OrdinalIgnoreCase);
        if (anyRed && underlyingFailing)
        {
            return IncidentImpact.Critical;
        }

        return anyRed || underlyingFailing ? IncidentImpact.Major : IncidentImpact.Minor;
    }

    private static string Fingerprint() =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes("kodo-incident:" + IncidentRef)));

    private KodoStatusSnapshotDto? Fresh()
    {
        if (!kodo.Enabled || kodo.Latest is not { } snapshot)
        {
            return null;
        }

        return clock.GetUtcNow() - snapshot.Status.AsOf > KodoAdminViews.DefaultStaleAfter ? null : snapshot;
    }
}
