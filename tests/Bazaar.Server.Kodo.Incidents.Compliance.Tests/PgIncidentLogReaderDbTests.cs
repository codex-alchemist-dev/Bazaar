using Bazaar.Server.Kodo.Incidents.Compliance;
using Bazaar.Server.Kodo.Incidents.Postgres;
using Bazaar.Testing.Postgres;
using Cdax.Database;
using Cdax.Kodo.Responder;

namespace Bazaar.Server.Kodo.Incidents.Compliance.Tests;

/// <summary>A database with the Kodo incident table. Skipped without BAZAAR_TEST_PG or Docker.</summary>
public sealed class IncidentDb : PgFixture, IAsyncLifetime
{
    public override async ValueTask InitializeAsync()
    {
        if (PgSource.IsUnsupportedHost)
            return;
        await base.InitializeAsync();
        var sql = new EmbeddedMigrationSource(typeof(PgIncidentStore).Assembly).Load("kodo_incidents_postgres").Single(f => f.Version == 1).Sql;
        await using var cmd = DataSource.CreateCommand(sql);
        await cmd.ExecuteNonQueryAsync();
    }
}

public sealed class PgIncidentLogReaderDbTests(IncidentDb db) : IClassFixture<IncidentDb>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_reader_counts_stored_incidents_through_the_source()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        var from = new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeSpan.Zero);
        var store = new PgIncidentStore(db.DataSource);
        await store.SaveAsync(KodoIncidentLogSourceTests.Incident(1, from, AlertSeverity.Critical, Cdax.Kodo.Incidents.IncidentPhase.Investigating), Ct);
        await store.SaveAsync(KodoIncidentLogSourceTests.Incident(2, from.AddDays(1), AlertSeverity.Warning, Cdax.Kodo.Incidents.IncidentPhase.Closed), Ct);
        await store.SaveAsync(KodoIncidentLogSourceTests.Incident(3, from.AddDays(40), AlertSeverity.Info, Cdax.Kodo.Incidents.IncidentPhase.Opened), Ct);

        var s = await new KodoIncidentLogSource(new PgIncidentLogReader(() => db.DataSource)).SummariseAsync(from, from.AddDays(30), Ct);

        Assert.Equal(2, s.Total);
        Assert.Equal(1, s.Open);
        Assert.Equal(1, s.BySeverity["Critical"]);
        Assert.Equal(1, s.BySeverity["Warning"]);
    }
}
