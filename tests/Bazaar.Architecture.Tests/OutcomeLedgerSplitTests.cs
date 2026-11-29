namespace Bazaar.Architecture.Tests;

/// <summary>
/// The outcome ledger split (doc 11, work package 3). The neutral module holds the implementation; the Postgres and GitHub outcome
/// projects depend on <c>Bazaar.Server.OutcomeLedger.Abstractions</c> only, never on the neutral implementation project, and
/// Abstractions carries no project or package reference of its own. Host composes both.
/// </summary>
public class OutcomeLedgerSplitTests
{
    [Theory]
    [InlineData("src/Bazaar.Server.OutcomeLedger.Postgres")]
    [InlineData("src/Bazaar.Server.OutcomeLedger.GitHub")]
    public void Provider_projects_do_not_reference_the_neutral_implementation(string folder)
    {
        var csproj = Directory.EnumerateFiles(Path.Combine(RepoPaths.Root, folder), "*.csproj").Single();

        Assert.DoesNotContain("Bazaar.Server.OutcomeLedger.csproj\"", File.ReadAllText(csproj), StringComparison.Ordinal);
    }

    [Fact]
    public void Abstractions_references_no_project_and_no_package()
    {
        var csproj = Path.Combine(RepoPaths.Root, "src/Bazaar.Server.OutcomeLedger.Abstractions/Bazaar.Server.OutcomeLedger.Abstractions.csproj");
        var text = File.ReadAllText(csproj);

        Assert.DoesNotContain("ProjectReference", text, StringComparison.Ordinal);
        Assert.DoesNotContain("PackageReference", text, StringComparison.Ordinal);
    }
}
