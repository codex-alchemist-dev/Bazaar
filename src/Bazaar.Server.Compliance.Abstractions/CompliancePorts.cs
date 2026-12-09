namespace Bazaar.Server.Compliance;

/// <summary>One processor that receives data (a model provider, a mail relay, a host). Names and purposes only.</summary>
/// <param name="Name">The processor's name as the operator lists it.</param>
/// <param name="Purpose">Why it receives data, in one line.</param>
/// <param name="Categories">The data categories it receives (the retention category ids).</param>
public sealed record ProcessorEntry(string Name, string Purpose, IReadOnlyList<string> Categories);

/// <summary>
/// The list of recipients of personal data: model providers and other processors (docs 05 and 32). The shipped default is an empty list
/// flagged as not configured, so a report says so instead of claiming there are no recipients.
/// </summary>
public interface IProcessorRegistry
{
    /// <summary>False when no one listed the processors. A report then says "not configured".</summary>
    bool IsConfigured { get; }

    /// <summary>The listed processors.</summary>
    IReadOnlyList<ProcessorEntry> Processors { get; }
}

/// <summary>A summary of the audit chain over a date range: counts and the verification verdict, never entries.</summary>
/// <param name="Records">How many entries the chain holds in the range.</param>
/// <param name="ChainVerified">True when the chain verified, false when it failed, null when it was not checked.</param>
/// <param name="CountsByKindFamily">Entry counts by kind family (the part of the kind before the first dot).</param>
public sealed record AuditChainSummary(long Records, bool? ChainVerified, IReadOnlyDictionary<string, long> CountsByKindFamily);

/// <summary>Reads the audit chain summary (doc 48 section 5). Not composed means the report lists the source as missing.</summary>
public interface IAuditSummarySource
{
    /// <summary>The summary of entries from <paramref name="from"/> (inclusive) to <paramref name="until"/> (exclusive).</summary>
    Task<AuditChainSummary> SummariseAsync(DateTimeOffset from, DateTimeOffset until, CancellationToken ct = default);
}

/// <summary>A summary of the incident log over a date range: counts only.</summary>
/// <param name="Total">Incidents opened in the range.</param>
/// <param name="Open">Of those, still open.</param>
/// <param name="BySeverity">Counts by severity name.</param>
public sealed record IncidentLogSummary(int Total, int Open, IReadOnlyDictionary<string, int> BySeverity);

/// <summary>Reads the incident log summary. Not composed means the report says "source not composed".</summary>
public interface IIncidentLogSource
{
    /// <summary>The summary of incidents opened from <paramref name="from"/> (inclusive) to <paramref name="until"/> (exclusive).</summary>
    Task<IncidentLogSummary> SummariseAsync(DateTimeOffset from, DateTimeOffset until, CancellationToken ct = default);
}

/// <summary>A summary of signed erasure proofs over a date range: counts only, never subject references.</summary>
/// <param name="Proofs">Proofs issued in the range.</param>
/// <param name="ProofsVerified">Of those, how many verified.</param>
public sealed record ErasureProofSummary(int Proofs, int ProofsVerified);

/// <summary>Reads the erasure proof summary (doc 48 section 9). Not composed means the report lists the source as missing.</summary>
public interface IErasureProofSource
{
    /// <summary>The summary of proofs issued from <paramref name="from"/> (inclusive) to <paramref name="until"/> (exclusive).</summary>
    Task<ErasureProofSummary> SummariseAsync(DateTimeOffset from, DateTimeOffset until, CancellationToken ct = default);
}
