using Bazaar.Server.Constellation.Memory;
using Bazaar.Server.Constellation.Memory.Retrieval;
using Bazaar.Server.Vault.Access;
using Bazaar.Server.Vault.Search;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;

namespace Bazaar.Server.Constellation.Memory;

/// <summary>Postgres <see cref="IMemoryVectorQuery"/>: cosine distance on <c>halfvec</c>, only rows whose block text is unchanged.</summary>
public sealed class PgMemoryVectorQuery(NpgsqlDataSource dataSource) : IMemoryVectorQuery
{
    private readonly NpgsqlDataSource _dataSource = dataSource ?? throw new ArgumentNullException(nameof(dataSource));

    // A row is valid only while its block text is unchanged (text_hash), so stale vectors never seed. Profiles never mix.
    private const string _sql = """
        SELECT nearest.doc_id, nearest.path, max(nearest.score)::float8 AS score
        FROM (
            SELECT e.doc_id, d.path, 1 - (e.embedding <=> $1::text::halfvec) AS score
            FROM vault_block_embedding e
            JOIN vault_blocks b ON b.doc_id = e.doc_id AND b.ordinal = e.ordinal AND b.text_hash = e.text_hash
            JOIN vault_docs d ON d.doc_id = e.doc_id
            WHERE e.profile_id = $2
              AND ($3::uuid IS NULL OR d.vault_id = $3)
              AND (NOT $4::boolean OR NOT starts_with(d.path, 'agents/') OR ($5::text IS NOT NULL AND starts_with(d.path, $5::text)))
              AND ($6::text[] IS NULL OR EXISTS (SELECT 1 FROM unnest($6::text[]) AS p(prefix) WHERE starts_with(d.path, p.prefix)))
            ORDER BY e.embedding <=> $1::text::halfvec, e.doc_id, e.ordinal
            LIMIT $7
        ) AS nearest
        GROUP BY nearest.doc_id, nearest.path
        ORDER BY score DESC, nearest.doc_id
        """;

    /// <inheritdoc />
    public async Task<IReadOnlyList<MemoryVectorCandidate>> NearestDocsAsync(
        Guid profileId,
        float[] vector,
        MemoryPathFilter filter,
        int limit,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(vector);
        ArgumentNullException.ThrowIfNull(filter);
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);

        await using var cmd = _dataSource.CreateCommand(_sql);
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = ToVectorLiteral(vector) });
        cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = profileId });
        AddFilterParameters(cmd, filter);
        cmd.Parameters.Add(new NpgsqlParameter<int> { TypedValue = limit });

        var rows = new List<MemoryVectorCandidate>();
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            rows.Add(new MemoryVectorCandidate(reader.GetGuid(0), reader.GetString(1), reader.GetDouble(2)));
        }

        return rows;
    }

    /// <summary>Adds the four path filter parameters, in order: vault id, restrict-agent-areas flag, own agent area, scope prefixes.</summary>
    internal static void AddFilterParameters(NpgsqlCommand cmd, MemoryPathFilter filter)
    {
        cmd.Parameters.Add(MemoryDocIdResolution.VaultIdParameter(filter.VaultId));
        cmd.Parameters.Add(new NpgsqlParameter<bool> { TypedValue = filter.RestrictAgentAreas });
        cmd.Parameters.Add(new NpgsqlParameter { Value = (object?)filter.OwnAgentArea ?? DBNull.Value, NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Text });
        cmd.Parameters.Add(new NpgsqlParameter
        {
            Value = filter.ScopePrefixes is null ? DBNull.Value : filter.ScopePrefixes.ToArray(),
            NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Array | NpgsqlTypes.NpgsqlDbType.Text,
        });
    }

    /// <summary>A pgvector text literal, for example <c>[0.5,-1,2]</c>. Values must be finite.</summary>
    public static string ToVectorLiteral(float[] vector)
    {
        if (vector.Length == 0 || vector.Any(value => !float.IsFinite(value)))
        {
            throw new ArgumentException("A query vector must be non-empty and finite.", nameof(vector));
        }

        return "[" + string.Join(',', vector.Select(value => value.ToString("R", System.Globalization.CultureInfo.InvariantCulture))) + "]";
    }
}

/// <summary>
/// Vector seeds through the Vault's query embedder contract (<see cref="IVaultQueryEmbedder"/>, the same one Vault search uses;
/// docs/design/constellation-memory-graph.md, "Vector seeds"). The query is embedded once under the embedder's profile, under a
/// timeout (default 5 s). With no embedder wired the source reports <see cref="MemoryLexicalOnlyReasons.ProfileNone"/>. Every
/// failure degrades to lexical only with a reason code and is logged without the query text; nothing is retried.
/// </summary>
public sealed partial class EmbeddingMemoryVectorSeedSource : IMemoryVectorSeedSource
{
    /// <summary>The default provider timeout for one query embedding.</summary>
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(5);

    private readonly IVaultQueryEmbedder? _embedder;
    private readonly IMemoryVectorQuery _query;
    private readonly IVaultAccess _access;
    private readonly Guid? _vaultId;
    private readonly TimeSpan _timeout;
    private readonly ILogger _logger;

    /// <param name="embedder">The query embedder, or null when no embedding profile is active.</param>
    /// <param name="query">The vector query over <c>vault_block_embedding</c>.</param>
    /// <param name="access">The Vault access layer, applied to every result.</param>
    /// <param name="vaultId">The Vault whose docs are the graph, or null for any.</param>
    /// <param name="timeout">The embedding timeout; defaults to <see cref="DefaultTimeout"/>.</param>
    /// <param name="logger">Optional logger.</param>
    public EmbeddingMemoryVectorSeedSource(
        IVaultQueryEmbedder? embedder,
        IMemoryVectorQuery query,
        IVaultAccess access,
        Guid? vaultId = null,
        TimeSpan? timeout = null,
        ILogger<EmbeddingMemoryVectorSeedSource>? logger = null)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(access);
        _embedder = embedder;
        _query = query;
        _access = access;
        _vaultId = vaultId;
        _timeout = timeout ?? DefaultTimeout;
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(_timeout, TimeSpan.Zero, nameof(timeout));
        _logger = (ILogger?)logger ?? NullLogger.Instance;
    }

    /// <inheritdoc />
    public async Task<MemoryVectorSeeds> GetSeedsAsync(
        VaultPrincipal who,
        string queryText,
        IReadOnlyList<string>? scopePrefixes,
        int limit,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(who);
        ArgumentNullException.ThrowIfNull(queryText);
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);

        if (_embedder is null)
        {
            return MemoryVectorSeeds.LexicalOnly(MemoryLexicalOnlyReasons.ProfileNone);
        }

        float[] vector;
        using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            timeout.CancelAfter(_timeout);
            try
            {
                vector = await _embedder.EmbedAsync(queryText, timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                return Degrade(MemoryLexicalOnlyReasons.ProviderTimeout);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return Degrade(MemoryLexicalOnlyReasons.ProviderError);
            }
        }

        if (vector is null || vector.Length == 0)
        {
            return Degrade(MemoryLexicalOnlyReasons.ProfileMismatch);
        }

        if (vector.Any(value => !float.IsFinite(value)))
        {
            return Degrade(MemoryLexicalOnlyReasons.ProviderError);
        }

        IReadOnlyList<MemoryVectorCandidate> candidates;
        try
        {
            candidates = await _query.NearestDocsAsync(
                _embedder.ProfileId,
                vector,
                MemoryPathFilter.For(who, scopePrefixes, _vaultId),
                limit,
                ct).ConfigureAwait(false);
        }
        catch (NpgsqlException)
        {
            return Degrade(MemoryLexicalOnlyReasons.VectorQueryError);
        }

        // The access rule again, on every result, before anything is ranked: the SQL filter is a narrowing, not the authority.
        var seeds = new List<RankedHit>(candidates.Count);
        foreach (MemoryVectorCandidate candidate in candidates)
        {
            if (!VaultPath.TryParse(candidate.VaultPath, out VaultPath? path) || !_access.CanRead(who, path!))
            {
                continue;
            }

            if (scopePrefixes is not null && !scopePrefixes.Any(prefix => candidate.VaultPath.StartsWith(prefix, StringComparison.Ordinal)))
            {
                continue;
            }

            seeds.Add(new RankedHit(candidate.DocId.ToString("D"), candidate.Score));
        }

        return seeds.Count == 0
            ? MemoryVectorSeeds.LexicalOnly(MemoryLexicalOnlyReasons.NoVectorsYet)
            : new MemoryVectorSeeds(seeds, null);
    }

    private MemoryVectorSeeds Degrade(string reason)
    {
        LogLexicalOnly(_logger, reason);
        return MemoryVectorSeeds.LexicalOnly(reason);
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "Memory retrieval runs lexical only: {Reason}.")]
    private static partial void LogLexicalOnly(ILogger logger, string reason);
}
