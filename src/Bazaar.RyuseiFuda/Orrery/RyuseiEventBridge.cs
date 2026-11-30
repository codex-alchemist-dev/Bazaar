namespace Bazaar.RyuseiFuda.Orrery;

/// <summary>What one event did to the triggers it matched.</summary>
/// <param name="Fired">Event triggers that wrote a fire row: woke, skipped or refused by a guard (one row each).</param>
/// <param name="Armed">Watchers whose next fire time was set by this event.</param>
/// <param name="Expired">Triggers that expired by time, or whose targets are all gone.</param>
public sealed record RyuseiBridgeResult(int Fired, int Armed, int Expired);

/// <summary>
/// The RyuseiFuda event bridge (doc 38, WP-R6). For one event it has <see cref="IRyuseiEventStore"/> lock the active event and watcher
/// triggers that could match (in one project, or every project for a GC-sourced event), apply the predicate, and write the result in
/// one transaction. An event trigger fires on its first match. A watcher is armed with its debounce deadline, and the scheduler tick
/// fires it when that deadline passes. After the commit this class calls the Psych Ward hook and emits the Observatory events.
/// </summary>
/// <remarks>
/// The bridge takes an already-mapped <see cref="RyuseiEventEnvelope"/>. Reading the source rows and mapping them is the
/// listener's job (<see cref="RyuseiEventListener"/>), which keeps this class free of channel details.
/// </remarks>
public sealed class RyuseiEventBridge
{
    private readonly IRyuseiEventStore _store;
    private readonly IRyuseiLimitsSource _limits;
    private readonly IRyuseiObservatory _observatory;
    private readonly IPsychWardAdmission _ward;

    /// <param name="limits">The configured guards an event wake passes (doc 38). Null uses the shipped defaults, never no guards.</param>
    /// <param name="observatory">The Observatory sink (doc 23). Null emits nothing.</param>
    /// <param name="ward">The Psych Ward hook for guard trips (doc 38, WP-R8). Null admits nobody, as the tick does by default.</param>
    public RyuseiEventBridge(
        IRyuseiEventStore store,
        IRyuseiLimitsSource? limits = null,
        IRyuseiObservatory? observatory = null,
        IPsychWardAdmission? ward = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        _store = store;
        _limits = limits ?? new FixedRyuseiLimitsSource(new RyuseiLimits());
        _observatory = observatory ?? NullRyuseiObservatory.Instance;
        _ward = ward ?? new UnavailablePsychWardAdmission();
    }

    /// <summary>Applies one event to every matching active event and watcher trigger. Commits once.</summary>
    public async Task<RyuseiBridgeResult> HandleAsync(RyuseiEventEnvelope evt, DateTimeOffset now, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(evt);

        var limits = await _limits.GetAsync(ct).ConfigureAwait(false);
        var applied = await _store.ApplyAsync(evt, now, limits, ct).ConfigureAwait(false);

        // The Psych Ward hook and the fires run after the commit, as in the tick: a trip and its pause are already durable.
        foreach (var admission in applied.Admissions)
        {
            await _ward.AdmitAsync(admission, ct).ConfigureAwait(false);
        }

        // Fires go out only after the commit, as in the tick (doc 38, Observability).
        await RyuseiObservatoryEvents.EmitAsync(_observatory, applied.Observed, ct).ConfigureAwait(false);
        return applied.Counts;
    }
}
