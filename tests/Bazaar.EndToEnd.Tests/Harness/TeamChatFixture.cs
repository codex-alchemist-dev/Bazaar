using Npgsql;

namespace Bazaar.EndToEnd.Tests.Harness;

/// <summary>
/// One running Bazaar with peer review and the cover for mentions switched on (docs/design/12 "Peer review of cards in Review", docs/design/09
/// "Cover takes mentions in the open", both [PROPOSED]). Four lanes: <c>review-eng</c> (the engineer, its chat holds the card), <c>review-rev</c> (role
/// Reviewer, a member of that chat), <c>cover-primary</c> (retired, its schedule names the cover) and <c>cover-cover</c> (a member of the primary's chat).
/// </summary>
public sealed class TeamChatFixture : EndToEndFixture
{
    protected override IEnumerable<string> ExtraKeys() =>
    [
        "--Bazaar:PeerReview:Enabled=true",
        "--Bazaar:PeerReview:PassInterval=00:00:01",
        "--Bazaar:WorkLife:CoverMentions:Enabled=true",
        "--Bazaar:WorkLife:CoverMentions:PassInterval=00:00:01",
    ];

    protected override async Task SeedExtraAsync(NpgsqlDataSource db, CancellationToken ct)
    {
        var eng = LaneOf("review-eng");
        var rev = LaneOf("review-rev");
        var primary = LaneOf("cover-primary");
        var cover = LaneOf("cover-cover");
        await using var batch = db.CreateBatch();
        void Sql(string sql, params object[] values)
        {
            var cmd = new NpgsqlBatchCommand(sql);
            foreach (var v in values)
            {
                cmd.Parameters.Add(new NpgsqlParameter { Value = v });
            }

            batch.BatchCommands.Add(cmd);
        }

        // The reviewer reads the engineer's chat; the cover reads the primary's chat. Roles and handles are what a hire writes.
        Sql("INSERT INTO gc_member (gc_id, principal_id, role, joined_seq) VALUES ($1, $2, 'member', 0)", eng.GcId, rev.AgentId);
        Sql("INSERT INTO gc_member (gc_id, principal_id, role, joined_seq) VALUES ($1, $2, 'member', 0)", primary.GcId, cover.AgentId);
        foreach (var (agent, role, handle) in new[]
        {
            (eng.AgentId, "Engineer", "edie"),
            (rev.AgentId, "Reviewer", "rvr"),
            (primary.AgentId, "Engineer", "eli"),
            (cover.AgentId, "Engineer", "cora"),
        })
        {
            Sql("UPDATE agent SET role = $2, name = $3 WHERE agent_id = $1", agent, role, char.ToUpperInvariant(handle[0]) + handle[1..]);
            Sql("INSERT INTO principal_handle (principal_id, principal_kind, handle) VALUES ($1, 'agent', $2) ON CONFLICT (principal_id) DO UPDATE SET handle = EXCLUDED.handle", agent, handle);
        }

        // Stand-in (GAPS.md): the tool grant the reviewer's role would carry (doc 12 work-loop bundle).
        Sql("INSERT INTO agent_tool_grant (agent_id, tool, granted_by) VALUES ($1, 'kanban.transition', 'e2e-harness') ON CONFLICT DO NOTHING", rev.AgentId);

        // Cora covers for Eli (doc 09 schedule model: agent_schedule.cover_agent_id).
        Sql(
            "INSERT INTO agent_schedule (agent_id, tz, shifts, breaks, curfew, cover_agent_id) VALUES ($1, 'UTC', '[{\"days\":\"Mon-Sun\",\"start\":\"00:00\",\"end\":\"23:59\"}]'::jsonb, '{}'::jsonb, NULL, $2) ON CONFLICT (agent_id) DO UPDATE SET cover_agent_id = EXCLUDED.cover_agent_id",
            primary.AgentId, cover.AgentId);
        // Eli is retired, not on vacation: the scheduler writes the availability row itself and nothing yet turns a calendar vacation into the vacation state
        // (doc 09 WP8), so a seeded vacation row is overwritten within a tick. Vacation is proven in the pass's unit tests.
        Sql("UPDATE agent SET state = 'retired' WHERE agent_id = $1", primary.AgentId);
        await batch.ExecuteNonQueryAsync(ct);
    }
}
