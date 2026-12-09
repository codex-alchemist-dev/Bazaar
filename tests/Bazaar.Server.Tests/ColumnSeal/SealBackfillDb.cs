using Bazaar.Server.Data.Migrations;
using Bazaar.Testing.Postgres;
using Cdax.Database;
using Npgsql;

namespace Bazaar.Server.Tests.ColumnSeal;

/// <summary>A per-class database with every migration of the server and the souls namespace, for the seal backfill command.</summary>
public sealed class SealBackfillDb : PgFixture, IAsyncLifetime
{
    private NpgsqlDataSource? _pool;

    /// <summary>Pooled data source for this class's database, capped at 12 connections.</summary>
    public new NpgsqlDataSource DataSource => _pool ?? throw new InvalidOperationException("SealBackfillDb is not initialised.");

    public override async ValueTask InitializeAsync()
    {
        if (PgSource.IsUnsupportedHost)
            return;
        await base.InitializeAsync();
        _pool = NpgsqlDataSource.Create(new NpgsqlConnectionStringBuilder(ConnectionString) { MaxPoolSize = 12 }.ConnectionString);
        await new MigrationRunner(DataSource, new BazaarMigrationOptions(16))
            .MigrateAsync(new EmbeddedMigrationSource(typeof(Bazaar.Server.Sql.SqlAssembly).Assembly), "linux", CancellationToken.None);
        var soulFiles = new EmbeddedMigrationSource(typeof(Bazaar.Server.Souls.Postgres.PostgresSoulBindings).Assembly).Load("souls");
        foreach (var file in soulFiles.OrderBy(f => f.Version))
        {
            await using var apply = DataSource.CreateCommand(file.Sql);
            await apply.ExecuteNonQueryAsync();
        }

        // The verify run reads every allowlisted trigger, so the credential broker's revocation table (an allowlisted append-only table) must exist.
        var broker = typeof(Bazaar.Server.CredentialBroker.Postgres.PostgresBrokerRevocationStore).Assembly;
        foreach (var name in new[] { "0001_credential_broker", "0005_revocation_reason_seal" })
        {
            using var stream = broker.GetManifestResourceStream($"Bazaar.Server.CredentialBroker.Postgres.Sql.components.credential_broker.{name}.sql")
                ?? throw new InvalidOperationException(name + " is not embedded.");
            using var reader = new StreamReader(stream);
            await using var apply = DataSource.CreateCommand(await reader.ReadToEndAsync());
            await apply.ExecuteNonQueryAsync();
        }

        await using var probe = DataSource.CreateCommand("SELECT to_regclass('ryusei_fire') IS NOT NULL");
        if (!(bool)(await probe.ExecuteScalarAsync())!)
        {
            // The ryusei namespace is not part of the shared run on every build; apply the three files the fire table needs.
            foreach (var file in new EmbeddedMigrationSource(typeof(Bazaar.Server.Sql.SqlAssembly).Assembly).Load("ryusei").Where(f => f.Version is 1 or 3 or 4).OrderBy(f => f.Version))
            {
                await using var apply = DataSource.CreateCommand(file.Sql);
                await apply.ExecuteNonQueryAsync();
            }
        }
    }

    /// <summary>Creates a GC and returns its id.</summary>
    public async Task<Guid> CreateGcAsync()
    {
        var id = Guid.CreateVersion7();
        await using var cmd = DataSource.CreateCommand("INSERT INTO gc (gc_id, type_key, title, created_by) VALUES ($1, 'general', 'test', $1)");
        cmd.Parameters.AddWithValue(id);
        await cmd.ExecuteNonQueryAsync();
        return id;
    }
}
