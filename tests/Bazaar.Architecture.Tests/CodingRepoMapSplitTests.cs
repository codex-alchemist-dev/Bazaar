namespace Bazaar.Architecture.Tests;

/// <summary>
/// The RepoMap and coding splits (audit row 33). The neutral RepoMap project must not reference Roslyn: the C# extractor is the
/// Roslyn provider's. The neutral coding source must not hold the GitHub owner and name rule: the GitHub provider supplies it.
/// There is no pending list; both checks hold from this change on.
/// </summary>
public class CodingRepoMapSplitTests
{
    private const string _githubNamePattern = "[A-Za-z0-9._-]{1,100}";

    [Fact]
    public void RepoMap_project_does_not_reference_Roslyn()
    {
        var csproj = Path.Combine(RepoPaths.Root, "src", "Bazaar.Server.RepoMap", "Bazaar.Server.RepoMap.csproj");

        var text = File.ReadAllText(csproj);
        Assert.False(text.Contains("Microsoft.CodeAnalysis", StringComparison.Ordinal),
            "Bazaar.Server.RepoMap must not reference Microsoft.CodeAnalysis. The C# extractor belongs to Bazaar.Server.RepoMap.Roslyn.");
    }

    [Fact]
    public void Neutral_coding_source_holds_no_GitHub_rule()
    {
        var source = Path.Combine(RepoPaths.Root, "src", "Bazaar.Server.CodingWorkspace", "ConfiguredCodingRepoSource.cs");

        var text = File.ReadAllText(source);
        Assert.False(text.Contains(_githubNamePattern, StringComparison.Ordinal),
            "ConfiguredCodingRepoSource.cs must not hold the GitHub owner and name pattern. The GitHub provider supplies it.");
        Assert.False(text.Contains("GitHub", StringComparison.Ordinal),
            "ConfiguredCodingRepoSource.cs must not name GitHub. Forge rules come through ICodingRepoNameRules.");
    }
}
