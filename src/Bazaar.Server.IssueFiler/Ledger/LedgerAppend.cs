using Cdax.Core;

namespace Bazaar.Server.IssueFiler;

/// <summary>One decision to record. The ledger assigns the sequence number and the hashes.</summary>
/// <param name="At">When the decision was made (UTC).</param>
/// <param name="Fingerprint">The group fingerprint.</param>
/// <param name="SignalKind">The signal kind.</param>
/// <param name="SourceId">The source component id.</param>
/// <param name="Event">One of <see cref="LedgerEvents"/>.</param>
/// <param name="Actor">Who acted.</param>
/// <param name="SinkId">The sink, when one was involved.</param>
/// <param name="Destination">The destination, when one was involved.</param>
/// <param name="ExternalId">The external reference.</param>
/// <param name="Url">A link.</param>
/// <param name="TemplateVersion">The template version used.</param>
/// <param name="Reason">A machine reason code.</param>
/// <param name="DetailHash">SHA-256 (32 bytes) of the exact redacted body sent.</param>
public sealed record LedgerAppend(
    DateTimeOffset At,
    string Fingerprint,
    string SignalKind,
    string SourceId,
    string Event,
    Principal Actor,
    string? SinkId = null,
    string? Destination = null,
    string? ExternalId = null,
    string? Url = null,
    string? TemplateVersion = null,
    string? Reason = null,
    ReadOnlyMemory<byte> DetailHash = default);

/// <summary>Appends decisions to the ledger.</summary>
public interface IIssueLedgerWriter
{
    /// <summary>Appends one row and returns it as stored. Throws <see cref="LedgerConflictException"/> for a second <c>filed</c> row of the same fingerprint, sink and destination.</summary>
    /// <param name="entry">The decision.</param>
    /// <param name="ct">Cancellation.</param>
    ValueTask<LedgerEntry> AppendAsync(LedgerAppend entry, CancellationToken ct);
}

/// <summary>The ledger refused a row because the issue was already filed for that fingerprint, sink and destination.</summary>
public sealed class LedgerConflictException : Exception
{
    /// <summary>Creates the exception.</summary>
    public LedgerConflictException()
        : base("An issue was already filed for this fingerprint, sink and destination.")
    {
    }

    /// <summary>Creates the exception with an inner exception.</summary>
    public LedgerConflictException(string message, Exception? inner)
        : base(message, inner)
    {
    }
}
