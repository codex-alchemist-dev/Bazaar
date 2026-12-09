using System.Reflection;
using System.Text.RegularExpressions;
using Bazaar.Server.Data.Migrations;
using Bazaar.Testing.Postgres;
using Cdax.Database;
using Npgsql;

namespace Bazaar.Server.CredentialBroker.Wag.Postgres.Tests;

/// <summary>
/// A migrated test database: common 0004 (which creates <c>bazaar_app</c>), the credential broker's <c>credential_broker</c> files (the base
/// <c>broker_agent_grant</c> table) and this module's <c>credential_broker_wag_postgres</c> files.
/// </summary>
internal static partial class WagDatabase
{
    public static Task<PgTestDatabase> CreateAsync(CancellationToken ct) => PgTestDatabase.CreateAsync("wag", MigrateAsync, ct);

    private static Task MigrateAsync(NpgsqlDataSource dataSource, CancellationToken ct) =>
        new MigrationRunner(dataSource).MigrateAsync(
            new Combined(new RoleOnly(new EmbeddedMigrationSource(typeof(Bazaar.Server.Sql.SqlAssembly).Assembly)),
                new ComponentFiles(typeof(Bazaar.Server.CredentialBroker.Postgres.PostgresRotationCandidateLog).Assembly, "credential_broker"),
                new ComponentFiles(typeof(PostgresWagGrantStore).Assembly, "credential_broker_wag_postgres")),
            MigrateCommand.CurrentProvider(),
            ct);

    private sealed class RoleOnly(IMigrationSource inner) : IMigrationSource
    {
        public IReadOnlyList<string> Namespaces() => [BazaarMigrationNamespaces.Common];

        public IReadOnlyList<MigrationFile> Load(string ns) => ns == BazaarMigrationNamespaces.Common ? [.. inner.Load(ns).Where(f => f.Version == 4)] : [];
    }

    private sealed class Combined(params IMigrationSource[] sources) : IMigrationSource
    {
        public IReadOnlyList<string> Namespaces() => [.. sources.SelectMany(s => s.Namespaces()).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];

        public IReadOnlyList<MigrationFile> Load(string ns) => [.. sources.SelectMany(s => s.Load(ns))];
    }

    private sealed class ComponentFiles(Assembly assembly, string only) : IMigrationSource
    {
        public IReadOnlyList<string> Namespaces() => [only];

        public IReadOnlyList<MigrationFile> Load(string ns) => ns == only ? [.. Files()] : [];

        private IEnumerable<MigrationFile> Files()
        {
            foreach (var resource in assembly.GetManifestResourceNames())
            {
                var match = ResourcePattern().Match(resource);
                if (!match.Success || match.Groups["namespace"].Value != only || !MigrationFile.TryParseFileName(match.Groups["file"].Value, out var version, out var name))
                {
                    continue;
                }

                using var reader = new StreamReader(assembly.GetManifestResourceStream(resource)!);
                yield return new MigrationFile(only, version, name, reader.ReadToEnd());
            }
        }
    }

    [GeneratedRegex(@"\.Sql\.components\.(?<namespace>[^.]+)\.(?<file>[^.]+\.sql)$")]
    private static partial Regex ResourcePattern();
}
