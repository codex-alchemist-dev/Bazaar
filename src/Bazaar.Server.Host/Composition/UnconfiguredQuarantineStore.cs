using Bazaar.Server.Security.Quarantine;

namespace Bazaar.Server.Host.Composition;

/// <summary>
/// The quarantine store a host gets when no module has bound one. Every call fails, so the agent-state reader reports every
/// agent as quarantined (fail closed, doc 17): identity leases are refused until a store is bound, and the server still starts.
/// </summary>
public sealed class UnconfiguredQuarantineStore : IQuarantineStore
{
    private static InvalidOperationException NoStore() => new("No quarantine store is bound on this host; agents stay quarantined (fail closed).");

    /// <inheritdoc />
    public Task<QuarantineRecord?> GetAsync(Guid id, CancellationToken ct = default) => Task.FromException<QuarantineRecord?>(NoStore());

    /// <inheritdoc />
    public Task<QuarantineRecord?> GetActiveAsync(QuarantineSubject subject, CancellationToken ct = default) => Task.FromException<QuarantineRecord?>(NoStore());

    /// <inheritdoc />
    public Task<bool> TryInsertActiveAsync(QuarantineRecord record, CancellationToken ct = default) => Task.FromException<bool>(NoStore());

    /// <inheritdoc />
    public Task<QuarantineRecord?> TryReleaseAsync(Guid id, QuarantineActor releasedBy, CancellationToken ct = default) => Task.FromException<QuarantineRecord?>(NoStore());
}
