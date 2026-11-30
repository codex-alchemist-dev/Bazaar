using System.Reflection;
using System.Text.RegularExpressions;
using Bazaar.Server.Data.Migrations;
using Bazaar.Testing.Postgres;
using Cdax.Database;
using Npgsql;

namespace Bazaar.Server.ResourceLedger.Postgres.Tests;

/// <summary>
/// A test database migrated with the <c>resource_ledger</c> files the base module embeds under <c>Sql/components</c> (the layout the
/// host's component migration source reads) and with this provider's own <c>resource_ledger_postgres</c> file, in that order. The
/// server comes from <c>BAZAAR_TEST_PG</c> or a Testcontainers container (<see cref="PgSource"/>).
/// </summary>
internal static partial class LedgerDatabase
{
    public static async Task<PgTestDatabase> OpenAsync(CancellationToken ct)
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        return await PgTestDatabase.CreateAsync("ledger", MigrateAsync, ct);
    }

    private static async Task MigrateAsync(NpgsqlDataSource dataSource, CancellationToken ct)
    {
        // One source with both layouts, as the host composes them: a second run over a different source would not know the first's namespaces.
        var own = new EmbeddedMigrationSource(typeof(PostgresResourceLedger).Assembly);
        var files = ComponentFiles(typeof(ResourceLedgerComponent).Assembly).Concat(own.Namespaces().SelectMany(own.Load));
        await new MigrationRunner(dataSource).MigrateAsync(new InMemoryMigrationSource(files), MigrateCommand.CurrentProvider(), ct);
    }

    private static List<MigrationFile> ComponentFiles(Assembly assembly)
    {
        var files = new List<MigrationFile>();
        foreach (var resource in assembly.GetManifestResourceNames())
        {
            var match = ResourcePattern().Match(resource);
            if (!match.Success || !MigrationFile.TryParseFileName(match.Groups["file"].Value, out var version, out var name))
            {
                continue;
            }

            using var reader = new StreamReader(assembly.GetManifestResourceStream(resource)!);
            files.Add(new MigrationFile(match.Groups["namespace"].Value, version, name, reader.ReadToEnd()));
        }

        return files;
    }

    [GeneratedRegex(@"\.Sql\.components\.(?<namespace>[^.]+)\.(?<file>[^.]+\.sql)$")]
    private static partial Regex ResourcePattern();
}
