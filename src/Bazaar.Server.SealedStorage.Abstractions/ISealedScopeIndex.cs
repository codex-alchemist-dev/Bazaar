namespace Bazaar.Server.SealedStorage;

/// <summary>
/// The authenticated index of sealed scopes (doc 61 "Known limits", WP9). The index is itself a sealed scope, so it is encrypted, tamper
/// checked and anchored like any other. A scope that is listed here but whose folder is gone is tamper, so deleting a scope's folder (and
/// a local anchor file with it) no longer looks like a scope that never existed. The index also names every scope, which is what a KEK
/// rewrap walks.
/// </summary>
public interface ISealedScopeIndex
{
    /// <summary>The listed scopes in name order. Throws <see cref="SealTamperedException"/> when the index fails authentication.</summary>
    ValueTask<IReadOnlyList<SealedScopeIndexEntry>> ListScopesAsync(CancellationToken cancellationToken = default);

    /// <summary>Checks every listed scope still has its key header on disk and counts scope folders the index does not list. Records <c>seal.index.missing</c> for each missing scope.</summary>
    ValueTask<SealScopeIndexReport> VerifyScopeIndexAsync(CancellationToken cancellationToken = default);
}

/// <summary>One scope in the index. <see cref="Sequence"/> only increases and is never reused.</summary>
public sealed record SealedScopeIndexEntry(string Scope, long Sequence, DateTimeOffset RegisteredAt);

/// <summary>Result of <see cref="ISealedScopeIndex.VerifyScopeIndexAsync"/>. A listed scope with no key header is in <see cref="MissingScopes"/>; folders that hold a key header the index does not list are only counted (they are never read).</summary>
public sealed record SealScopeIndexReport(int Listed, IReadOnlyList<string> MissingScopes, int UnlistedFolders);
