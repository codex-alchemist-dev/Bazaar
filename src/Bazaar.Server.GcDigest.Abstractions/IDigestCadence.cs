namespace Bazaar.Server.GcDigest;

/// <summary>
/// When the next digest of unmentioned GC activity is due (doc 06 "Wake model", C08: one digest, one table, one cadence).
/// The shipped cadence is a wall-clock interval; the work-life schedule (doc 09: every N simulated working hours and at shift
/// start) replaces it by registering another implementation.
/// </summary>
public interface IDigestCadence
{
    /// <summary>The time the digest that follows <paramref name="now"/> is due. Always after <paramref name="now"/>.</summary>
    DateTimeOffset NextDigestAt(DateTimeOffset now);
}
