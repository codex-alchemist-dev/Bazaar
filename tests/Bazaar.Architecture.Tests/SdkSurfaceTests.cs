using System.Xml.Linq;

namespace Bazaar.Architecture.Tests;

/// <summary>
/// The SDK is the public client surface (docs/design/95-bazaar-sdk.md, PROPOSED): it compiles against Bazaar.Contracts only, so a program
/// outside the repository can reference it without pulling in any implementation. No baseline: zero offenders is the rule.
/// </summary>
public class SdkSurfaceTests
{
    [Fact]
    public void Sdk_references_only_Bazaar_Contracts()
    {
        var refs = ArchitectureRules.ProjectReferenceNames(RepoPaths.ProjectFile("Bazaar.Sdk")).Order(StringComparer.Ordinal).ToArray();

        Assert.Equal(["Bazaar.Contracts"], refs);
    }

    [Fact]
    public void Sdk_has_no_package_references()
    {
        var packages = XDocument.Load(RepoPaths.ProjectFile("Bazaar.Sdk")).Descendants("PackageReference").Select(e => e.Attribute("Include")?.Value).ToArray();

        Assert.Empty(packages);
    }

    [Fact]
    public void Sdk_targets_the_day_zero_library_set()
    {
        var frameworks = XDocument.Load(RepoPaths.ProjectFile("Bazaar.Sdk")).Descendants("TargetFrameworks").Select(e => e.Value).Single();

        // The shared property (Directory.Build.props) is net11.0, plus net12.0 with IncludeNet12 (owner, 2026-11-30: net10 is no longer a target).
        Assert.Equal("$(BazaarLibraryTargetFrameworks)", frameworks.Trim());
    }

    [Fact]
    public void Sdk_assembly_references_no_other_Bazaar_assembly()
    {
        var referenced = typeof(Bazaar.Sdk.BazaarClient).Assembly.GetReferencedAssemblies()
            .Select(a => a.Name ?? string.Empty)
            .Where(n => n.StartsWith("Bazaar.", StringComparison.Ordinal) || n.StartsWith("Cdax.", StringComparison.Ordinal))
            .Order(StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(["Bazaar.Contracts"], referenced);
    }
}
