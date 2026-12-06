using System.Reflection;
using System.Text.RegularExpressions;
using Bazaar.Server.Data.Migrations;
using Bazaar.Testing.Postgres;
using Cdax.Database;
using Npgsql;

namespace Bazaar.Server.HardwareProbe.Postgres.Tests;

/// <summary>
/// A test database migrated with the <c>hardware_probe</c> files the base module embeds under <c>Sql/components</c> (the layout the
/// host's component migration source reads), so the Postgres project's tests run the very SQL that ships. The server comes from
/// <c>BAZAAR_TEST_PG</c> or a Testcontainers container (<see cref="PgSource"/>).
/// </summary>
internal static partial class ProbeDatabase
{
    public static async Task<PgTestDatabase> OpenAsync(CancellationToken ct)
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        return await PgTestDatabase.CreateAsync("hwprobe", MigrateAsync, ct);
    }

    private static async Task MigrateAsync(NpgsqlDataSource dataSource, CancellationToken ct) =>
        await new MigrationRunner(dataSource).MigrateAsync(Source(typeof(HardwareProbeComponent).Assembly), MigrateCommand.CurrentProvider(), ct);

    /// <summary>The <c>Sql/components/&lt;namespace&gt;/NNNN_name.sql</c> resources of an assembly as a migration source.</summary>
    internal static InMemoryMigrationSource Source(Assembly assembly)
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

        return new InMemoryMigrationSource(files);
    }

    [GeneratedRegex(@"\.Sql\.components\.(?<namespace>[^.]+)\.(?<file>[^.]+\.sql)$")]
    private static partial Regex ResourcePattern();
}
