using Cdax.Database;
using Bazaar.Server.Kodo.Incidents.Postgres;

namespace Bazaar.Server.Kodo.Incidents.Tests;

/// <summary>Checks that need no database: statement text and the embedded migration.</summary>
public class PgIncidentSqlTests
{
    private static readonly EmbeddedMigrationSource _source = new(typeof(PgIncidentStore).Assembly);

    [Fact]
    public void The_save_only_moves_an_incident_forward()
    {
        Assert.Contains("WHERE kodo_incident.sequence < EXCLUDED.sequence", PgIncidentStore.SaveSql);
    }

    [Fact]
    public void The_journal_append_is_idempotent_on_its_key()
    {
        Assert.Contains("ON CONFLICT (incident_id, sequence, kind) DO NOTHING", PgIncidentStore.JournalSql);
    }

    [Fact]
    public void Incident_numbers_come_from_a_sequence_so_they_are_never_reused()
    {
        Assert.Contains("nextval('kodo_incident_number_seq')", PgIncidentStore.NextNumberSql);
        Assert.Contains("CREATE SEQUENCE kodo_incident_number_seq", _source.Load("kodo_incidents_postgres").Single(f => f.Version == 1).Sql);
    }
}
