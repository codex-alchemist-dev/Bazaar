using Bazaar.Server.Data.Migrations;
using Bazaar.Testing.Postgres;
using Cdax.Database;
using Npgsql;

namespace Bazaar.Server.Tests.Gc;

/// <summary>A cloned test database migrated with the real core schema (<c>common/0001</c>), plus helpers to create GCs and read raw state.</summary>
public sealed class GcDb : PgFixture, IAsyncLifetime
{
    private NpgsqlDataSource? _pool;

    /// <summary>Pooled data source for this class's database, capped at 12 connections.</summary>
    public new NpgsqlDataSource DataSource => _pool ?? throw new InvalidOperationException("GcDb is not initialised.");

    public override async ValueTask InitializeAsync()
    {
        if (PgSource.IsUnsupportedHost)
            return;
        await base.InitializeAsync();
        // A small pool per class: the CI server allows 100 connections in total and test classes run in parallel.
        _pool = NpgsqlDataSource.Create(new NpgsqlConnectionStringBuilder(ConnectionString) { MaxPoolSize = 12 }.ConnectionString);
        await new MigrationRunner(DataSource, new BazaarMigrationOptions(16))
            .MigrateAsync(new EmbeddedMigrationSource(typeof(Bazaar.Server.Sql.SqlAssembly).Assembly), "linux", CancellationToken.None);
        // The souls namespace lives in Bazaar.Server.Souls.Postgres (agent bindings, retirement, the sealed preferences column).
        var soulFiles = new EmbeddedMigrationSource(typeof(Bazaar.Server.Souls.Postgres.PostgresSoulBindings).Assembly).Load("souls");
        foreach (var file in soulFiles.OrderBy(f => f.Version))
        {
            await using var apply = DataSource.CreateCommand(file.Sql);
            await apply.ExecuteNonQueryAsync();
        }
        // The agents namespace lives in Bazaar.Server.Agents.Postgres under Sql/components/agents (first-run hold and marker on agent).
        foreach (var file in ComponentSql.Load(typeof(Bazaar.Server.Agents.Postgres.PgAgentFirstRunSeeds).Assembly, "agents"))
        {
            await using var apply = DataSource.CreateCommand(file.Sql);
            await apply.ExecuteNonQueryAsync();
        }
    }

    public async Task<Guid> CreateGcAsync(bool archived = false)
    {
        var id = Guid.CreateVersion7();
        await using var cmd = DataSource.CreateCommand("INSERT INTO gc (gc_id, type_key, title, created_by, archived_at) VALUES ($1, 'general', 'test', $1, CASE WHEN $2 THEN now() END)");
        cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = id });
        cmd.Parameters.Add(new NpgsqlParameter<bool> { TypedValue = archived });
        await cmd.ExecuteNonQueryAsync();
        return id;
    }

    public async Task<T> ScalarAsync<T>(string sql, params object[] args)
    {
        await using var cmd = DataSource.CreateCommand(sql);
        foreach (var a in args)
            cmd.Parameters.Add(new NpgsqlParameter { Value = a });
        return (T)(await cmd.ExecuteScalarAsync())!;
    }
}

/// <summary>Reads the files a module embeds under <c>Sql/components/{namespace}/</c>, as the host's component migration source does.</summary>
internal static class ComponentSql
{
    public static IReadOnlyList<MigrationFile> Load(System.Reflection.Assembly assembly, string ns)
    {
        var marker = $".Sql.components.{ns}.";
        var files = new List<MigrationFile>();
        foreach (var resource in assembly.GetManifestResourceNames())
        {
            var at = resource.IndexOf(marker, StringComparison.Ordinal);
            if (at < 0 || !MigrationFile.TryParseFileName(resource[(at + marker.Length)..], out var version, out var name))
                continue;
            using var stream = assembly.GetManifestResourceStream(resource)!;
            using var reader = new StreamReader(stream);
            files.Add(new MigrationFile(ns, version, name, reader.ReadToEnd()));
        }

        return [.. files.OrderBy(f => f.Version)];
    }
}

internal static class GcTestSkip
{
    // Windows without BAZAAR_TEST_PG has no database by design (test.ci.windows_db_job = false); Linux never skips.
    public static void WithoutDatabase() =>
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
}
