namespace Bazaar.Server.Agents.Recovery;

/// <summary>Default runner: calls the doc 06 recovery directly. Concurrent passes (this sweep and the <c>agent.lease_recovery</c> job) are serialised in process.</summary>
public sealed class LeaseRecoveryRunner(IAgentLeaseRecovery recovery) : ILeaseRecoveryRunner
{
    // The Postgres lease recovery takes no advisory lock. Its DELETE ... RETURNING row-locks expired leases, so a second concurrent pass would be
    // correct anyway (it blocks on the locked rows, then finds them gone); this gate only avoids the wasted contention.
    private static readonly SemaphoreSlim _gate = new(1, 1);

    public async Task<LeaseRecoveryReport> RecoverAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await recovery.RecoverExpiredAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }
}

public sealed class RecoveryHookOptions
{
    public const string SectionName = "Bazaar:RecoveryHook";

    /// <summary>Upper bound for the shutdown checkpoint. Default matches <c>host.shutdown_timeout_seconds</c> (20).</summary>
    public TimeSpan ShutdownTimeout { get; set; } = TimeSpan.FromSeconds(20);

    /// <summary>
    /// How often the <c>agent.lease_recovery</c> job runs, so a lease that expires after the startup sweep is still recovered without a
    /// restart (doc 06 "Concurrency and recovery"). Whole seconds, at least 5; the default is 30 seconds.
    /// </summary>
    public TimeSpan SweepInterval { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>Throws when a value cannot run the hook.</summary>
    public void Validate()
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(ShutdownTimeout, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfLessThan(SweepInterval, TimeSpan.FromSeconds(5));
        if (SweepInterval.Ticks % TimeSpan.TicksPerSecond != 0)
        {
            throw new ArgumentOutOfRangeException(nameof(SweepInterval), SweepInterval, "The sweep interval is a whole number of seconds.");
        }
    }
}

/// <summary>Records whether the startup sweep finished and when the shutdown checkpoint ran. Read by <see cref="RecoverySweepReadinessCheck"/>.</summary>
public sealed class RecoveryHookState
{
    private volatile bool _sweepCompleted;
    private long _checkpointTicks;

    public bool SweepCompleted => _sweepCompleted;

    public LeaseRecoveryReport? LastReport { get; private set; }

    public DateTimeOffset? CheckpointAt => _checkpointTicks == 0 ? null : new DateTimeOffset(Interlocked.Read(ref _checkpointTicks), TimeSpan.Zero);

    internal void SweepDone(LeaseRecoveryReport report)
    {
        LastReport = report;
        _sweepCompleted = true;
    }

    internal void CheckpointDone(DateTimeOffset at) => Interlocked.Exchange(ref _checkpointTicks, at.UtcTicks);
}
