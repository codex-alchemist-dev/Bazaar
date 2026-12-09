using System.Text.RegularExpressions;

namespace Bazaar.Architecture.Tests;

/// <summary>
/// Guards the retention exemption of the sealed-storage anchor rows (doc 61 "Audit-log anchor"; doc 48 section 5.5a, PROPOSED). Rows of kind
/// <c>seal.anchor.*</c> in <c>audit_log</c> are what remembers a sealed scope; a retention job that deletes them weakens rollback detection.
/// The database refuses it (audit/0005). This test makes a future pruner show up in review: a source file that deletes from, truncates or
/// relaxes the guards of <c>audit_log</c> must name <c>seal.anchor</c> so its author has seen the exemption. Today no file does any of these
/// outside the migrations that own the table.
/// </summary>
public sealed class AuditAnchorRetentionGuardTests
{
    /// <summary>The migrations that create and guard the table, and the guard's own tests. They are the rule, not the exception to it.</summary>
    private static readonly string[] _allowedPaths =
    [
        "src/Bazaar.Server.Sql/Data/Sql/common/0004_audit_log.sql",
        "src/Bazaar.Server.Sql/Data/Sql/audit/0005_audit_log_keep_seal_anchor.sql",
    ];

    private static readonly Regex _prune = new(
        @"DELETE\s+FROM\s+""?audit_log\b|TRUNCATE\s+(TABLE\s+)?""?audit_log\b|DROP\s+TRIGGER[^;]*\bON\s+audit_log\b|DISABLE\s+TRIGGER[^;]*audit_log|ALTER\s+TABLE\s+audit_log\s+DISABLE|DROP\s+TABLE\s+audit_log\b",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    /// <summary>Repo-relative paths that touch audit_log destructively without naming the anchor exemption.</summary>
    internal static IEnumerable<string> Offenders(IEnumerable<(string Path, string Text)> sources) =>
        sources
            .Select(s => (Path: s.Path.Replace('\\', '/'), s.Text))
            .Where(s => !_allowedPaths.Contains(s.Path, StringComparer.Ordinal))
            .Where(s => _prune.IsMatch(s.Text) && !s.Text.Contains("seal.anchor", StringComparison.Ordinal))
            .Select(s => s.Path)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal);

    [Fact]
    public void No_source_prunes_audit_log_without_honouring_the_anchor_exemption()
    {
        var sources = Directory
            .EnumerateFiles(Path.Combine(RepoPaths.Root, "src"), "*", SearchOption.AllDirectories)
            .Where(f => f.EndsWith(".cs", StringComparison.Ordinal) || f.EndsWith(".sql", StringComparison.Ordinal))
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Select(f => (Path.GetRelativePath(RepoPaths.Root, f), File.ReadAllText(f)));

        var offenders = Offenders(sources).ToList();

        Assert.True(
            offenders.Count == 0,
            "These files delete from, truncate or relax the guards of audit_log without naming seal.anchor. Rows of kind seal.anchor.* are "
            + "retention exempt (doc 61 Audit-log anchor): skip them in the pruner and say so in the file. Offenders:\n" + string.Join('\n', offenders));
    }

    [Theory]
    [InlineData("DELETE FROM audit_log WHERE ts < now() - interval '90 days'")]
    [InlineData("delete from \"audit_log\" where kind = 'x'")]
    [InlineData("TRUNCATE TABLE audit_log")]
    [InlineData("ALTER TABLE audit_log DISABLE TRIGGER audit_log_no_update_or_delete")]
    [InlineData("DROP TRIGGER audit_log_no_truncate ON audit_log")]
    public void A_pruner_that_ignores_the_exemption_is_caught(string sql)
    {
        Assert.Equal(["src/Pruner.cs"], Offenders([("src/Pruner.cs", sql)]));
    }

    [Fact]
    public void A_pruner_that_names_the_exemption_passes()
    {
        Assert.Empty(Offenders([("src/Pruner.cs", "DELETE FROM audit_log WHERE kind NOT LIKE 'seal.anchor.%' AND ts < $1")]));
    }
}
