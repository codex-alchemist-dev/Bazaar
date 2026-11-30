namespace Bazaar.Server.SleepWake;

/// <summary>The live, in-memory sleep state of one service. A crash loses it by design: the children it describes are gone too (doc 75 section 5.10).</summary>
internal sealed class ServiceRuntime(SleepProfile profile, ISleepable? sleepable, DateTimeOffset registeredAt)
{
    public SleepProfile Profile { get; } = profile;

    public ISleepable? Sleepable { get; } = sleepable;

    public object Gate { get; } = new();

    public SleepState State { get; set; } = SleepState.Running;

    public SleepPolicy Policy { get; set; }

    public TimeSpan IdleTimeout { get; set; }

    public DateTimeOffset LastActivityAt { get; set; } = registeredAt;

    public DateTimeOffset? NextWakeAt { get; set; }

    public Queue<DateTimeOffset> Wakes { get; } = new();

    public int FailedAttempts { get; set; }

    /// <summary>Why the state is NeverSleeps or Failed, or null.</summary>
    public string? Reason { get; set; }

    /// <summary>True when NeverSleeps is only because no activation path is usable right now; the tick re-checks it.</summary>
    public bool ActivationBlocked { get; set; }

    public bool Installed { get; set; }

    public ActivationMode Mode { get; set; } = ActivationMode.None;

    /// <summary>True while the activation path of a sleeping service answers its probe.</summary>
    public bool PathIntact { get; set; } = true;

    public bool PinAnnounced { get; set; }

    public string? LastVeto { get; set; }

    public TaskCompletionSource? WakeTcs { get; set; }

    public TaskCompletionSource? SleepTcs { get; set; }
}
