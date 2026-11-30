namespace Bazaar.Server.GcDigest;

/// <summary>Settings of the digest producer, bound from <c>Bazaar:GcDigest</c> (doc 06 setting <c>runtime.digest_interval_work_hours</c>).</summary>
public sealed class GcDigestOptions
{
    /// <summary>The configuration section.</summary>
    public const string SectionName = "Bazaar:GcDigest";

    /// <summary>Whether the producer runs. On by default: without it an unmentioned message never reaches an agent (doc 06, C08).</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Hours between digests (doc 06 default 2). Digests fall on multiples of the interval, so every agent shares one cadence.</summary>
    public double IntervalHours { get; set; } = 2;

    /// <summary>Most messages read for one GC per notification.</summary>
    public int BatchSize { get; set; } = 200;

    /// <summary>
    /// How far back, in hours, a GC with no stored cursor is read (a new GC, or one from before the cursor was kept). Older messages
    /// are skipped so a first run does not turn a whole history into digest rows. A GC with a stored cursor is always read to its head.
    /// </summary>
    public double CatchUpWindowHours { get; set; } = 48;

    /// <summary>Throws when a value cannot run the producer.</summary>
    public void Validate()
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(IntervalHours, 0d);
        ArgumentOutOfRangeException.ThrowIfLessThan(BatchSize, 1);
        ArgumentOutOfRangeException.ThrowIfNegative(CatchUpWindowHours);
    }
}
