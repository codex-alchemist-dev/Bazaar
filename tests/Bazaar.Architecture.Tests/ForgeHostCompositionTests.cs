namespace Bazaar.Architecture.Tests;

/// <summary>
/// The host composes the forge providers (doc 52, "Forges"). Bazaar.Server.Host must reference the neutral Git module and both forge
/// providers. A missing reference drops a provider without a build error, so the reference is pinned here.
/// </summary>
public class ForgeHostCompositionTests
{
    [Theory]
    [InlineData("Bazaar.Server.Git")]
    [InlineData("Bazaar.Server.Git.GitHub")]
    [InlineData("Bazaar.Server.Git.GitLab")]
    public void The_host_references_the_git_module_and_each_forge_provider(string project)
    {
        var references = ArchitectureRules.ProjectReferenceNames(RepoPaths.ProjectFile("Bazaar.Server.Host")).ToHashSet(StringComparer.Ordinal);

        Assert.True(
            references.Contains(project),
            $"Bazaar.Server.Host.csproj must reference {project} so the host composes it (doc 52, Forges).");
    }
}
