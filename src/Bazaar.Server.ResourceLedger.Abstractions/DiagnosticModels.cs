using Cdax.Core;

namespace Bazaar.Server.ResourceLedger;

/// <summary>What an operation is bound by (doc 74 section 7). <see cref="Indeterminate"/> is never a guess: too few samples, or no clear winner.</summary>
public enum WorkloadClass
{
    /// <summary>Most of the wall time is CPU.</summary>
    CpuBound,

    /// <summary>Waiting on local disk or another process.</summary>
    IoBound,

    /// <summary>Waiting on the network (long wall time with little CPU).</summary>
    NetworkBound,

    /// <summary>Memory growth dominates.</summary>
    MemoryBound,

    /// <summary>Too short to classify.</summary>
    Negligible,

    /// <summary>Not enough samples, or no clear class.</summary>
    Indeterminate,
}

/// <summary>
/// One measured operation (doc 74 section 7.2): service, operation, three numbers, a time and optionally the agent whose work it was.
/// No arguments, output or paths, ever. <see cref="Approximate"/> marks in-process .NET samples, where an async operation hops threads.
/// </summary>
public sealed record DiagnosticSample(
    string Service,
    string Operation,
    double WallMs,
    double CpuMs,
    double RssDeltaMb,
    bool Approximate,
    DateTimeOffset At,
    Principal? Subject);

/// <summary>A clean finding is a finding too, so "checked and fine" differs from "the detector stopped running".</summary>
public sealed record DiagnosticFinding(
    string Service,
    string Operation,
    WorkloadClass Baseline,
    WorkloadClass Observed,
    int SampleCount,
    bool Degraded,
    string Detail);

/// <summary>Where hot paths record samples.</summary>
public interface IDiagnosticSink
{
    /// <summary>Records one sample. Never throws and never blocks on more than its own lock.</summary>
    void Record(DiagnosticSample sample);
}

/// <summary>Reads findings.</summary>
public interface IDiagnosticReader
{
    /// <summary>The finding of one operation. Unknown operations are a finding with zero samples.</summary>
    DiagnosticFinding Finding(string service, string operation);

    /// <summary>The findings of every registered operation.</summary>
    IReadOnlyList<DiagnosticFinding> Findings();
}

/// <summary>
/// Where owning modules declare their expected class (doc 74 section 7.2). Baselines are declared, never learned: a learned baseline
/// would make a slow degradation the new normal.
/// </summary>
public interface IDiagnosticBaselines
{
    /// <summary>Declares or replaces the expected class of an operation.</summary>
    void Register(string service, string operation, WorkloadClass expected);
}
