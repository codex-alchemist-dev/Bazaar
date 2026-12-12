using System.Globalization;
using System.Text.Json;
using Npgsql;

namespace Bazaar.EndToEnd.Tests.Harness;

/// <summary>
/// One running Bazaar whose agents keep the shipped work-hours logic but with a window a few minutes ahead of now (docs/design/09 "Testing",
/// docs/design/34 "Whole-install soak"). The harness normally overwrites <c>schedule.default_shift</c> with an all-day shift so tests run at any hour; this
/// fixture instead sets a shift that starts <see cref="ShiftStart"/> (about three minutes after the host is seeded) and a curfew inside it, both in UTC,
/// so the real shift scheduler, resting service and wake gate decide when the agent works. The only thing shortened is the window; the scheduler
/// tick is shortened too, because its 30-second default would blur the assertions.
/// </summary>
public sealed class ShiftWindowFixture : EndToEndFixture
{
    /// <summary>Minutes from seeding to the start of the shift. Room for the host to start (about 30 s) and for a mention to be sent while off shift.</summary>
    public const int LeadMinutes = 3;

    /// <summary>Minutes from the shift start to the curfew start.</summary>
    public const int CurfewAfterMinutes = 3;

    /// <summary>Length of the curfew in minutes.</summary>
    public const int CurfewMinutes = 2;

    /// <summary>The instant the shift starts (a whole minute, UTC).</summary>
    public DateTimeOffset ShiftStart { get; private set; }

    /// <summary>The instant the curfew starts.</summary>
    public DateTimeOffset CurfewStart => ShiftStart.AddMinutes(CurfewAfterMinutes);

    /// <summary>The instant the curfew ends and the shift goes on.</summary>
    public DateTimeOffset CurfewEnd => CurfewStart.AddMinutes(CurfewMinutes);

    /// <summary>True when the window would cross midnight UTC, which the fixed Mon-Sun same-day shift cannot express. The test skips then.</summary>
    public bool TooCloseToMidnight { get; private set; }

    protected override IEnumerable<string> ExtraKeys() => ["--Bazaar:WorkLifeScheduler:TickIntervalS=2"];

    protected override async Task SeedExtraAsync(NpgsqlDataSource db, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        var start = new DateTimeOffset(now.Year, now.Month, now.Day, now.Hour, now.Minute, 0, TimeSpan.Zero).AddMinutes(LeadMinutes + 1);
        ShiftStart = start;
        // Shift end is one hour after the curfew ends; none of it may cross 24:00 UTC.
        TooCloseToMidnight = CurfewEnd.AddHours(1).Date != start.Date;
        if (TooCloseToMidnight)
        {
            return;
        }

        static string Hm(DateTimeOffset t) => t.ToString("HH:mm", CultureInfo.InvariantCulture);
        var shift = JsonSerializer.Serialize(new { days = "Mon-Sun", start = Hm(start), end = Hm(CurfewEnd.AddHours(1)), tz = "UTC" });
        var curfew = JsonSerializer.Serialize(new { start = Hm(CurfewStart), end = Hm(CurfewEnd) });
        foreach (var (key, json) in new[] { ("schedule.default_shift", shift), ("schedule.default_curfew", curfew) })
        {
            await using var cmd = db.CreateCommand(
                "INSERT INTO setting (key, scope, scope_id, value, updated_by) VALUES ($1, 'install', '', $2::jsonb, 'e2e-harness') " +
                "ON CONFLICT (key, scope, scope_id) DO UPDATE SET value = EXCLUDED.value");
            cmd.Parameters.AddWithValue(key);
            cmd.Parameters.AddWithValue(JsonSerializer.Serialize(json));
            await cmd.ExecuteNonQueryAsync(ct);
        }
    }
}
