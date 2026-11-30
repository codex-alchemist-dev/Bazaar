using Bazaar.Server.Constellation.Memory.Retrieval;
using Bazaar.Server.Vault.Access;
using Bazaar.Server.Vault.Search;

namespace Bazaar.Server.Constellation.Memory;

/// <summary>
/// Why a retrieval ran on lexical seeds alone (docs/design/constellation-memory-graph.md, "Vector seeds", rule 7). The codes go into
/// the result and the audit entry; the query text never does.
/// </summary>
public static class MemoryLexicalOnlyReasons
{
    /// <summary><c>memory.embedding_profile</c> is <c>none</c>, no profile is active, or no vector seed source is wired.</summary>
    public const string ProfileNone = "profile_none";

    /// <summary>The embedder returned an empty vector, so it does not match the active profile.</summary>
    public const string ProfileMismatch = "profile_mismatch";

    /// <summary>The provider call failed.</summary>
    public const string ProviderError = "provider_error";

    /// <summary>The provider call did not finish within the timeout.</summary>
    public const string ProviderTimeout = "provider_timeout";

    /// <summary>The gateway refused the call by policy or quota.</summary>
    public const string PolicyDenied = "policy_denied";

    /// <summary>The vector query against <c>vault_block_embedding</c> failed.</summary>
    public const string VectorQueryError = "vector_query_error";

    /// <summary>The query ran, but no block the caller may read has a vector under the active profile yet.</summary>
    public const string NoVectorsYet = "no_vectors_yet";
}

/// <summary>Vector seeds for one query: ranked doc ids (best block per doc), or none with the reason the call is lexical only.</summary>
/// <param name="Seeds">Doc ids ("D" format) ranked by their best block's cosine similarity, best first.</param>
/// <param name="LexicalOnlyReason">Null when the vector query ran and returned seeds; otherwise a <see cref="MemoryLexicalOnlyReasons"/> code.</param>
public sealed record MemoryVectorSeeds(IReadOnlyList<RankedHit> Seeds, string? LexicalOnlyReason)
{
    /// <summary>No seeds, for the given reason.</summary>
    public static MemoryVectorSeeds LexicalOnly(string reason) => new([], reason);
}

/// <summary>Produces vector seeds for a query (docs/design/constellation-memory-graph.md, "Vector seeds"). Never throws for an embedding or query failure.</summary>
public interface IMemoryVectorSeedSource
{
    /// <summary>
    /// Embeds <paramref name="queryText"/> once and returns the docs whose blocks are nearest under the active profile, restricted to
    /// what <paramref name="who"/> may read and to <paramref name="scopePrefixes"/> before ranking. A failure returns no seeds and a reason.
    /// </summary>
    Task<MemoryVectorSeeds> GetSeedsAsync(
        VaultPrincipal who,
        string queryText,
        IReadOnlyList<string>? scopePrefixes,
        int limit,
        CancellationToken ct);
}

/// <summary>One block-level vector candidate collapsed to its doc: the doc, its path and its best block's similarity.</summary>
public sealed record MemoryVectorCandidate(Guid DocId, string VaultPath, double Score);

/// <summary>The vector query over <c>vault_block_embedding</c>. Split out so the seed source can be tested without a database.</summary>
public interface IMemoryVectorQuery
{
    /// <summary>
    /// The docs nearest to <paramref name="vector"/> under <paramref name="profileId"/>, one row per doc (its best block), best first.
    /// The path filter is applied in SQL before the nearest-block limit, so excluded docs never take a place in the candidate pool.
    /// </summary>
    Task<IReadOnlyList<MemoryVectorCandidate>> NearestDocsAsync(
        Guid profileId,
        float[] vector,
        MemoryPathFilter filter,
        int limit,
        CancellationToken ct);
}

/// <summary>
/// The SQL-side path filter of a vector query, derived from the principal (docs/design/constellation-memory-graph.md, "Vector seeds",
/// rule 4). For an agent or cover, every <c>agents/</c> area except its own is excluded in the query, so another agent's private blocks
/// never enter the candidate set. A human member reads no agent area. The owner and maintenance are not restricted here. The full
/// <see cref="IVaultAccess"/> rule is applied again to each result.
/// </summary>
/// <param name="RestrictAgentAreas">True when <c>agents/</c> paths other than <paramref name="OwnAgentArea"/> are excluded.</param>
/// <param name="OwnAgentArea">The caller's own <c>agents/&lt;id&gt;/</c> prefix, or null.</param>
/// <param name="ScopePrefixes">Optional extra path prefixes; a doc must start with one of them.</param>
/// <param name="VaultId">The Vault whose docs are the graph (<c>Constellation:VaultId</c>), or null for any.</param>
public sealed record MemoryPathFilter(bool RestrictAgentAreas, string? OwnAgentArea, IReadOnlyList<string>? ScopePrefixes, Guid? VaultId)
{
    /// <summary>The filter for <paramref name="who"/>.</summary>
    public static MemoryPathFilter For(VaultPrincipal who, IReadOnlyList<string>? scopePrefixes, Guid? vaultId)
    {
        ArgumentNullException.ThrowIfNull(who);
        return who.Kind switch
        {
            VaultPrincipalKind.Owner or VaultPrincipalKind.Maintenance => new(false, null, scopePrefixes, vaultId),
            VaultPrincipalKind.Agent or VaultPrincipalKind.Cover => new(true, $"agents/{who.AgentId}/", scopePrefixes, vaultId),
            _ => new(true, null, scopePrefixes, vaultId),
        };
    }
}
