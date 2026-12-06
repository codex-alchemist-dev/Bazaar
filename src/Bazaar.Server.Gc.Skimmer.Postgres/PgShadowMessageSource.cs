using Bazaar.Contracts.Gc;
using Bazaar.Server.Gc.Read;
using Bazaar.Server.Skimmer.Rules;
using Bazaar.Server.Skimmer.Scoring;
using Bazaar.Server.Skimmer.Shadow;
using Npgsql;

namespace Bazaar.Server.Gc.Skimmer.Postgres;

/// <summary>
/// The real <see cref="IShadowMessageSource"/> over the GC log (doc 13, "Restart": the log is the source of truth). It reads
/// <c>message</c> events after a seq in seq order, opens their first-version text through <see cref="IGcMessageTextSource"/>, and
/// builds the rules facts for one agent: a mention is a row in <c>gc_mention</c> (the validated registry, doc 01 WP8) and counts
/// when it names the agent; a DM is a <c>dm</c> GC the agent is an active member of; an owner message is by author kind.
/// </summary>
/// <remarks>
/// <see cref="GcMessageFacts.SenderQuarantined"/> comes from the GC quarantine data (doc 01, doc 15: a message is quarantined when any
/// of its events has <c>source_trust = 'quarantined'</c> or a <c>quarantine</c> event targets it). A quarantined message is still
/// returned, so the rules stage records a <c>quarantine</c> defer for it (doc 13), but its text is never opened. <see cref="GcMessageFacts.IsCritical"/>
/// comes from the optional <see cref="IShadowCriticalSource"/>; when none is registered, or it throws, it is false, which only lowers
/// the measured recall while in shadow mode.
/// </remarks>
public sealed class PgShadowMessageSource(
    NpgsqlDataSource dataSource,
    IGcMessageTextSource texts,
    IShadowAgentDirectory directory,
    IShadowCriticalSource? critical = null) : IShadowMessageSource
{
    private const string _gcSql = """
        SELECT g.type_key = 'dm'
               AND EXISTS (SELECT 1 FROM gc_member_current m WHERE m.gc_id = g.gc_id AND m.principal_id = $2 AND m.left_seq IS NULL)
        FROM gc g WHERE g.gc_id = $1
        """;

    private const string _messagesSql = """
        SELECT e.seq, e.message_id, e.version, e.author_kind,
               coalesce((SELECT array_agg(mn.target_principal_id) FROM gc_mention mn WHERE mn.gc_id = e.gc_id AND mn.seq = e.seq), '{}'),
               (EXISTS (SELECT 1 FROM gc_event qv WHERE qv.gc_id = e.gc_id AND qv.message_id = e.message_id AND qv.source_trust = 'quarantined')
                OR EXISTS (SELECT 1 FROM gc_event qe JOIN gc_event qt ON qt.gc_id = qe.gc_id AND qt.seq = qe.target_seq
                           WHERE qe.gc_id = e.gc_id AND qe.kind = 'quarantine' AND qt.message_id = e.message_id)) AS quarantined
        FROM gc_event e
        WHERE e.gc_id = $1 AND e.seq > $2 AND e.kind = 'message' AND e.message_id IS NOT NULL
        ORDER BY e.seq
        LIMIT $3
        """;

    /// <inheritdoc />
    public async Task<IReadOnlyList<ShadowMessage>> ReadAfterAsync(Guid gcId, ShadowAgentInfo agent, long afterSeq, int limit, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(agent);
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);

        var handles = (await directory.ListAsync(ct).ConfigureAwait(false)).FirstOrDefault(e => e.Agent.AgentId == agent.AgentId)?.Handles
            ?? new HashSet<string>();
        var agentHandles = new HashSet<string>(handles, StringComparer.OrdinalIgnoreCase) { agent.AgentId.ToString("D") };

        bool isDm;
        await using (var gcCmd = dataSource.CreateCommand(_gcSql))
        {
            gcCmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = gcId });
            gcCmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = agent.AgentId });
            isDm = await gcCmd.ExecuteScalarAsync(ct).ConfigureAwait(false) is true;
        }

        var rows = new List<(long Seq, Guid MessageId, int Version, string AuthorKind, Guid[] Mentions, bool Quarantined)>();
        await using (var cmd = dataSource.CreateCommand(_messagesSql))
        {
            cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = gcId });
            cmd.Parameters.Add(new NpgsqlParameter<long> { TypedValue = afterSeq });
            cmd.Parameters.Add(new NpgsqlParameter<int> { TypedValue = limit });
            await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
                rows.Add((reader.GetInt64(0), reader.GetGuid(1), reader.GetInt32(2), reader.GetString(3), reader.GetFieldValue<Guid[]>(4), reader.GetBoolean(5)));
        }

        var result = new List<ShadowMessage>(rows.Count);
        foreach (var row in rows)
        {
            // A quarantined message never reaches the scorer, so its text is not opened at all.
            var text = row.Quarantined
                ? string.Empty
                : await texts.GetMessageTextAsync(gcId, row.MessageId, row.Version, ct).ConfigureAwait(false) ?? string.Empty;
            var facts = new GcMessageFacts(
                gcId, row.Seq, agent.AgentId, agentHandles,
                [.. row.Mentions.Select(m => m.ToString("D"))],
                IsDmWithAgent: isDm,
                IsOwnerAuthor: row.AuthorKind == "owner",
                IsCritical: !row.Quarantined && await IsCriticalAsync(gcId, row.Seq, agent.AgentId, ct).ConfigureAwait(false),
                SenderQuarantined: row.Quarantined);
            result.Add(new ShadowMessage(new GcMessageRef(gcId, row.Seq, text, row.AuthorKind), facts));
        }

        return result;
    }

    /// <summary>The optional critical signal; unregistered or failing means "not critical" (the safe value in shadow mode).</summary>
    private async Task<bool> IsCriticalAsync(Guid gcId, long seq, Guid agentId, CancellationToken ct)
    {
        if (critical is null)
        {
            return false;
        }

        try
        {
            return await critical.IsCriticalAsync(gcId, seq, agentId, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return false;
        }
    }
}
