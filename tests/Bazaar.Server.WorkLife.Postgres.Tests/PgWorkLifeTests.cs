using Bazaar.Server.Company;
using Bazaar.Server.Data.Migrations;
using Bazaar.Server.WorkLife.Scheduler;
using Bazaar.Server.WorkLife.Scheduler.Abstractions;
using Bazaar.Testing.Postgres;
using Cdax.Database;
using Microsoft.Extensions.Time.Testing;
using Npgsql;

namespace Bazaar.Server.WorkLife.Postgres.Tests;

/// <summary>
/// The durable work-life stores against PostgreSQL (docs/design/09, WP3). The server comes from <c>BAZAAR_TEST_PG</c>, or a Testcontainers
/// container when it is unset. Each test gets its own database migrated with the work_life namespace only. The fake clock sits on a
/// Monday at 10:00 UTC, inside the default Mon-Fri 09:00-17:00 shift, unless a test moves it.
/// </summary>
public sealed class PgWorkLifeTests
{
    private static readonly DateTimeOffset _mondayMorning = new(2026, 11, 30, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset _mondayNight = new(2026, 11, 30, 20, 0, 0, TimeSpan.Zero);

    private static async Task<PgTestDatabase> OpenAsync(CancellationToken ct)
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        return await PgTestDatabase.CreateAsync("work_life", MigrateAsync, ct);
    }

    private static async Task MigrateAsync(NpgsqlDataSource dataSource, CancellationToken ct) =>
        await new MigrationRunner(dataSource).MigrateAsync(
            new EmbeddedMigrationSource(typeof(PgAgentScheduleSource).Assembly), MigrateCommand.CurrentProvider(), ct);

    private static PgAgentScheduleProvisioner Provisioner(NpgsqlDataSource db, ICompanyProfileReader? company = null) => new(db, null, company);

    private static PgAgentAvailabilityReader Reader(NpgsqlDataSource db, FakeTimeProvider time, ICompanyProfileReader? company = null) =>
        new(db, Provisioner(db, company), time);

    [Fact]
    public async Task A_new_agent_gets_the_default_schedule_in_the_company_zone_and_keeps_it()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await OpenAsync(ct);
        var agent = Guid.CreateVersion7();
        var provisioner = Provisioner(db.DataSource, new FixedCompany("Asia/Manila"));

        await provisioner.EnsureScheduleAsync(agent, ct);
        await using (var edit = db.DataSource.CreateCommand("UPDATE agent_schedule SET tz = 'Europe/London', version = 2 WHERE agent_id = $1"))
        {
            edit.Parameters.AddWithValue(agent);
            await edit.ExecuteNonQueryAsync(ct);
        }

        await provisioner.EnsureScheduleAsync(agent, ct);

        var entry = Assert.Single(await new PgAgentScheduleSource(db.DataSource).ListAsync(ct));
        Assert.Equal(agent, entry.AgentId);
        Assert.Equal("Europe/London", entry.Schedule.Tz);
        Assert.Equal(5, Assert.Single(entry.Schedule.Shifts).Days.Count);
        Assert.NotNull(entry.Schedule.Curfew);
    }

    [Fact]
    public async Task The_operators_default_shift_setting_is_what_a_new_agent_gets()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await OpenAsync(ct);
        var agent = Guid.CreateVersion7();
        var settings = new FixedSettings(WorkLifeSettings.DefaultShift.Name, "{\"tz\":\"Asia/Manila\",\"days\":\"Mon-Sat\",\"start\":\"10:00\",\"end\":\"18:00\"}");

        await new PgAgentScheduleProvisioner(db.DataSource, settings).EnsureScheduleAsync(agent, ct);

        var schedule = Assert.Single(await new PgAgentScheduleSource(db.DataSource).ListAsync(ct)).Schedule;
        Assert.Equal("Asia/Manila", schedule.Tz);
        Assert.Equal(6, Assert.Single(schedule.Shifts).Days.Count);
        Assert.Equal(new TimeOnly(10, 0), schedule.Shifts[0].LocalStart);
    }

    [Fact]
    public async Task Without_a_company_zone_the_default_schedule_is_in_UTC()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await OpenAsync(ct);
        var agent = Guid.CreateVersion7();

        await Provisioner(db.DataSource).EnsureScheduleAsync(agent, ct);

        Assert.Equal("UTC", Assert.Single(await new PgAgentScheduleSource(db.DataSource).ListAsync(ct)).Schedule.Tz);
    }

    [Fact]
    public async Task An_on_shift_agent_can_wake_and_an_off_shift_one_rests_until_the_next_shift_starts()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await OpenAsync(ct);
        var time = new FakeTimeProvider(_mondayMorning);
        var reader = Reader(db.DataSource, time);
        var agent = Guid.CreateVersion7();

        Assert.True((await reader.GetAsync(agent, ct)).CanWake);

        time.SetUtcNow(_mondayNight);
        var night = await reader.GetAsync(agent, ct);
        Assert.False(night.CanWake);
        Assert.Equal("off shift", night.Reason);

        time.SetUtcNow(new DateTimeOffset(2026, 12, 1, 9, 30, 0, TimeSpan.Zero));
        Assert.True((await reader.GetAsync(agent, ct)).CanWake);
    }

    [Fact]
    public async Task The_stored_machine_state_wins_over_the_clock()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await OpenAsync(ct);
        var time = new FakeTimeProvider(_mondayMorning);
        var reader = Reader(db.DataSource, time);
        var states = new PgAvailabilityStateStore(db.DataSource);
        var agent = Guid.CreateVersion7();
        await reader.GetAsync(agent, ct);

        await states.SaveAsync(agent, AvailabilityMachineState.Break, ct);
        Assert.Equal("on break", (await reader.GetAsync(agent, ct)).Reason);

        await states.SaveAsync(agent, AvailabilityMachineState.Draining, ct);
        Assert.True((await reader.GetAsync(agent, ct)).Draining);

        await states.SaveAsync(agent, AvailabilityMachineState.OnShift, ct);
        Assert.True((await reader.GetAsync(agent, ct)).CanWake);
        Assert.Equal(AvailabilityMachineState.OnShift, await states.LoadAsync(agent, ct));
    }

    [Fact]
    public async Task A_rate_limited_agent_rests_until_the_limit_ends_then_wakes_again()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await OpenAsync(ct);
        var time = new FakeTimeProvider(_mondayMorning);
        var reader = Reader(db.DataSource, time);
        var capacity = new PgAgentCapacityStore(db.DataSource, time);
        var agent = Guid.CreateVersion7();
        await reader.GetAsync(agent, ct);
        var until = _mondayMorning.AddMinutes(10);

        await capacity.BlockAsync(agent, until, "rate_limited", ct);

        var blocked = await reader.GetAsync(agent, ct);
        Assert.False(blocked.CanWake);
        Assert.Equal("rate_limited", blocked.Reason);
        Assert.Equal(until, blocked.ResumesAt);

        time.Advance(TimeSpan.FromMinutes(11));
        Assert.True((await reader.GetAsync(agent, ct)).CanWake);
    }

    [Fact]
    public async Task Capacity_coming_back_clears_the_block_at_once_and_a_block_never_invents_an_Off_agent()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await OpenAsync(ct);
        var time = new FakeTimeProvider(_mondayMorning);
        var reader = Reader(db.DataSource, time);
        var capacity = new PgAgentCapacityStore(db.DataSource, time);
        var agent = Guid.CreateVersion7();
        await reader.GetAsync(agent, ct);

        await capacity.BlockAsync(agent, _mondayMorning.AddHours(1), "spend_capped", ct);
        Assert.False((await reader.GetAsync(agent, ct)).CanWake);

        await capacity.ClearAsync(agent, ct);

        Assert.True((await reader.GetAsync(agent, ct)).CanWake);
    }

    [Fact]
    public async Task Saving_the_scheduler_state_keeps_a_capacity_block_on_the_same_row()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await OpenAsync(ct);
        var time = new FakeTimeProvider(_mondayMorning);
        var reader = Reader(db.DataSource, time);
        var agent = Guid.CreateVersion7();
        await reader.GetAsync(agent, ct);
        await new PgAgentCapacityStore(db.DataSource, time).BlockAsync(agent, _mondayMorning.AddHours(1), "rate_limited", ct);

        await new PgAvailabilityStateStore(db.DataSource).SaveAsync(agent, AvailabilityMachineState.OnShift, ct);

        var after = await reader.GetAsync(agent, ct);
        Assert.False(after.CanWake);
        Assert.Equal("rate_limited", after.Reason);
    }

    [Fact]
    public async Task The_schedule_source_lists_every_agent_and_skips_a_row_it_cannot_read()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await OpenAsync(ct);
        var good = Guid.CreateVersion7();
        var bad = Guid.CreateVersion7();
        await Provisioner(db.DataSource).EnsureScheduleAsync(good, ct);
        await using (var insert = db.DataSource.CreateCommand(
            "INSERT INTO agent_schedule (agent_id, tz, shifts) VALUES ($1, 'Nowhere/Land', '[]'::jsonb)"))
        {
            insert.Parameters.AddWithValue(bad);
            await insert.ExecuteNonQueryAsync(ct);
        }

        var entries = await new PgAgentScheduleSource(db.DataSource).ListAsync(ct);

        Assert.Equal(good, Assert.Single(entries).AgentId);
    }

    [Fact]
    public async Task A_break_policy_is_read_from_the_breaks_column()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await OpenAsync(ct);
        var agent = Guid.CreateVersion7();
        await Provisioner(db.DataSource).EnsureScheduleAsync(agent, ct);
        await using (var edit = db.DataSource.CreateCommand("""UPDATE agent_schedule SET breaks = '{"windowHours":2,"lengthMin":20}'::jsonb"""))
        {
            await edit.ExecuteNonQueryAsync(ct);
        }

        var entry = Assert.Single(await new PgAgentScheduleSource(db.DataSource).ListAsync(ct));

        Assert.Equal(TimeSpan.FromHours(2), entry.Breaks!.Window);
        Assert.Equal(TimeSpan.FromMinutes(20), entry.Breaks.Length);
    }

    [Fact]
    public async Task The_shift_scheduler_over_the_stores_puts_an_agent_on_shift_in_the_morning_and_to_rest_at_night()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await OpenAsync(ct);
        var time = new FakeTimeProvider(_mondayMorning);
        var reader = Reader(db.DataSource, time);
        var agent = Guid.CreateVersion7();
        await Provisioner(db.DataSource).EnsureScheduleAsync(agent, ct);
        var scheduler = new ShiftScheduler(
            new PgAgentScheduleSource(db.DataSource),
            new PgAvailabilityStateStore(db.DataSource),
            new ImmediateDrainGate(),
            new ShiftSchedulerOptions(),
            time);

        await scheduler.TickAsync(ct);
        Assert.Equal(AvailabilityMachineState.OnShift, await new PgAvailabilityStateStore(db.DataSource).LoadAsync(agent, ct));
        Assert.True((await reader.GetAsync(agent, ct)).CanWake);

        time.SetUtcNow(_mondayNight);
        await scheduler.TickAsync(ct);
        Assert.Equal(AvailabilityMachineState.Off, await new PgAvailabilityStateStore(db.DataSource).LoadAsync(agent, ct));
        Assert.False((await reader.GetAsync(agent, ct)).CanWake);

        time.SetUtcNow(new DateTimeOffset(2026, 12, 1, 9, 30, 0, TimeSpan.Zero));
        await scheduler.TickAsync(ct);
        Assert.True((await reader.GetAsync(agent, ct)).CanWake);
    }

    private sealed class FixedSettings(string name, string value) : Cdax.Settings.ISettingStore
    {
        public Task<T> GetAsync<T>(Cdax.Settings.SettingKey<T> key, string scopeId = "", CancellationToken cancellationToken = default) =>
            Task.FromResult(key.Name == name ? (T)(object)value : key.Default);

        public Task<Cdax.Settings.SettingWriteResult> SetAsync<T>(Cdax.Settings.SettingKey<T> key, T value, Cdax.Settings.SettingActor actor, string scopeId = "", CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<Cdax.Settings.SettingWriteResult> SetJsonAsync(string key, System.Text.Json.JsonElement value, Cdax.Settings.SettingActor actor, string scopeId = "", CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class FixedCompany(string zone) : ICompanyProfileReader
    {
        public Task<CompanyProfile?> GetAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<CompanyProfile?>(new CompanyProfile("Co", "co", "en", zone, DateTimeOffset.UnixEpoch));
    }
}
