namespace Bazaar.Server.CompanyMemory;

/// <summary>Raised when a write needs a durable backing (the Vault or the database provider) that the host did not compose. Routes answer it with 503.</summary>
public sealed class CompanyMemoryUnavailableException(string message) : InvalidOperationException(message);

/// <summary>
/// The decision store a host gets when no Vault is configured. Decision records are Vault files and nowhere else (doc 25 "Company
/// Memory", DECISIONS-LOG round 11 C38), so with no Vault there is nothing to read and nothing can be recorded: a write refuses
/// instead of holding the record in process memory, where a restart would silently lose it.
/// </summary>
public sealed class UnconfiguredCompanyDecisionStore : ICompanyDecisionStore
{
    internal const string Reason =
        "Company decisions are stored in the Vault. Set Bazaar:CompanyMemory:VaultRepoPath and compose the git provider and the Vault writer to record them.";

    /// <inheritdoc />
    public Task<IReadOnlyList<DecisionRecord>> ListAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<DecisionRecord>>([]);

    /// <inheritdoc />
    public Task<RecordedDecision> CreateAsync(RecordDecisionRequest request, CancellationToken ct) =>
        throw new CompanyMemoryUnavailableException(Reason);
}

/// <summary>The knowledge page store a host gets when no Vault is configured. Pages are Vault files only (doc 25, doc 08 section 6), so writes refuse and reads find nothing.</summary>
public sealed class UnconfiguredKnowledgePageStore : IKnowledgePageStore
{
    internal const string Reason =
        "Company knowledge pages are stored in the Vault. Set Bazaar:CompanyMemory:VaultRepoPath and compose the git provider and the Vault page writer to write them.";

    /// <inheritdoc />
    public Task<WrittenKnowledgePage> WriteAsync(WriteKnowledgePageRequest request, CancellationToken ct) =>
        throw new CompanyMemoryUnavailableException(Reason);

    /// <inheritdoc />
    public Task<KnowledgePage?> ReadAsync(string slug, CancellationToken ct) => Task.FromResult<KnowledgePage?>(null);

    /// <inheritdoc />
    public Task<IReadOnlyList<KnowledgePage>> ListAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<KnowledgePage>>([]);
}

/// <summary>
/// The link index a host gets when no database provider is composed. The index is derived from the Vault and rebuildable (doc 25),
/// so it holds nothing here: a refresh fails (the service logs it and a rebuild catches up once <c>AddBazaarCompanyMemoryPostgres</c>
/// is composed) and a lookup finds no edges. It never keeps edges in process memory that a restart would drop.
/// </summary>
public sealed class UnconfiguredDecisionLinkIndex : IDecisionLinkIndex
{
    /// <inheritdoc />
    public Task ReplaceAllAsync(IReadOnlyList<DecisionLink> links, CancellationToken ct) =>
        throw new CompanyMemoryUnavailableException("The decision link index needs the Postgres provider (AddBazaarCompanyMemoryPostgres) and a data source.");

    /// <inheritdoc />
    public Task<IReadOnlyList<DecisionLink>> LinksTouchingAsync(string path, CancellationToken ct) => Task.FromResult<IReadOnlyList<DecisionLink>>([]);
}
