using Bazaar.Server.Security.Audit;
using Cdax.Kodo.Rings;

namespace Bazaar.Server.Rollout.Tests;

/// <summary>An in-test store with the same compare-and-set rules as the Postgres one.</summary>
internal sealed class FakeStore : IRolloutStore
{
    private readonly Dictionary<string, RolloutRecord> _rows = new(StringComparer.Ordinal);

    internal bool Down { get; set; }

    internal RolloutRecord Row(string id) => _rows[id];

    public ValueTask<RolloutRecord?> GetAsync(string releaseId, CancellationToken cancellationToken)
    {
        Check();
        return ValueTask.FromResult(_rows.GetValueOrDefault(releaseId));
    }

    public ValueTask<bool> TryInsertAsync(RolloutRecord record, CancellationToken cancellationToken)
    {
        Check();
        return ValueTask.FromResult(_rows.TryAdd(record.ReleaseId, record with { Revision = 1 }));
    }

    public ValueTask<bool> TryReplaceAsync(RolloutRecord record, long expectedRevision, CancellationToken cancellationToken)
    {
        Check();
        if (!_rows.TryGetValue(record.ReleaseId, out RolloutRecord? current) || current.Revision != expectedRevision)
        {
            return ValueTask.FromResult(false);
        }

        _rows[record.ReleaseId] = record with { Revision = expectedRevision + 1 };
        return ValueTask.FromResult(true);
    }

    public ValueTask<IReadOnlyList<RolloutRecord>> ListNeedingAttentionAsync(CancellationToken cancellationToken)
    {
        Check();
        return ValueTask.FromResult<IReadOnlyList<RolloutRecord>>([.. _rows.Values.Where(r => r.Status == RolloutStatuses.Rolling || (r.Status == RolloutStatuses.Halted && (!r.HaltAlerted || r.RollbackPending)))]);
    }

    public ValueTask<IReadOnlyList<RolloutRecord>> ListByVersionAsync(string version, CancellationToken cancellationToken)
    {
        Check();
        return ValueTask.FromResult<IReadOnlyList<RolloutRecord>>([.. _rows.Values.Where(r => r.Version == version)]);
    }

    public ValueTask<RolloutRecord?> GetLatestCompleteAsync(string channel, string excludeReleaseId, CancellationToken cancellationToken)
    {
        Check();
        return ValueTask.FromResult(_rows.Values.Where(r => r.Channel == channel && r.Status == RolloutStatuses.Complete && r.ReleaseId != excludeReleaseId).OrderByDescending(r => r.StatusChangedAt).FirstOrDefault());
    }

    public ValueTask<IReadOnlyList<RolloutRecord>> ListRecentAsync(int limit, CancellationToken cancellationToken)
    {
        Check();
        return ValueTask.FromResult<IReadOnlyList<RolloutRecord>>([.. _rows.Values.Take(limit)]);
    }

    private void Check()
    {
        if (Down)
        {
            throw new IOException("down");
        }
    }
}

/// <summary>Cohort source that returns what the test set, per version.</summary>
internal sealed class FakeSignals : ICohortSignalSource
{
    internal Func<string, string, DateTimeOffset, DateTimeOffset, RolloutCohortReport?> Cohort { get; set; } = (_, _, _, _) => null;

    internal Func<string, string, DateTimeOffset, DateTimeOffset, RolloutCohortReport?> Baseline { get; set; } = (_, _, _, _) => null;

    public ValueTask<RolloutCohortReport?> GetCohortAsync(string version, string channel, string ring, DateTimeOffset windowStart, DateTimeOffset windowEnd, CancellationToken cancellationToken) =>
        ValueTask.FromResult(Cohort(version, ring, windowStart, windowEnd));

    public ValueTask<RolloutCohortReport?> GetBaselineAsync(string baselineVersion, string channel, string ring, DateTimeOffset windowStart, DateTimeOffset windowEnd, CancellationToken cancellationToken) =>
        ValueTask.FromResult(Baseline(baselineVersion, ring, windowStart, windowEnd));

    /// <summary>A cohort with plenty of devices and sessions and nothing wrong.</summary>
    internal static RolloutCohortReport Healthy(string version, string ring, DateTimeOffset start, DateTimeOffset end) =>
        new(version, ring, start, end, 10, 5000, 1, 10, 1000, 5, [], 0.5m, 20, 0, 0, 0, []);

    internal static RolloutCohortReport WithRedProbe(string version, string ring, DateTimeOffset start, DateTimeOffset end) =>
        Healthy(version, ring, start, end) with { RedCriticalProbes = ["db.primary"] };
}

internal sealed class FakeAlerts : IRolloutAlertSink
{
    internal List<RolloutAlert> Sent { get; } = [];

    internal bool Fail { get; set; }

    public ValueTask SendAsync(RolloutAlert alert, CancellationToken cancellationToken)
    {
        if (Fail)
        {
            throw new InvalidOperationException("sink down");
        }

        Sent.Add(alert);
        return ValueTask.CompletedTask;
    }
}

internal sealed class FakeAudit : IAuditLog
{
    internal List<AuditEntry> Entries { get; } = [];

    public Task AppendAsync(AuditEntry e, CancellationToken ct = default)
    {
        Entries.Add(e);
        return Task.CompletedTask;
    }
}

/// <summary>A resume gate whose answer the test sets. It records the request it saw.</summary>
internal sealed class FakeResumeGate : IRingResumeGate
{
    internal RingResumeRequest? Seen { get; private set; }

    internal string? Refusal { get; set; } = "approval_pending";

    public ValueTask<RingResumeResult> RequestResumeAsync(RingResumeRequest request, CancellationToken cancellationToken)
    {
        Seen = request;
        return ValueTask.FromResult(Refusal is null
            ? new RingResumeResult(true, null, "appr-1", request.Decision.Digest)
            : new RingResumeResult(false, Refusal, null, request.Decision.Digest));
    }
}

internal sealed class FakeMembership : IRingMembership
{
    internal Dictionary<string, string> Rings { get; } = new(StringComparer.Ordinal);

    public string RingFor(string releaseId, string installId) => Rings.GetValueOrDefault(installId, "broad");
}

internal sealed class FakeRollback : IRolloutRollbackRequester
{
    internal List<RolloutRollbackRequest> Requests { get; } = [];

    internal RolloutRollbackOutcome Answer { get; set; } = RolloutRollbackOutcome.Accepted;

    internal bool Throw { get; set; }

    public ValueTask<RolloutRollbackOutcome> RequestRollbackAsync(RolloutRollbackRequest request, CancellationToken cancellationToken)
    {
        Requests.Add(request);
        return Throw ? throw new InvalidOperationException("down") : ValueTask.FromResult(Answer);
    }
}
