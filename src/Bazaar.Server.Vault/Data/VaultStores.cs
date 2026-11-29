using Bazaar.Server.Vault.Links;
using Bazaar.Server.Vault.Search;

namespace Bazaar.Server.Vault.Data;

// The stores the Vault indexer and search need. The Postgres implementations live in Bazaar.Server.Vault.Postgres, which the
// host composes with AddBazaarVaultPostgres; this project holds no Npgsql code.

/// <summary>Document, block and link rows of the Vault index. The indexer writes through it.</summary>
public interface IVaultIndexStore
{
    /// <summary>Inserts or replaces one document with its blocks and already-resolved links, in one unit.</summary>
    Task ReplaceDocumentAsync(
        VaultDocRecord doc,
        IReadOnlyList<VaultBlockRecord> blocks,
        IReadOnlyList<VaultLinkRecord> links,
        CancellationToken cancellationToken = default);

    /// <summary>Deletes one document and its rows. Returns false when it was not indexed.</summary>
    Task<bool> DeleteDocumentAsync(Guid docId, CancellationToken cancellationToken = default);

    /// <summary>Lists the indexed documents of one Vault.</summary>
    Task<IReadOnlyList<VaultIndexEntry>> ListEntriesAsync(Guid vaultId, CancellationToken cancellationToken = default);

    /// <summary>Lists the documents that link to any of the given ids or names.</summary>
    Task<IReadOnlyList<Guid>> FindLinkingDocumentsAsync(
        Guid vaultId,
        IReadOnlyCollection<Guid> docIds,
        IReadOnlyCollection<string> names,
        CancellationToken cancellationToken = default);

    /// <summary>One document by id, or null.</summary>
    Task<VaultDocRecord?> GetDocumentAsync(Guid docId, CancellationToken cancellationToken = default);
}

/// <summary>The commit the Vault index has caught up to. Moves are compare-and-set.</summary>
public interface IVaultStateStore
{
    /// <summary>The indexed commit of one Vault, or null when nothing is indexed yet.</summary>
    Task<string?> GetIndexedCommitAsync(Guid vaultId, CancellationToken cancellationToken = default);

    /// <summary>Moves the index from <paramref name="expected"/> to <paramref name="nextCommit"/>. Returns false when the stored commit differs.</summary>
    Task<bool> TryAdvanceAsync(Guid vaultId, string? expected, string nextCommit, CancellationToken cancellationToken = default);
}

/// <summary>The Git DAG index of the Vault repo. Inserting an indexed commit is a no-op.</summary>
public interface IVaultCommitStore
{
    /// <summary>Inserts commits that are not yet indexed. Returns how many rows were new.</summary>
    Task<int> InsertAsync(IEnumerable<VaultCommitRecord> commits, CancellationToken cancellationToken = default);
}

/// <summary>The read side of the Vault index for search. Every query applies the caller's access rule.</summary>
public interface IVaultSearchStore
{
    /// <summary>Full-text candidates, best first.</summary>
    Task<IReadOnlyList<VaultBlockRow>> LexicalCandidatesAsync(
        Guid vaultId, string text, VaultCaller caller, string? project, string? type, int limit, CancellationToken cancellationToken);

    /// <summary>Vector candidates under one embedding profile, nearest first.</summary>
    Task<IReadOnlyList<VaultBlockRow>> VectorCandidatesAsync(
        Guid vaultId, Guid profileId, float[] vector, VaultCaller caller, string? project, string? type, int limit,
        CancellationToken cancellationToken);

    /// <summary>The first block of each document one wiki-link away from the seeds.</summary>
    Task<IReadOnlyList<VaultBlockRow>> NeighbourCardsAsync(
        Guid vaultId, IReadOnlyCollection<Guid> seedDocIds, VaultCaller caller, int limit, CancellationToken cancellationToken);

    /// <summary>The body of one block, if the caller can read its document. Null otherwise.</summary>
    Task<string?> GetBodyAsync(Guid vaultId, Guid docId, int ordinal, VaultCaller caller, CancellationToken cancellationToken);

    /// <summary>The indexed commit of one Vault, or null when nothing is indexed yet.</summary>
    Task<string?> GetIndexedCommitAsync(Guid vaultId, CancellationToken cancellationToken);
}

/// <summary>One block returned by a candidate query, with the card fields it needs.</summary>
public sealed record VaultBlockRow(
    Guid DocId,
    int Ordinal,
    string Path,
    string Title,
    string Type,
    string? Project,
    IReadOnlyList<string> HeadingPath,
    string Body,
    double Score);
