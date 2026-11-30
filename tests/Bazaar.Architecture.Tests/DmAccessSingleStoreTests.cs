namespace Bazaar.Architecture.Tests;

/// <summary>
/// DM access requests have one store (docs/design/01-gc-data-model.md, DM owner-read flow). <c>IGcAccessRequestStore</c> over
/// <c>gc_access_request</c> is it. The GC metadata module's flow runs over that store, and no second ledger, service or table writer
/// exists. Only the store and the read rule may name the table in source, so a second writer cannot appear unnoticed.
/// </summary>
public class DmAccessSingleStoreTests
{
    private static readonly string[] _allowedFiles =
    [
        "src/Bazaar.Server.Gc.Postgres/Members/GcAccessRequestStore.cs",
        "src/Bazaar.Server.Gc.Postgres/Read/GcReadAccess.cs",
    ];

    [Fact]
    public void No_second_request_ledger_exists()
    {
        var sources = Directory.EnumerateFiles(Path.Combine(RepoPaths.Root, "src"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .ToList();

        foreach (var forbidden in new[] { "IDmAccessLedger", "PgDmAccessLedger", "DmAccessStatus" })
        {
            Assert.DoesNotContain(sources, f => File.ReadAllText(f).Contains(forbidden, StringComparison.Ordinal));
        }
    }

    [Fact]
    public void Only_the_store_and_the_read_rule_touch_the_access_request_table()
    {
        var offenders = Directory.EnumerateFiles(Path.Combine(RepoPaths.Root, "src"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Where(f => File.ReadAllText(f).Contains("FROM gc_access_request", StringComparison.Ordinal)
                        || File.ReadAllText(f).Contains("INTO gc_access_request", StringComparison.Ordinal)
                        || File.ReadAllText(f).Contains("UPDATE gc_access_request", StringComparison.Ordinal))
            .Select(f => Path.GetRelativePath(RepoPaths.Root, f).Replace('\\', '/'))
            .Where(f => !_allowedFiles.Contains(f))
            .ToList();

        Assert.Empty(offenders);
    }
}
