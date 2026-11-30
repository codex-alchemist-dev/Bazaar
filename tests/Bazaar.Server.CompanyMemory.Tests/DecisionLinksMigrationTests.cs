using Bazaar.Server.CompanyMemory.Postgres;
using Bazaar.Testing.Postgres;
using Npgsql;

namespace Bazaar.Server.CompanyMemory.Tests;

/// <summary>
/// The decision chain migrations (components/company_memory 0002 and 0003) against a real PostgreSQL. Each test runs in its own
/// schema, so the table names stay local to that test and the shared test database is left alone.
/// </summary>
public sealed class DecisionLinksMigrationTests(CompanyMemoryDb db) : IClassFixture<CompanyMemoryDb>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // The table Bazaar.Server.Sql company_memory/0001 created, as it was applied. That file is history and is never edited, so the
    // test carries its shape.
    private const string _legacyDecisionLinks = """
        CREATE TABLE decision_links (
            vault_id     uuid    NOT NULL,
            from_doc     text    NOT NULL CHECK (btrim(from_doc) <> ''),
            to_doc       text    NOT NULL CHECK (btrim(to_doc) <> ''),
            relation     text    NOT NULL CHECK (relation IN ('supersedes')),
            status       text    NULL CHECK (status IS NULL OR status IN ('proposed', 'accepted', 'superseded')),
            from_missing boolean NOT NULL,
            to_missing   boolean NOT NULL,
            PRIMARY KEY (vault_id, from_doc, to_doc, relation)
        );
        CREATE INDEX decision_links_to_doc_idx ON decision_links (vault_id, to_doc);
        """;

    [Fact]
    public async Task Copies_decision_link_rows_into_decision_links_and_drops_the_singular_table()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        await using var scratch = await Scratch.CreateAsync(db.DataSource, Ct);

        await scratch.ExecuteAsync(Migration("0002_decision_link.sql"), Ct);
        await scratch.ExecuteAsync(
            """
            INSERT INTO decision_link (from_doc, to_doc, relation, status, from_missing, to_missing) VALUES
                ('decisions/0002-b.md', 'decisions/0001-a.md', 'supersedes', 'accepted', false, false),
                ('decisions/0003-c.md', 'decisions/0002-b.md', 'supersedes', NULL, true, false);
            """,
            Ct);
        await scratch.ExecuteAsync(Migration("0003_decision_links.sql"), Ct);

        Assert.Equal(
            [
                "decisions/0002-b.md|decisions/0001-a.md|supersedes|accepted|False|False",
                "decisions/0003-c.md|decisions/0002-b.md|supersedes|NULL|True|False",
            ],
            await scratch.RowsAsync(
                "SELECT from_doc, to_doc, relation, COALESCE(status, 'NULL'), from_missing, to_missing FROM decision_links ORDER BY from_doc",
                Ct));
        Assert.Null(await scratch.ScalarAsync("SELECT to_regclass('decision_link')::text", Ct));
        Assert.True((bool?)await scratch.ScalarAsync("SELECT has_table_privilege('bazaar_app', 'decision_links', 'DELETE')", Ct));
    }

    [Fact]
    public async Task A_database_that_ran_0001_ends_with_one_decision_links_table()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        await using var scratch = await Scratch.CreateAsync(db.DataSource, Ct);

        await scratch.ExecuteAsync(_legacyDecisionLinks, Ct);
        await scratch.ExecuteAsync(Migration("0002_decision_link.sql"), Ct);
        await scratch.ExecuteAsync(Migration("0003_decision_links.sql"), Ct);

        Assert.Equal(0L, await scratch.ScalarAsync(
            "SELECT count(*) FROM information_schema.columns WHERE table_schema = current_schema() AND table_name = 'decision_links' AND column_name = 'vault_id'",
            Ct));
        Assert.Equal(0L, await scratch.ScalarAsync("SELECT count(*) FROM decision_links", Ct));
        Assert.Null(await scratch.ScalarAsync("SELECT to_regclass('decision_link')::text", Ct));
    }

    [Fact]
    public async Task Refuses_to_drop_rows_left_in_the_0001_table_and_keeps_them()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        await using var scratch = await Scratch.CreateAsync(db.DataSource, Ct);

        await scratch.ExecuteAsync(_legacyDecisionLinks, Ct);
        await scratch.ExecuteAsync(Migration("0002_decision_link.sql"), Ct);
        await scratch.ExecuteAsync(
            """
            INSERT INTO decision_links (vault_id, from_doc, to_doc, relation, status, from_missing, to_missing)
            VALUES (gen_random_uuid(), 'decisions/0002-b.md', 'decisions/0001-a.md', 'supersedes', 'accepted', false, false);
            """,
            Ct);

        await Assert.ThrowsAsync<PostgresException>(() => scratch.ExecuteAsync(Migration("0003_decision_links.sql"), Ct));

        Assert.Equal(1L, await scratch.ScalarAsync("SELECT count(*) FROM decision_links", Ct));
        Assert.NotNull(await scratch.ScalarAsync("SELECT to_regclass('decision_link')::text", Ct));
    }

    /// <summary>The text of an embedded component migration, by its file name.</summary>
    private static string Migration(string file)
    {
        var assembly = typeof(PgDecisionLinkIndex).Assembly;
        var name = assembly.GetManifestResourceNames().Single(n => n.EndsWith($".company_memory.{file}", StringComparison.Ordinal));
        using var stream = assembly.GetManifestResourceStream(name)!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    /// <summary>A schema of its own with the search path set on one connection; dropped on dispose.</summary>
    private sealed class Scratch : IAsyncDisposable
    {
        private readonly NpgsqlDataSource _admin;
        private readonly string _schema;
        private readonly NpgsqlConnection _connection;

        private Scratch(NpgsqlDataSource admin, string schema, NpgsqlConnection connection)
        {
            _admin = admin;
            _schema = schema;
            _connection = connection;
        }

        public static async Task<Scratch> CreateAsync(NpgsqlDataSource admin, CancellationToken ct)
        {
            var schema = "decision_links_" + Guid.NewGuid().ToString("N");
            await using (var create = admin.CreateCommand($"CREATE SCHEMA {schema}"))
                await create.ExecuteNonQueryAsync(ct);

            var builder = new NpgsqlConnectionStringBuilder(admin.ConnectionString) { SearchPath = schema };
            var connection = new NpgsqlConnection(builder.ConnectionString);
            await connection.OpenAsync(ct);
            return new Scratch(admin, schema, connection);
        }

        public async Task ExecuteAsync(string sql, CancellationToken ct)
        {
            await using var cmd = new NpgsqlCommand(sql, _connection);
            await cmd.ExecuteNonQueryAsync(ct);
        }

        public async Task<object?> ScalarAsync(string sql, CancellationToken ct)
        {
            await using var cmd = new NpgsqlCommand(sql, _connection);
            var value = await cmd.ExecuteScalarAsync(ct);
            return value is DBNull ? null : value;
        }

        public async Task<List<string>> RowsAsync(string sql, CancellationToken ct)
        {
            await using var cmd = new NpgsqlCommand(sql, _connection);
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            var rows = new List<string>();
            while (await reader.ReadAsync(ct))
            {
                var values = new string[reader.FieldCount];
                for (var i = 0; i < values.Length; i++)
                    values[i] = reader.GetValue(i).ToString() ?? "NULL";
                rows.Add(string.Join('|', values));
            }

            return rows;
        }

        public async ValueTask DisposeAsync()
        {
            await _connection.DisposeAsync();
            await using var drop = _admin.CreateCommand($"DROP SCHEMA IF EXISTS {_schema} CASCADE");
            await drop.ExecuteNonQueryAsync();
        }
    }
}
