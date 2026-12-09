using System.Text.RegularExpressions;
using Bazaar.Server.Council.Postgres;
using Bazaar.Server.Data.Migrations;
using Bazaar.Server.Mirror.Postgres;
using Bazaar.Testing.Postgres;
using Cdax.Database;
using Npgsql;

namespace Bazaar.Server.Portability.Personal.Tests;

/// <summary>
/// A cloned test database with every server migration plus the Mirror and Council component files, which is every table the
/// contributors read. Each test uses fresh person ids, so tests in one class never see each other's rows.
/// </summary>
public sealed class ContributorDb : PgFixture, IAsyncLifetime
{
    public override async ValueTask InitializeAsync()
    {
        if (PgSource.IsUnsupportedHost)
            return;
        await base.InitializeAsync();
        var server = new EmbeddedMigrationSource(typeof(Bazaar.Server.Sql.SqlAssembly).Assembly);
        var files = server.Namespaces().SelectMany(server.Load)
            .Concat(ComponentFiles(typeof(MirrorPersonalFieldContributor).Assembly, "mirror"))
            .Concat(ComponentFiles(typeof(CouncilPersonalFieldContributor).Assembly, "council"));
        await new MigrationRunner(DataSource, new BazaarMigrationOptions(16))
            .MigrateAsync(new InMemoryMigrationSource(files), "linux", CancellationToken.None);
    }

    private static IEnumerable<MigrationFile> ComponentFiles(System.Reflection.Assembly assembly, string ns)
    {
        foreach (var resource in assembly.GetManifestResourceNames())
        {
            var match = Regex.Match(resource, @"\.Sql\.components\." + ns + @"\.(?<file>[^.]+\.sql)$");
            if (!match.Success)
                continue;
            if (!MigrationFile.TryParseFileName(match.Groups["file"].Value, out var version, out var name))
                throw new InvalidOperationException($"Migration resource '{resource}' does not follow NNNN_name.sql.");
            using var reader = new StreamReader(assembly.GetManifestResourceStream(resource)!);
            yield return new MigrationFile(ns, version, name, reader.ReadToEnd());
        }
    }

    public async Task ExecAsync(string sql, params object?[] args)
    {
        await using var cmd = DataSource.CreateCommand(sql);
        foreach (var a in args)
            cmd.Parameters.Add(new NpgsqlParameter { Value = a ?? DBNull.Value });
        await cmd.ExecuteNonQueryAsync();
    }

    /// <summary>Adds a person key row (a destroyed one has no wrapped key, as the table requires).</summary>
    public Task AddKeyAsync(Guid keyId, Guid person, bool destroyed = false) =>
        ExecAsync(
            "INSERT INTO person_key (key_id, person_id, wrapped_key, destroyed_at) VALUES ($1, $2, $3, $4)",
            keyId, person, destroyed ? null : new byte[] { 7, 7 }, destroyed ? DateTimeOffset.UtcNow : null);
}
