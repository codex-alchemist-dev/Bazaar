using Bazaar.Server.ColumnSeal;
using Bazaar.Server.Data.Migrations;
using Bazaar.Server.Identity.Kek;
using Bazaar.Server.Souls;
using Bazaar.Testing.Postgres;
using Cdax.Database;

namespace Bazaar.Server.Tests.Souls;

/// <summary>
/// A per-class database with only the soul_versions migration (0014) and its seal migration (souls 0003) applied. 0014 has no foreign keys, so it stands alone
/// (the same approach as <c>JobDb</c>).
/// </summary>
public sealed class SoulDb : PgFixture, IAsyncLifetime
{
    public override async ValueTask InitializeAsync()
    {
        if (PgSource.IsUnsupportedHost)
            return;
        await base.InitializeAsync();
        var files = new EmbeddedMigrationSource(typeof(Bazaar.Server.Sql.SqlAssembly).Assembly).Load(MigrationRunner.Common);
        var source = new InMemoryMigrationSource(files.Where(f => f.Version == 14));
        await new MigrationRunner(DataSource).MigrateAsync(source, MigrationRunner.Common);
        var soulFiles = new EmbeddedMigrationSource(typeof(Bazaar.Server.Souls.Postgres.PostgresSoulBindings).Assembly).Load("souls");
        await using var seal = DataSource.CreateCommand(soulFiles.Single(f => f.Version == 3).Sql);
        await seal.ExecuteNonQueryAsync();
    }

    /// <summary>One sealer for the whole test process, for tests whose repositories are built fresh on every access and must open each other's rows.</summary>
    public static IColumnSealer Shared { get; } = NewSealer();

    /// <summary>A real column sealer over a throwaway file KEK and an in-memory key store, as the Soul versioning service needs.</summary>
    public static IColumnSealer NewSealer()
    {
        var kek = FileKekProvider.Open(Path.Combine(Path.GetTempPath(), "soul-seal-" + Guid.NewGuid().ToString("N"), "kek.bin"));
        return new ColumnSealer(new InMemoryColumnDekStore(kek));
    }
}
