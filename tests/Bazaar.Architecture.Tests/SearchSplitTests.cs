namespace Bazaar.Architecture.Tests;

/// <summary>
/// The Search feature is split into a neutral module and provider modules (docs/design/03, "Provider modules"; the audit's
/// P1 #3). The neutral projects carry no provider SDK, the provider project never leaks into core, and Host composes it.
/// </summary>
public class SearchSplitTests
{
    private static string Read(string relative) => File.ReadAllText(Path.Combine(RepoPaths.Root, relative));

    [Theory]
    [InlineData("src/Bazaar.Search.Abstractions/Bazaar.Search.Abstractions.csproj")]
    [InlineData("src/Bazaar.Search/Bazaar.Search.csproj")]
    public void Neutral_search_projects_reference_no_provider_sdk(string project)
    {
        var text = Read(project);
        Assert.DoesNotContain("Npgsql", text, StringComparison.Ordinal);
        Assert.DoesNotContain("PgFts", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Providers.Windows", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Providers.Linux", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Npgsql_provider_lives_in_its_own_provider_module()
    {
        Assert.Contains("Npgsql", Read("src/Bazaar.Search.PgFts/Bazaar.Search.PgFts.csproj"), StringComparison.Ordinal);
        Assert.False(Directory.Exists(Path.Combine(RepoPaths.Root, "src/Bazaar.Server.Providers")), "The retired Bazaar.Server.Providers project must not come back.");
    }

    [Fact]
    public void Core_binds_no_concrete_search_provider()
    {
        var core = Path.Combine(RepoPaths.Root, "src/Bazaar.Server");
        var files = Directory.EnumerateFiles(core, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Split(Path.DirectorySeparatorChar).Any(s => s is "bin" or "obj"));
        foreach (var file in files)
        {
            Assert.DoesNotContain("PgFtsSearchProvider", File.ReadAllText(file), StringComparison.Ordinal);
        }

        Assert.DoesNotContain("Bazaar.Search.PgFts", Read("src/Bazaar.Server/Bazaar.Server.csproj"), StringComparison.Ordinal);
    }

    [Fact]
    public void Host_composes_the_neutral_module_and_the_provider_module()
    {
        var host = Read("src/Bazaar.Server.Host/Composition/HostComponents.cs");
        Assert.Contains("new SearchComponent()", host, StringComparison.Ordinal);
        Assert.Contains("new PgFtsSearchComponent()", host, StringComparison.Ordinal);
    }
}
