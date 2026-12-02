using System.Text.Json;
using System.Text.RegularExpressions;
using Bazaar.Server.Host.Startup;
using Bazaar.Testing.Postgres;
using Microsoft.Extensions.Configuration;

namespace Bazaar.Server.Host.Tests.ColumnClasses;

/// <summary>
/// Sealed-column registry (doc 63 section 9): <c>docs/design/data/column-classes.json</c> classifies the content, identifier and title columns.
/// Two shrink-only baselines keep it honest: <c>unsealed-baseline.txt</c> lists the classified columns still stored in plaintext, and
/// <c>unclassified-columns-baseline.txt</c> lists every other text, json, jsonb or bytea column that has no class yet. A new column in a
/// migration that is in neither the registry nor the baseline fails the test, so a new plaintext content column cannot slip in.
/// </summary>
public sealed partial class ColumnClassRegistryTests
{
    private static readonly string _root = FindRoot();
    private static readonly string[] _classes = ["A", "B", "C"];

    private sealed record Entry(string Table, string Column, string Class, bool Sealed, string[] SealedColumns);

    [Fact]
    public void The_registry_and_the_unsealed_baseline_agree()
    {
        var entries = LoadRegistry();
        Assert.All(entries, e => Assert.Contains(e.Class, _classes));
        Assert.Equal(entries.Count, entries.Select(e => $"{e.Table}.{e.Column}").Distinct(StringComparer.Ordinal).Count());
        Assert.All(entries.Where(e => e.Sealed), e => Assert.NotEmpty(e.SealedColumns));

        var plain = entries.Where(e => !e.Sealed).Select(e => $"{e.Table}.{e.Column}").ToHashSet(StringComparer.Ordinal);
        var baseline = ReadList("unsealed-baseline.txt");
        var unlisted = plain.Except(baseline).Order().ToArray();
        var stale = baseline.Except(plain).Order().ToArray();
        Assert.True(unlisted.Length == 0, "Plain registry columns missing from unsealed-baseline.txt (a new plaintext sensitive column must be sealed, not added here):\n" + string.Join('\n', unlisted));
        Assert.True(stale.Length == 0, "Remove from unsealed-baseline.txt (sealed in the registry or gone):\n" + string.Join('\n', stale));
    }

    [Fact]
    public async Task Every_text_json_or_bytea_column_of_the_migrated_schema_is_classified_or_baselined()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "No test PostgreSQL available.");
        var ct = TestContext.Current.CancellationToken;
        await using var db = await PgTestDatabase.CreateAsync("colclass", (_, _) => Task.CompletedTask, ct);
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Bazaar:Host:DataVolume:DevOptOut"] = "true",
            ["Bazaar:Host:DataRoot"] = Path.Combine(Path.GetTempPath(), "bazaar-colclass-" + Guid.NewGuid().ToString("N")),
            ["Bazaar:Host:DatabaseConnectionReference"] = "env:BAZAAR_COLCLASS_TEST_DB",
        }).Build();
        Environment.SetEnvironmentVariable("BAZAAR_COLCLASS_TEST_DB", db.ConnectionString);
        try
        {
            var output = new StringWriter();
            Assert.True(0 == await MigrateSubcommand.RunAsync([], output, configuration, ct), output.ToString());
        }
        finally
        {
            Environment.SetEnvironmentVariable("BAZAAR_COLCLASS_TEST_DB", null);
        }

        // The host's migrations include the column DEK store, so the sealer has a table to keep its wrapped keys in.
        await using (var dek = db.DataSource.CreateCommand("SELECT to_regclass('public.column_dek') IS NOT NULL"))
        {
            Assert.True((bool)(await dek.ExecuteScalarAsync(ct))!, "column_dek is missing: the host does not run the column_seal migrations.");
        }

        var live = new HashSet<string>(StringComparer.Ordinal);
        var tables = new HashSet<string>(StringComparer.Ordinal);
        var rows = new List<(string Table, string Column)>();
        await using (var cmd = db.DataSource.CreateCommand("""
            SELECT table_name, column_name FROM information_schema.columns
            WHERE table_schema = 'public' AND data_type IN ('text', 'jsonb', 'json', 'bytea', 'character varying')
            """))
        await using (var reader = await cmd.ExecuteReaderAsync(ct))
        {
            while (await reader.ReadAsync(ct))
            {
                rows.Add((reader.GetString(0), reader.GetString(1)));
                tables.Add(reader.GetString(0));
            }
        }

        foreach (var (table, column) in rows)
        {
            var m = PartitionSuffix().Match(table);
            var parent = m.Success && tables.Contains(m.Groups[1].Value) ? m.Groups[1].Value : table;
            live.Add($"{parent}.{column}");
        }

        var entries = LoadRegistry();
        var covered = new HashSet<string>(StringComparer.Ordinal);
        foreach (var e in entries)
        {
            if (e.Sealed)
            {
                foreach (var sc in e.SealedColumns)
                {
                    Assert.True(live.Contains($"{e.Table}.{sc}"), $"Registry says {e.Table}.{e.Column} is sealed in {sc}, but that column does not exist.");
                    covered.Add($"{e.Table}.{sc}");
                }

                // A column sealed before its plain twin is dropped (doc 63 section 9, step 3) still exists, nullable, for rows sealed later.
                if (live.Contains($"{e.Table}.{e.Column}"))
                {
                    covered.Add($"{e.Table}.{e.Column}");
                }
            }
            else
            {
                Assert.True(live.Contains($"{e.Table}.{e.Column}"), $"Registry lists {e.Table}.{e.Column}, which is not in the migrated schema.");
                covered.Add($"{e.Table}.{e.Column}");
            }
        }

        var baseline = ReadList("unclassified-columns-baseline.txt");
        var fresh = live.Except(covered).Except(baseline).Order().ToArray();
        var stale = baseline.Except(live).Concat(baseline.Intersect(covered)).Order().ToArray();
        Assert.True(fresh.Length == 0, "New text, json or bytea columns with no class. Add each to docs/design/data/column-classes.json (class A, B or C, sealed) or, for a search copy or structure column, to unclassified-columns-baseline.txt with a reason in the PR:\n" + string.Join('\n', fresh));
        Assert.True(stale.Length == 0, "Remove from unclassified-columns-baseline.txt (classified in the registry, or gone):\n" + string.Join('\n', stale));
    }

    private static List<Entry> LoadRegistry()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(_root, "docs", "design", "data", "column-classes.json")));
        return doc.RootElement.GetProperty("columns").EnumerateArray().Select(c => new Entry(
            c.GetProperty("table").GetString()!,
            c.GetProperty("column").GetString()!,
            c.GetProperty("class").GetString()!,
            c.GetProperty("sealed").GetBoolean(),
            c.TryGetProperty("sealedColumns", out var sc) ? sc.EnumerateArray().Select(x => x.GetString()!).ToArray() : [])).ToList();
    }

    private static HashSet<string> ReadList(string name) =>
        File.ReadAllLines(Path.Combine(_root, "tests", "Bazaar.Server.Host.Tests", "ColumnClasses", name))
            .Select(l => l.Trim()).Where(l => l.Length > 0 && l[0] != '#').ToHashSet(StringComparer.Ordinal);

    private static string FindRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Bazaar.slnx")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("Bazaar.slnx not found above the test binaries.");
    }

    [GeneratedRegex(@"^(.+)_p\d+$")]
    private static partial Regex PartitionSuffix();
}
