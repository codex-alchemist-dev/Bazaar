using Bazaar.Server.Data.Migrations;
using Bazaar.Server.Org;
using Bazaar.Testing.Postgres;
using Cdax.Database;

namespace Bazaar.Server.Org.Tests;

/// <summary>
/// Migration files for the org tests: common 0018 (the table) and the org namespace's 0001 (the named cycle raise). Neither has
/// foreign keys, so they run on an empty database. The runner checks the whole history against one source, so both are in one.
/// </summary>
internal static class OrgTestMigrations
{
    private const string _orgNamespace = "org";

    public static InMemoryMigrationSource Org() =>
        new(Files().Where(f => f.Namespace == MigrationRunner.Common ? f.Version == 18 : f.Namespace == _orgNamespace));

    private static IEnumerable<MigrationFile> Files()
    {
        var assembly = typeof(Bazaar.Server.Sql.SqlAssembly).Assembly;
        var source = new EmbeddedMigrationSource(assembly);
        return source.Load(MigrationRunner.Common).Concat(source.Load(_orgNamespace));
    }
}

/// <summary>A per-class database with migration 0018 applied, for the constraint and repository tests.</summary>
public sealed class OrgDb : PgFixture, IAsyncLifetime
{
    public override async ValueTask InitializeAsync()
    {
        if (PgSource.IsUnsupportedHost)
            return;
        await base.InitializeAsync();
        await new MigrationRunner(DataSource).MigrateAsync(OrgTestMigrations.Org(), MigrationRunner.Common);
    }
}

/// <summary>A per-class database with nothing applied, for the migration apply and re-apply test.</summary>
public sealed class OrgBareDb : PgFixture, IAsyncLifetime
{
    public override async ValueTask InitializeAsync()
    {
        if (PgSource.IsUnsupportedHost)
            return;
        await base.InitializeAsync();
    }
}
