using System.Text.RegularExpressions;

namespace Bazaar.Architecture.Tests;

/// <summary>
/// No outbound HTTP call in Bazaar uses a bare <c>new HttpClient()</c> (doc 05 "Outbound resilience"; weekly audit 2026-11-30, W1). A
/// client is built through the resilience layer: <c>AddBazaarHttpClient</c> for a service, or <c>ResilientHttpClient.Create</c> where
/// no service collection is at hand. Both give a total timeout, an attempt timeout, jittered retries of safe calls, a circuit breaker
/// and a concurrency cap. The only file family allowed to construct an <c>HttpClient</c> is <c>src/Bazaar.Resilience.Abstractions/</c>, and
/// this is an exemption of one project, not a baseline: there is no list of offenders to shrink. Test code is out of scope.
/// </summary>
public sealed class OutboundHttpClientTests
{
    private const string _allowedPrefix = "src/Bazaar.Resilience.Abstractions/";

    private static readonly Regex[] _constructions =
    [
        new(@"\bnew\s+HttpClient\b", RegexOptions.CultureInvariant),
        new(@"\bHttpClient\??\s+\w+\s*(?:\{[^}]*\}\s*)?=\s*new\s*[({]", RegexOptions.CultureInvariant),
    ];

    /// <summary>Repo-relative paths of sources that construct an <c>HttpClient</c> directly, comments ignored.</summary>
    internal static IEnumerable<string> Offenders(IEnumerable<(string Path, string Text)> sources) =>
        sources
            .Select(s => (Path: s.Path.Replace('\\', '/'), s.Text))
            .Where(s => !s.Path.StartsWith(_allowedPrefix, StringComparison.Ordinal))
            .Where(s => !SingleOwnerSeamTests.IsTestPath(s.Path))
            .Where(s => HasConstruction(s.Text))
            .Select(s => s.Path)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal);

    private static bool HasConstruction(string text)
    {
        var code = string.Join('\n', text.Split('\n').Where(l => !l.TrimStart().StartsWith("//", StringComparison.Ordinal)));
        return _constructions.Any(r => r.IsMatch(code));
    }

    private static IEnumerable<(string Path, string Text)> ProductionSources()
    {
        var dirs = Directory.EnumerateDirectories(Path.Combine(RepoPaths.Root, "src")).ToList();
        var external = Path.Combine(RepoPaths.Root, "external");
        if (Directory.Exists(external))
        {
            dirs.AddRange(Directory.EnumerateDirectories(external).Select(d => Path.Combine(d, "src")).Where(Directory.Exists)
                .SelectMany(Directory.EnumerateDirectories));
        }

        return ArchitectureRules.SourceFiles(dirs);
    }

    [Fact]
    public void No_source_constructs_an_HttpClient_outside_the_resilience_handler_project()
    {
        var offenders = Offenders(ProductionSources()).ToArray();

        Assert.True(
            offenders.Length == 0,
            "Build outbound HTTP clients through the resilience layer (AddBazaarHttpClient, or ResilientHttpClient.Create when there is no "
            + "service collection). These files construct an HttpClient directly:\n  " + string.Join("\n  ", offenders));
    }

    [Theory]
    [InlineData("var c = new HttpClient();")]
    [InlineData("var c = new HttpClient(handler) { BaseAddress = a };")]
    [InlineData("private static readonly HttpClient _http = new() { Timeout = T };")]
    [InlineData("private readonly HttpClient _http = new(handler);")]
    [InlineData("services.TryAddSingleton(_ => new HttpClient());")]
    [InlineData("public HttpClient Client { get; } = new(h) { BaseAddress = a };")]
    public void The_scan_catches_every_way_of_constructing_a_client(string line)
    {
        var found = Offenders([("src/Some.Module/X.cs", line)]).ToArray();

        Assert.Single(found);
    }

    [Fact]
    public void The_scan_ignores_comments_tests_the_handler_project_and_factory_calls()
    {
        var offenders = Offenders(
        [
            ("src/Some.Module/A.cs", "/// Do not use new HttpClient() here.\nvar c = factory.CreateClient(\"x\");"),
            ("src/Some.Module.Tests/B.cs", "var c = new HttpClient();"),
            ("tests/Some.Tests/C.cs", "var c = new HttpClient();"),
            ("src/Bazaar.Resilience.Abstractions/D.cs", "return new HttpClient(guard);"),
        ]).ToArray();

        Assert.Empty(offenders);
    }
}
