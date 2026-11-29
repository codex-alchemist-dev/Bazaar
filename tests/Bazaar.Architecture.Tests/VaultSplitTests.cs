namespace Bazaar.Architecture.Tests;

/// <summary>
/// The Vault split (doc 18 "git engine", DECISIONS-LOG round 39, doc 85). The Vault is a neutral module; its git engine is a
/// provider module (<c>Bazaar.Server.Vault.Git</c>) that the host composes. These guards keep the split from drifting back.
/// </summary>
public class VaultSplitTests
{
    private const string VaultProject = "Bazaar.Server.Vault";
    private const string VaultGitProject = "Bazaar.Server.Vault.Git";

    [Fact]
    public void Neutral_vault_references_no_git_engine()
    {
        var csproj = RepoPaths.ProjectFile(VaultProject);
        Assert.DoesNotContain(VaultGitProject, ArchitectureRules.ProjectReferenceNames(csproj));
        Assert.DoesNotContain("LibGit2Sharp", XmlPackageNames(csproj));
    }

    [Fact]
    public void Vault_git_provider_references_only_neutral_contracts_and_kernel()
    {
        var csproj = RepoPaths.ProjectFile(VaultGitProject);
        var references = ArchitectureRules.ProjectReferenceNames(csproj).ToArray();
        Assert.All(references, name => Assert.True(
            ModuleNeutralityTests.IsNeutralReference(name),
            $"{VaultGitProject} may reference only neutral contracts and Cdax kernel projects, found {name}."));
        Assert.DoesNotContain(VaultProject, references);
    }

    [Fact]
    public void Core_does_not_reference_the_vault_implementation()
    {
        var csproj = RepoPaths.ProjectFile("Bazaar.Server");
        Assert.DoesNotContain(VaultProject, ArchitectureRules.ProjectReferenceNames(csproj));
        Assert.DoesNotContain(VaultGitProject, ArchitectureRules.ProjectReferenceNames(csproj));
        Assert.DoesNotContain("LibGit2Sharp", XmlPackageNames(csproj));
    }

    private static IEnumerable<string> XmlPackageNames(string csproj) =>
        System.Xml.Linq.XDocument.Load(csproj).Descendants("PackageReference")
            .Select(e => e.Attribute("Include")?.Value ?? string.Empty)
            .Where(n => n.Length > 0);
}
