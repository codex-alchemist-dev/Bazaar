namespace Bazaar.Server.GcDigest;

/// <summary>The shipped cadence: the next multiple of the interval after <c>now</c>, counted from the Unix epoch.</summary>
public sealed class IntervalDigestCadence(TimeSpan interval) : IDigestCadence
{
    private readonly long _ticks = interval > TimeSpan.Zero
        ? interval.Ticks
        : throw new ArgumentOutOfRangeException(nameof(interval), interval, "The digest interval must be positive.");

    /// <inheritdoc />
    public DateTimeOffset NextDigestAt(DateTimeOffset now)
    {
        var since = now.UtcTicks - DateTimeOffset.UnixEpoch.UtcTicks;
        var next = (Math.DivRem(since, _ticks, out _) + 1) * _ticks;
        return new DateTimeOffset(DateTimeOffset.UnixEpoch.UtcTicks + next, TimeSpan.Zero);
    }
}
