using System.Globalization;
using System.Text.Json;
using Npgsql;

namespace Bazaar.EndToEnd.Tests.Harness;

/// <summary>
/// One Bazaar whose default shift is a two-minute window that opens about 100 seconds after the host is seeded (UTC), no curfew, and a
/// scheduler that ticks every two seconds. The harness's round-the-clock shift is not written, so the shift cycle of docs/design/09 runs for real.
/// The one agent owns one In progress card whose origin GC is its lane's GC, so the handover note and the daily plan (doc 09, "Handover note and
/// daily plan") have a card to list and a GC to go to.
/// </summary>
public sealed class HandoverCycleFixture : EndToEndFixture
{
    /// <summary>The scheduler tick and the resting sweep interval, in seconds.</summary>
    public const double TickSeconds = 2;

    /// <summary>The title of the card the agent owns.</summary>
    public const string CardTitle = "Write the shift report";

    /// <summary>The first minute of the shift, UTC.</summary>
    public DateTimeOffset ShiftStart { get; private set; }

    /// <summary>The minute the shift ends, UTC.</summary>
    public DateTimeOffset ShiftEnd { get; private set; }

    /// <summary>The id of the seeded card.</summary>
    public Guid CardId { get; } = Guid.NewGuid();

    /// <inheritdoc />
    protected override bool SeedsAlwaysOnShift => false;

    /// <inheritdoc />
    protected override IEnumerable<string> ExtraKeys() => [$"--Bazaar:WorkLifeScheduler:TickIntervalS={TickSeconds.ToString(CultureInfo.InvariantCulture)}"];

    /// <inheritdoc />
    protected override async Task SeedExtraAsync(NpgsqlDataSource db, CancellationToken ct)
    {
        var target = DateTimeOffset.UtcNow.AddSeconds(100);
        ShiftStart = new DateTimeOffset(target.Year, target.Month, target.Day, target.Hour, target.Minute, 0, TimeSpan.Zero).AddMinutes(1);
        ShiftEnd = ShiftStart.AddMinutes(2);
        // A window that would cross midnight is written as every day, so the day name never decides the outcome.
        var days = ShiftEnd.Date == ShiftStart.Date ? ShiftStart.ToString("ddd", CultureInfo.InvariantCulture) : "Mon-Sun";
        var shift = $"{{\"days\":\"{days}\",\"start\":\"{ShiftStart:HH:mm}\",\"end\":\"{ShiftEnd:HH:mm}\",\"tz\":\"UTC\"}}";
        foreach (var (key, json) in new[] { ("schedule.default_shift", shift), ("schedule.default_curfew", "{}") })
        {
            await using var cmd = db.CreateCommand(
                "INSERT INTO setting (key, scope, scope_id, value, updated_by) VALUES ($1, 'install', '', $2::jsonb, 'e2e-handover') ON CONFLICT DO NOTHING");
            cmd.Parameters.AddWithValue(key);
            cmd.Parameters.AddWithValue(JsonSerializer.Serialize(json));
            await cmd.ExecuteNonQueryAsync(ct);
        }

        var lane = LaneOf("handover-cycle");
        await using var card = db.CreateCommand(
            "INSERT INTO tasks (id, project_id, title, state, owner_agent_id, origin_gc_id) VALUES ($1, $2, $3, 'in_progress', $4, $5)");
        card.Parameters.AddWithValue(CardId);
        card.Parameters.AddWithValue(Guid.NewGuid());
        card.Parameters.AddWithValue(CardTitle);
        card.Parameters.AddWithValue(lane.AgentId);
        card.Parameters.AddWithValue(lane.GcId);
        await card.ExecuteNonQueryAsync(ct);
    }
}
