using Bazaar.Contracts.Coding;
using Bazaar.Degradation;
using Bazaar.Server.CodingPermissions;
using Bazaar.Server.Subagents;

namespace Bazaar.Server.CodingStore;

// Fail-closed stand-ins for the durable traces when the host has no database (owner, 2026-12-06: no in-memory fallback in a default
// install). A trace that cannot be written denies the call or the spawn, never loses an audit row silently.

/// <summary>
/// <see cref="IToolCallTrace"/> for a host with no database. Every append and completion throws <see cref="PartUnavailableException"/>,
/// so the permission gate denies the call; nothing is kept in memory.
/// </summary>
public sealed class UnavailableToolCallTrace(DegradedPart part) : IToolCallTrace
{
    /// <summary>The degraded part, for health.</summary>
    public DegradedPart Part { get; } = part ?? throw new ArgumentNullException(nameof(part));

    /// <inheritdoc />
    public ValueTask AppendAsync(ToolCallRecord record, CancellationToken cancellationToken) =>
        ValueTask.FromException(new PartUnavailableException(Part));

    /// <inheritdoc />
    public ValueTask<bool> CompleteAsync(Guid id, ToolCallStatus status, int? exitCode, CancellationToken cancellationToken) =>
        ValueTask.FromException<bool>(new PartUnavailableException(Part));
}

/// <summary>
/// <see cref="ISubagentTrace"/> for a host with no database. Every append throws <see cref="PartUnavailableException"/>, which denies
/// the spawn (fail closed).
/// </summary>
public sealed class UnavailableSubagentTrace(DegradedPart part) : ISubagentTrace
{
    /// <summary>The degraded part, for health.</summary>
    public DegradedPart Part { get; } = part ?? throw new ArgumentNullException(nameof(part));

    /// <inheritdoc />
    public Task AppendAsync(SubagentTraceEntry entry, CancellationToken cancellationToken) =>
        Task.FromException(new PartUnavailableException(Part));
}
