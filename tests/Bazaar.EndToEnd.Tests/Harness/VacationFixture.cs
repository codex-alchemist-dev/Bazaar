using Npgsql;

namespace Bazaar.EndToEnd.Tests.Harness;

/// <summary>
/// One running Bazaar for vacation and the owner emergency bypass (docs/design/09 WP8 and WP10; docs/design/24 section 3, C35). Three lanes:
/// <c>vacation-ada</c> (a calendar vacation covers the whole run, her schedule names the cover) and <c>vacation-cody</c> (the cover, a member of Ada's chat) and <c>vacation-eve</c> (on vacation too, for the emergency test, so the two tests do not share an agent).
/// The scheduler ticks every two seconds so a vacation that is overwritten would show within the test.
/// </summary>
public sealed class VacationFixture : EndToEndFixture
{
    protected override IEnumerable<string> ExtraKeys() =>
    [
        "--Bazaar:WorkLifeScheduler:TickIntervalS=2",
        "--Bazaar:WorkLife:CoverMentions:Enabled=true",
        "--Bazaar:WorkLife:CoverMentions:PassInterval=00:00:01",
    ];

    protected override async Task SeedExtraAsync(NpgsqlDataSource db, CancellationToken ct)
    {
        var ada = LaneOf("vacation-ada");
        var cody = LaneOf("vacation-cody");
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

        // Cody reads Ada's chat; hiring adds nobody to a chat, so the cover is a member here (GAPS.md).
        Sql("INSERT INTO gc_member (gc_id, principal_id, role, joined_seq) VALUES ($1, $2, 'member', 0)", ada.GcId, cody.AgentId);
        var eve = LaneOf("vacation-eve");
        foreach (var (agent, role, name, handle) in new[] { (ada.AgentId, "Engineer", "Ada", "ada-v"), (cody.AgentId, "Engineer", "Cody", "cody-v"), (eve.AgentId, "Engineer", "Eve", "eve-v") })
        {
            Sql("UPDATE agent SET role = $2, name = $3 WHERE agent_id = $1", agent, role, name);
            Sql("INSERT INTO principal_handle (principal_id, principal_kind, handle) VALUES ($1, 'agent', $2) ON CONFLICT (principal_id) DO UPDATE SET handle = EXCLUDED.handle", agent, handle);
        }

        // Cody covers for Ada (doc 09 schedule model: agent_schedule.cover_agent_id), round the clock like every harness lane.
        Sql(
            "INSERT INTO agent_schedule (agent_id, tz, shifts, breaks, curfew, cover_agent_id) VALUES ($1, 'UTC', '[{\"days\":\"Mon-Sun\",\"start\":\"00:00\",\"end\":\"23:59\"}]'::jsonb, '{}'::jsonb, NULL, $2) ON CONFLICT (agent_id) DO UPDATE SET cover_agent_id = EXCLUDED.cover_agent_id",
            ada.AgentId, cody.AgentId);
        Sql(
            "INSERT INTO agent_schedule (agent_id, tz, shifts, breaks, curfew) VALUES ($1, 'UTC', '[{\"days\":\"Mon-Sun\",\"start\":\"00:00\",\"end\":\"23:59\"}]'::jsonb, '{}'::jsonb, NULL) ON CONFLICT (agent_id) DO NOTHING",
            eve.AgentId);

        // Stand-in (GAPS.md): the calendar row is written straight into the table, with a placeholder sealed title, instead of through POST /company/calendar.
        // It is an ordinary confirmed vacation block of Ada's that affects availability, from yesterday to next week.
        Sql(
            "INSERT INTO calendar_event (id, kind, title_key_id, title_ct, title_nonce, starts_at, ends_at, all_day, tz, agent_id, affects_availability, status, version) " +
            "VALUES ($1, 'vacation', $2, '\\x00'::bytea, NULL, now() - interval '1 day', now() + interval '7 days', false, 'UTC', $3, true, 'confirmed', 1)",
            Guid.NewGuid(), Guid.NewGuid(), ada.AgentId);
        Sql(
            "INSERT INTO calendar_event (id, kind, title_key_id, title_ct, title_nonce, starts_at, ends_at, all_day, tz, agent_id, affects_availability, status, version) " +
            "VALUES ($1, 'vacation', $2, '\\x00'::bytea, NULL, now() - interval '1 day', now() + interval '7 days', false, 'UTC', $3, true, 'confirmed', 1)",
            Guid.NewGuid(), Guid.NewGuid(), eve.AgentId);
        await batch.ExecuteNonQueryAsync(ct);
    }
}
