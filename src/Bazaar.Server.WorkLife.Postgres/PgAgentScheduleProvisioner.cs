using Bazaar.Server.Company;
using Cdax.Settings;
using Npgsql;

namespace Bazaar.Server.WorkLife.Postgres;

/// <summary>
/// Gives an agent the default schedule when it has none (docs/design/09, "Schedule model": a new agent starts with
/// <c>schedule.default_shift</c> and <c>schedule.default_curfew</c>). The zone is the one the default shift names, else the
/// company's zone, else UTC. The defaults come from the settings store when the host has one, otherwise from the keys' shipped defaults.
/// An agent that already has a schedule keeps it.
/// </summary>
public sealed class PgAgentScheduleProvisioner(
    NpgsqlDataSource dataSource,
    ISettingStore? settings = null,
    ICompanyProfileReader? company = null) : IAgentScheduleProvisioner
{
    internal const string ExistsSql = "SELECT 1 FROM agent_schedule WHERE agent_id = $1";

    internal const string InsertSql =
        "INSERT INTO agent_schedule (agent_id, tz, shifts, breaks, curfew) VALUES ($1, $2, $3::jsonb, '{}'::jsonb, $4::jsonb) ON CONFLICT (agent_id) DO NOTHING";

    /// <inheritdoc />
    public async ValueTask EnsureScheduleAsync(Guid agentId, CancellationToken ct)
    {
        await using (var exists = dataSource.CreateCommand(ExistsSql))
        {
            exists.Parameters.AddWithValue(agentId);
            if (await exists.ExecuteScalarAsync(ct).ConfigureAwait(false) is not null)
            {
                return;
            }
        }

        var shiftJson = await ReadAsync(WorkLifeSettings.DefaultShift, ct).ConfigureAwait(false);
        var curfewJson = await ReadAsync(WorkLifeSettings.DefaultCurfew, ct).ConfigureAwait(false);
        var tz = await ResolveZoneAsync(shiftJson, ct).ConfigureAwait(false);

        await using var insert = dataSource.CreateCommand(InsertSql);
        insert.Parameters.AddWithValue(agentId);
        insert.Parameters.AddWithValue(tz);
        insert.Parameters.AddWithValue(ScheduleJsonCodec.ToJson([ScheduleJsonCodec.ParseShift(shiftJson)]));
        insert.Parameters.AddWithValue(ScheduleJsonCodec.ToJson(ScheduleJsonCodec.ParseCurfew(curfewJson)));
        await insert.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private async Task<string> ReadAsync(SettingKey<string> key, CancellationToken ct)
    {
        if (settings is null)
        {
            return key.Default;
        }

        try
        {
            return await settings.GetAsync(key, cancellationToken: ct).ConfigureAwait(false);
        }
        catch (InvalidSettingValueException)
        {
            return key.Default;
        }
    }

    private async Task<string> ResolveZoneAsync(string shiftJson, CancellationToken ct)
    {
        if (ScheduleJsonCodec.ReadTz(shiftJson) is { } named && IsZone(named))
        {
            return named;
        }

        if (company is not null && await company.GetAsync(ct).ConfigureAwait(false) is { } profile && IsZone(profile.Timezone))
        {
            return profile.Timezone;
        }

        return "UTC";
    }

    private static bool IsZone(string id)
    {
        try
        {
            TimeZoneInfo.FindSystemTimeZoneById(id);
            return true;
        }
        catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            return false;
        }
    }
}
