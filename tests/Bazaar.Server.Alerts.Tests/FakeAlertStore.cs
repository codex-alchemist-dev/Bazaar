using Bazaar.Server.Alerts;

namespace Bazaar.Server.Alerts.Tests;

/// <summary>Test-only in-memory store with the Postgres store's contract: one live alert per fingerprint, append-only events.</summary>
internal sealed class FakeAlertStore : IAlertStore
{
    public Dictionary<Guid, AlertRecord> Alerts { get; } = [];

    public List<AlertEvent> Events { get; } = [];

    public int ConflictsToThrow { get; set; }

    public ValueTask<AlertRecord?> FindOpenByFingerprintAsync(string fingerprint, CancellationToken ct = default) =>
        ValueTask.FromResult(Alerts.Values.FirstOrDefault(a => a.Fingerprint == fingerprint && a.State is not (AlertState.Resolved or AlertState.Expired)));

    public ValueTask<AlertRecord?> GetAsync(Guid alertId, CancellationToken ct = default) => ValueTask.FromResult(Alerts.GetValueOrDefault(alertId));

    public ValueTask SaveAsync(AlertRecord alert, AlertEvent change, CancellationToken ct = default)
    {
        if (ConflictsToThrow > 0)
        {
            ConflictsToThrow--;
            // Simulates another writer taking the fingerprint first.
            Alerts[Guid.NewGuid()] = alert with { AlertId = Guid.NewGuid() };
            throw new AlertConflictException(alert.Fingerprint);
        }

        Alerts[alert.AlertId] = alert;
        Events.Add(change);
        return ValueTask.CompletedTask;
    }

    public ValueTask<IReadOnlyList<AlertRecord>> ListLiveAsync(int limit, CancellationToken ct = default) =>
        ValueTask.FromResult<IReadOnlyList<AlertRecord>>(Alerts.Values.Where(a => a.State is not (AlertState.Resolved or AlertState.Expired)).OrderBy(a => a.OpenedAt).Take(limit).ToList());

    public ValueTask<IReadOnlyList<AlertEvent>> ListEventsAsync(Guid alertId, CancellationToken ct = default) =>
        ValueTask.FromResult<IReadOnlyList<AlertEvent>>(Events.Where(e => e.AlertId == alertId).ToList());
}

internal sealed class RecordingSubscriber : IAlertSubscriber
{
    public List<(AlertRecord Alert, AlertEvent Change)> Seen { get; } = [];

    public bool Throw { get; set; }

    public ValueTask OnAlertChangedAsync(AlertRecord alert, AlertEvent change, CancellationToken ct = default)
    {
        Seen.Add((alert, change));
        return Throw ? throw new InvalidOperationException("boom") : ValueTask.CompletedTask;
    }
}

internal sealed class TestClock(DateTimeOffset start) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = start;

    public override DateTimeOffset GetUtcNow() => Now;
}
