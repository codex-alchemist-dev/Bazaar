namespace Bazaar.Server.SealedStorage;

/// <summary>
/// Remembers that sealed storage reported tamper since the host started (doc 61 requirement 3: the read raises a Kodo health event). The
/// module's readiness probe fails while it is set, which is how Kodo sees it. There is no clear: an owner-approved reseal or a restore from
/// backup ends with a host restart, and the latch starts false again.
/// </summary>
public sealed class SealTamperLatch
{
    private int _count;
    private long _lastTicks;

    /// <summary>Whether any tamper event was recorded.</summary>
    public bool Tampered => Volatile.Read(ref _count) > 0;

    /// <summary>How many tamper events were recorded.</summary>
    public int Count => Volatile.Read(ref _count);

    /// <summary>When the latest one was recorded, or null.</summary>
    public DateTimeOffset? LastAt => Volatile.Read(ref _lastTicks) is 0 ? null : new DateTimeOffset(Volatile.Read(ref _lastTicks), TimeSpan.Zero);

    /// <summary>Whether an audit event kind counts as tamper for the health event.</summary>
    public static bool IsTamperKind(string kind) => kind is "seal.tamper" or "seal.index.missing";

    /// <summary>Records one tamper event.</summary>
    public void Mark(DateTimeOffset at)
    {
        Interlocked.Increment(ref _count);
        Volatile.Write(ref _lastTicks, at.UtcTicks);
    }
}
