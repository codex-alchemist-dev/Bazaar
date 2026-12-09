using Bazaar.Server.WhatIf.Postgres;
using Bazaar.Testing.Postgres;
using Npgsql;

namespace Bazaar.Server.WhatIf.Tests;

public sealed class PostgresSandboxQuotaTests
{
    private static readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    private static async Task MigrateAsync(NpgsqlDataSource dataSource, CancellationToken ct)
    {
        var assembly = typeof(PostgresWhatIfRunStore).Assembly;
        foreach (var name in assembly.GetManifestResourceNames().Where(n => n.EndsWith(".sql", StringComparison.Ordinal)).Order(StringComparer.Ordinal))
        {
            using var reader = new StreamReader(assembly.GetManifestResourceStream(name)!);
            await using var cmd = dataSource.CreateCommand(await reader.ReadToEndAsync(ct));
            await cmd.ExecuteNonQueryAsync(ct);
        }
    }

    private static SandboxQuotaRequest Request(WorkLifeWindow window = WorkLifeWindow.Break) => new(Guid.NewGuid(), "a", window);

    [Fact]
    public async Task A_window_outside_the_allowed_set_is_refused_without_a_ledger_row()
    {
        await using var db = await PgTestDatabase.CreateAsync("whatifquota", MigrateAsync, _ct);
        var quota = new PostgresSandboxQuota(db.DataSource, new SandboxQuotaSettings { AllowedWindows = new HashSet<WorkLifeWindow> { WorkLifeWindow.Off } });

        var decision = await quota.TryConsumeAsync(Request(WorkLifeWindow.Break), _ct);

        Assert.False(decision.Granted);
        Assert.Equal(SandboxQuotaRefusal.OutsideWindow, decision.Refusal);
    }

    [Fact]
    public async Task Grants_stop_at_the_daily_limit_and_a_refund_frees_one_idempotently()
    {
        await using var db = await PgTestDatabase.CreateAsync("whatifquota", MigrateAsync, _ct);
        var quota = new PostgresSandboxQuota(db.DataSource, new SandboxQuotaSettings { MaxBranchesPerDay = 2 });

        var first = await quota.TryConsumeAsync(Request(), _ct);
        var second = await quota.TryConsumeAsync(Request(), _ct);
        var third = await quota.TryConsumeAsync(Request(), _ct);

        Assert.True(first.Granted);
        Assert.True(second.Granted);
        Assert.Equal(SandboxQuotaRefusal.QuotaExhausted, third.Refusal);

        Assert.True(await quota.RefundAsync(first.GrantId, _ct));
        Assert.False(await quota.RefundAsync(first.GrantId, _ct));
        Assert.False(await quota.RefundAsync(Guid.NewGuid(), _ct));
        Assert.True((await quota.TryConsumeAsync(Request(), _ct)).Granted);
    }

    [Fact]
    public async Task Grants_older_than_a_day_do_not_count()
    {
        await using var db = await PgTestDatabase.CreateAsync("whatifquota", MigrateAsync, _ct);
        var clock = new Clock();
        var quota = new PostgresSandboxQuota(db.DataSource, new SandboxQuotaSettings { MaxBranchesPerDay = 1 }, clock);

        Assert.True((await quota.TryConsumeAsync(Request(), _ct)).Granted);
        Assert.False((await quota.TryConsumeAsync(Request(), _ct)).Granted);
        clock.Advance(TimeSpan.FromHours(25));

        Assert.True((await quota.TryConsumeAsync(Request(), _ct)).Granted);
    }

    [Fact]
    public async Task Concurrent_starts_cannot_take_more_than_the_limit()
    {
        await using var db = await PgTestDatabase.CreateAsync("whatifquota", MigrateAsync, _ct);
        var quota = new PostgresSandboxQuota(db.DataSource, new SandboxQuotaSettings { MaxBranchesPerDay = 3 });

        var results = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => quota.TryConsumeAsync(Request(), _ct)));

        Assert.Equal(3, results.Count(r => r.Granted));
    }

    private sealed class Clock : TimeProvider
    {
        private DateTimeOffset _now = DateTimeOffset.UtcNow;

        public void Advance(TimeSpan by) => _now += by;

        public override DateTimeOffset GetUtcNow() => _now;
    }
}
