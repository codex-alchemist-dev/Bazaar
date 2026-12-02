using System.Text.RegularExpressions;

namespace Bazaar.Architecture.Tests;

/// <summary>
/// Guards doc 48 section 5.5a (PROPOSED), doc 81 and doc 85: audit hash chains live in Cdax.Tabula and its Bazaar providers
/// (<c>Bazaar.Audit.Abstractions</c>, <c>Bazaar.Server.Audit.Postgres</c>). A feature appends through <c>IAuditLog</c> and never hashes
/// rows, links previous hashes or takes the audit append lock itself. The test finds any other source file that both computes
/// a SHA-256 digest and names a previous-hash link, which is what a hand-written chain looks like.
/// </summary>
public sealed class AuditHashChainGuardTests
{
    /// <summary>Folders that may hold chain code: the Tabula provider projects.</summary>
    private static readonly string[] _allowedFolders =
    [
        "src/Bazaar.Audit.Abstractions/",
        "src/Bazaar.Server.Audit.Postgres/",
    ];

    /// <summary>
    /// Files with a documented reason. Each is a different integrity format, not an audit log: the GC export file format
    /// <c>gc.jsonl.v1</c> and its bundle reader (doc 25 export), and Kodo's own health-state journal (doc 46 section 6.5; doc 81
    /// section 13: Kodo's journal is not replaced). Adding to this list is a design change.
    /// </summary>
    private static readonly string[] _documentedExceptions =
    [
        "src/Bazaar.Server.Portability/GcJsonlFormat.cs",
        "src/Bazaar.Server.Portability/GcJsonlFileWriter.cs",
        "src/Bazaar.Server.Portability.Verifier/BundleVerifier.cs",
        "src/Bazaar.Server.Kodo/KodoCheckpoints.cs",
    ];

    private static readonly Regex _digest = new(@"SHA256\.HashData|IncrementalHash|HashAlgorithm\.Create|SHA256\.Create", RegexOptions.CultureInvariant);
    private static readonly Regex _link = new(@"prev_?hash|previous_?hash", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
    private static readonly Regex _lockKey = new(@"0x4241554449544C47", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    /// <summary>Repo-relative paths of files that look like a hand-written hash chain.</summary>
    internal static IEnumerable<string> Offenders(IEnumerable<(string Path, string Text)> sources) =>
        sources
            .Select(s => (Path: s.Path.Replace('\\', '/'), s.Text))
            .Where(s => !_allowedFolders.Any(f => s.Path.StartsWith(f, StringComparison.Ordinal)))
            .Where(s => !_documentedExceptions.Contains(s.Path, StringComparer.Ordinal))
            .Where(s => (_digest.IsMatch(s.Text) && _link.IsMatch(s.Text)) || _lockKey.IsMatch(s.Text))
            .Select(s => s.Path)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal);

    [Fact]
    public void No_hash_chain_implementation_exists_outside_tabula_and_its_providers()
    {
        var sources = Directory
            .EnumerateFiles(Path.Combine(RepoPaths.Root, "src"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Select(f => (Path.GetRelativePath(RepoPaths.Root, f), File.ReadAllText(f)));

        var offenders = Offenders(sources).ToList();

        Assert.True(
            offenders.Count == 0,
            "Audit hash chains belong in Cdax.Tabula and Bazaar.Audit.Abstractions and Bazaar.Server.Audit.Postgres; append through IAuditLog instead: " + string.Join(", ", offenders));
    }

    [Fact]
    public void The_guard_flags_a_hand_written_chain()
    {
        const string chain = "var h = SHA256.HashData(prevHash.Concat(payload).ToArray()); row.PrevHash = prev;";

        Assert.Equal(["src/Bazaar.Server.Foo/Chain.cs"], Offenders([("src/Bazaar.Server.Foo/Chain.cs", chain)]));
        Assert.Empty(Offenders([("src/Bazaar.Audit.Abstractions/Chain.cs", chain)]));
        Assert.Empty(Offenders([("src/Bazaar.Server.Foo/Plain.cs", "var d = SHA256.HashData(bytes);")]));
    }

    [Fact]
    public void Every_documented_exception_still_exists()
    {
        var missing = _documentedExceptions.Where(p => !File.Exists(Path.Combine(RepoPaths.Root, p))).ToList();

        Assert.True(missing.Count == 0, "Remove deleted files from the exception list: " + string.Join(", ", missing));
    }
}
