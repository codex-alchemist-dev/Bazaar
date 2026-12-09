namespace Bazaar.Server.TimeMachine;

/// <summary>
/// The GC log read for a replay was not a contiguous run of seqs (docs/design/01: seq is gap-free; docs/design/26, section 4).
/// A frame built over a gap would show a state the company never had, so the projector fails loud instead of returning it.
/// </summary>
public sealed class ReplayGapException : InvalidOperationException
{
    /// <summary>Creates the exception.</summary>
    /// <param name="gcId">The GC whose log has the gap.</param>
    /// <param name="expectedSeq">The seq the log should have continued with.</param>
    /// <param name="actualSeq">The seq it continued with, or null when the log ended early.</param>
    public ReplayGapException(Guid gcId, long expectedSeq, long? actualSeq)
        : base($"GC {gcId} log is not contiguous: expected seq {expectedSeq}, got {(actualSeq is { } a ? a.ToString(System.Globalization.CultureInfo.InvariantCulture) : "end of log")}.")
    {
        GcId = gcId;
        ExpectedSeq = expectedSeq;
        ActualSeq = actualSeq;
    }

    /// <summary>The GC whose log has the gap.</summary>
    public Guid GcId { get; }

    /// <summary>The seq the log should have continued with.</summary>
    public long ExpectedSeq { get; }

    /// <summary>The seq it continued with, or null when the log ended early.</summary>
    public long? ActualSeq { get; }
}
