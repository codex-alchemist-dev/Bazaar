using Bazaar.Server.Data.Migrations;
using Bazaar.Testing.Postgres;
using Cdax.Database;

namespace Bazaar.Server.Org.Tests;

/// <summary>Common 0018 and org 0001 apply to an empty database and re-apply as no-ops (doc 04 runner rules).</summary>
public sealed class OrgMigrationTests(OrgBareDb db) : IClassFixture<OrgBareDb>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Migrations_apply_once_then_reapply_as_no_ops()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        var runner = new MigrationRunner(db.DataSource);
        var source = OrgTestMigrations.Org();

        var first = await runner.MigrateAsync(source, MigrationRunner.Common, Ct);
        var second = await runner.MigrateAsync(source, MigrationRunner.Common, Ct);

        Assert.Equal([(18, "org"), (1, "cycle_constraint_name")], first.Applied.Select(m => (m.Version, m.Name)));
        Assert.Equal(0, first.AlreadyApplied);
        Assert.Empty(second.Applied);
        Assert.Equal(2, second.AlreadyApplied);
    }
}
